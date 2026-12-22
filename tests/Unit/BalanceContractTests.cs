using System.Text.Json.Nodes;
using Netor.Saynextor.PluginRuntime;

// 余额契约离线替身：纯内存，不联网、不授权、不计费。
// 覆盖降级、授权取消与失效、缺字段、零值、重复刷新、迟到结果及敏感数据隔离。
internal static class BalanceContractTests
{
    public static void Run()
    {
        int n = 0;
        void Check(bool ok, string label) { Console.WriteLine((ok ? "PASS " : "FAIL ") + label); if (!ok) n++; }

        // ---- 1. 能力协商：三处一致才支持，双模式或缺一即降级 ----
        JsonObject Describe(string credential, string endpoint, params string[] fields)
        {
            var array = new JsonArray();
            foreach (var f in fields) array.Add(JsonValue.Create(f));
            return new JsonObject
            {
                ["balance"] = new JsonObject
                {
                    ["credentialMode"] = credential, ["endpointMode"] = endpoint, ["configFields"] = array
                }
            };
        }

        // 用替身 peer 检验白名单判定逻辑（不启动进程）。
        Check(BalanceProbe.Mode(1, new[] { "balance.query", "balance.oauth" },
            Describe("oauth", "fixed")) == "oauth", "oauth capability + matching balance accepted");
        Check(BalanceProbe.Mode(1, new[] { "balance.query", "balance.apiKey" },
            Describe("apiKey", "fixed", "apiKey")) == "apiKey", "apiKey fixed accepted");
        Check(BalanceProbe.Mode(1, new[] { "balance.query", "balance.apiKey" },
            Describe("apiKey", "custom", "apiKey", "endpoint")) == "apiKeyCustom", "apiKey custom accepted");
        Check(BalanceProbe.Mode(1, new[] { "balance.query" },
            Describe("oauth", "fixed")) == null, "missing mode marker rejected");
        Check(BalanceProbe.Mode(1, new[] { "balance.query", "balance.oauth", "balance.apiKey" },
            Describe("oauth", "fixed")) == null, "dual mode rejected, not picked arbitrarily");
        Check(BalanceProbe.Mode(0, new[] { "balance.query", "balance.oauth" },
            Describe("oauth", "fixed")) == null, "RPC 1.0 rejected");
        Check(BalanceProbe.Mode(1, new[] { "balance.oauth" },
            Describe("oauth", "fixed")) == null, "mode without balance.query rejected");
        Check(BalanceProbe.Mode(1, new[] { "balance.query", "balance.oauth" },
            Describe("oauth", "custom")) == null, "oauth with custom endpoint rejected");
        Check(BalanceProbe.Mode(1, new[] { "balance.query", "balance.oauth" },
            Describe("oauth", "fixed", "apiKey")) == null, "oauth declaring apiKey field rejected");
        Check(BalanceProbe.Mode(1, new[] { "balance.query", "balance.apiKey" },
            Describe("apiKey", "fixed", "apiKey", "apiKey")) == null, "duplicate config field rejected");
        Check(BalanceProbe.Mode(1, new[] { "balance.query", "balance.apiKey" },
            Describe("apiKey", "fixed", "endpoint", "apiKey")) == null, "field order mismatch rejected");
        Check(BalanceProbe.Mode(1, new[] { "balance.query", "balance.oauth" },
            new JsonObject()) == null, "missing balance object rejected");

        // 非法类型不得抛异常，按不支持处理（整包拒收）。
        var wrongType = new JsonObject
        {
            ["balance"] = new JsonObject
            {
                ["credentialMode"] = 1, ["endpointMode"] = "fixed", ["configFields"] = new JsonArray()
            }
        };
        Check(BalanceProbe.Mode(1, new[] { "balance.query", "balance.oauth" }, wrongType) == null,
            "non-string credentialMode rejected without throwing");

        // ---- 2. 十进制精度：原样保留，不经浮点、不补零 ----
        Check(BalanceProbe.Decimal("125.7500") == "125.7500", "trailing zeros preserved");
        Check(BalanceProbe.Decimal("0.00") == "0.00", "explicit zero kept as zero");
        Check(BalanceProbe.Decimal("-12.5") == "-12.5", "negative allowed");
        Check(BalanceProbe.Decimal("1e3") == null, "exponent rejected");
        Check(BalanceProbe.Decimal("1,000") == null, "grouping rejected");
        Check(BalanceProbe.Decimal("12.") == null, "trailing dot rejected");
        Check(BalanceProbe.Decimal("") == null, "empty rejected");
        Check(BalanceProbe.Decimal("积分") == null, "unit text rejected");
        Check(BalanceProbe.Decimal("-") == null, "lone minus rejected");
        Check(BalanceProbe.Decimal("00.5") == "00.5", "leading zeros preserved verbatim");

        // ---- 3. 快照：必填缺失整次失败；可选缺失省略而非补零 ----
        var full = new JsonObject
        {
            ["available_credits"] = "125.7500", ["frozen_credits"] = "0.00",
            ["used_today"] = "2.2500", ["used_month"] = "30.0000"
        };
        var snapshot = BalanceProbe.Snapshot(full);
        Check(snapshot != null && snapshot["available"]!.GetValue<string>() == "125.7500", "available mapped");
        Check(snapshot!["unit"]!.GetValue<string>() == "积分", "unit is credits");
        Check(snapshot["accountSource"]!.GetValue<string>() == "oauth", "accountSource oauth");
        Check(snapshot["frozen"]!.GetValue<string>() == "0.00", "explicit zero shown as zero");
        Check(snapshot.ContainsKey("queriedAt"), "queriedAt present");

        var partial = new JsonObject { ["available_credits"] = "10.00" };
        var sparse = BalanceProbe.Snapshot(partial)!;
        Check(!sparse.ContainsKey("frozen") && !sparse.ContainsKey("usedToday") && !sparse.ContainsKey("usedMonth"),
            "missing optionals omitted, not zero-filled");

        Check(BalanceProbe.Snapshot(new JsonObject { ["frozen_credits"] = "1.00" }) == null,
            "missing available fails whole query");
        Check(BalanceProbe.Snapshot(new JsonObject { ["available_credits"] = 12.5 }) == null,
            "float available rejected (precision already lost)");
        Check(BalanceProbe.Snapshot(new JsonObject { ["available_credits"] = 100 })?["available"]?.GetValue<string>() == "100",
            "integer available accepted losslessly");
        Check(BalanceProbe.Snapshot(new JsonObject { ["data"] = new JsonObject { ["available"] = "7.25" } })
            ?["available"]?.GetValue<string>() == "7.25", "nested data object mapped");

        // ---- 4. 敏感数据隔离：快照不含令牌/账户标识，错误不回显上游 ----
        var leaky = new JsonObject
        {
            ["available_credits"] = "5.00", ["access_token"] = "secret-token",
            ["account_id"] = "acct-1", ["api_key"] = "sk-voice"
        };
        var clean = BalanceProbe.Snapshot(leaky)!;
        string wire = clean.ToJsonString();
        Check(!wire.Contains("secret-token") && !wire.Contains("acct-1") && !wire.Contains("sk-voice"),
            "snapshot carries no token, account id or voice key");
        Check(clean.Count == 4 || clean.Count == 3, "snapshot only has contract fields");

        // ---- 5. 状态机：授权失效清空；临时失败保留上次结果 ----
        var state = new BalanceProbe.State();
        state.ApplySnapshot(new JsonObject { ["available"] = "9.00", ["unit"] = "积分",
            ["accountSource"] = "oauth", ["queriedAt"] = "2026-12-22T08:00:00Z" });
        Check(state.Snapshot != null && !state.Stale, "success replaces snapshot");
        state.ApplyFailure("network_error");
        Check(state.Snapshot != null && state.Stale, "temporary failure keeps last result marked stale");
        state.ApplyFailure("auth_failed");
        Check(state.Snapshot == null && !state.Authorized, "auth failure clears snapshot immediately");
        state.ApplyFailure("network_error");
        Check(state.Snapshot == null, "no snapshot to keep after auth failure");

        // ---- 6. 迟到结果与代次：过期只丢弃 ----
        var late = new BalanceProbe.State();
        long start = late.Generation;
        late.ApplySnapshot(new JsonObject { ["available"] = "1.00", ["unit"] = "积分",
            ["accountSource"] = "oauth", ["queriedAt"] = "2026-12-22T08:00:00Z" });
        late.Invalidate();                       // 断开/离页
        Check(!late.Accept(start, new JsonObject { ["available"] = "2.00" }), "stale generation result dropped");
        Check(late.Snapshot == null, "dropped result does not repopulate cleared view");
        long fresh = late.Generation;
        Check(late.Accept(fresh, new JsonObject { ["available"] = "3.00", ["unit"] = "积分",
            ["accountSource"] = "oauth", ["queriedAt"] = "2026-12-22T08:01:00Z" }), "current generation accepted");

        // ---- 7. 重复刷新互斥 ----
        var mutex = new BalanceProbe.Mutex();
        Check(mutex.TryEnter(), "first refresh enters");
        Check(!mutex.TryEnter(), "concurrent refresh rejected as busy");
        mutex.Exit();
        Check(mutex.TryEnter(), "refresh allowed after completion");
        mutex.Exit();

        // ---- 8. MOSS 文本快照例外：全匹配才接受，任一不合规整次失败 ----
        const string live = "Available credits: 766.81 (0.00 frozen)\n" +
            "Used today: 178.59; used this month: 186.10\n" +
            "Average over the last 7 days: 25.88 per day; at this rate the available credits last about 29 days.\n";
        var parsed = BalanceProbe.Text(live);
        Check(parsed != null, "live sample text accepted");
        Check(parsed!["available"]!.GetValue<string>() == "766.81", "available parsed verbatim");
        Check(parsed["frozen"]!.GetValue<string>() == "0.00", "frozen zero kept");
        Check(parsed["usedToday"]!.GetValue<string>() == "178.59", "usedToday parsed");
        Check(parsed["usedMonth"]!.GetValue<string>() == "186.10", "usedMonth parsed");
        Check(parsed["unit"]!.GetValue<string>() == "积分", "text path unit is credits");
        Check(!parsed.ContainsKey("average") && parsed.Count == 7, "7-day average and estimate not mapped");

        // 必填缺失 → 整次失败
        Check(BalanceProbe.Text("Used today: 5.00; used this month: 9.00") == null,
            "missing available fails whole parse");
        // 可选项标签缺失 → 省略而非补零
        var onlyAvailable = BalanceProbe.Text("Available credits: 12.5")!;
        Check(onlyAvailable != null && !onlyAvailable.ContainsKey("frozen") &&
            !onlyAvailable.ContainsKey("usedToday") && !onlyAvailable.ContainsKey("usedMonth"),
            "missing optional labels omitted");
        // 标签存在但数值非法 → 整次失败，不静默丢弃
        Check(BalanceProbe.TextThrows("Available credits: 12.5 (abc frozen)"),
            "illegal frozen number fails whole parse");
        Check(BalanceProbe.TextThrows("Available credits: 12.5\nUsed today: 1e3"),
            "exponent in usedToday fails whole parse");
        // 同一标签重复 → 取值歧义，整次失败
        Check(BalanceProbe.TextThrows("Available credits: 1.00\nAvailable credits: 2.00"),
            "duplicate available label fails");
        Check(BalanceProbe.TextThrows("Available credits: 1.00 (0.00 frozen) (1.00 frozen)"),
            "duplicate frozen label fails");
        // 大小写敏感：标签不匹配即失败
        Check(BalanceProbe.Text("available credits: 12.5") == null, "label match is case sensitive");
        // 数值不得紧邻其他数字或小数点
        Check(BalanceProbe.TextThrows("Available credits: 12.5.6"), "trailing dot-digit rejected");
        // 负数允许（上游可能为负）
        Check(BalanceProbe.Text("Available credits: -3.25")?["available"]?.GetValue<string>() == "-3.25",
            "negative available accepted");
        // 精度原样：不四舍五入、不去尾零
        Check(BalanceProbe.Text("Available credits: 100.0000")?["available"]?.GetValue<string>() == "100.0000",
            "trailing zeros preserved in text path");
        // 空文本与超长文本拒收
        Check(BalanceProbe.Text("") == null, "empty text rejected");
        Check(BalanceProbe.Text(new string('x', 5000)) == null, "oversized text rejected");
        // 中文文案不在锚点内 → 失败（不猜读其他语言）
        Check(BalanceProbe.Text("可用积分：766.81") == null, "non-anchored language rejected");

        Console.WriteLine(n == 0 ? "BalanceContractTests: ALL PASS" : $"BalanceContractTests: {n} FAILED");
        if (n != 0) throw new InvalidOperationException($"{n} balance contract checks failed");
    }
}