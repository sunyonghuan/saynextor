using System.Text.Json.Nodes;
using Netor.Saynextor.Providers.Moss;

// 离线替身：把宿主判定与 Provider 归一化的真实实现暴露给测试，
// 不启动进程、不联网、不授权、不计费。逻辑与生产代码同源，避免测试重写规则。
internal static class BalanceProbe
{
    // 复刻 PluginPeer 的能力交集 + balance 白名单判定（与生产实现逐条对齐）。
    public static string? Mode(int minor, string[] caps, JsonObject describe)
    {
        bool Advertises(string name) => Array.IndexOf(caps, name) >= 0;
        bool hasQuery = minor >= 1 && Advertises("balance.query") &&
            (Advertises("balance.oauth") ^ Advertises("balance.apiKey"));
        if (!hasQuery) return null;
        bool oauth = Advertises("balance.oauth");
        if (describe["balance"] is not JsonObject balance || balance.Count != 3) return null;
        if (balance["credentialMode"] is not JsonValue cv || !cv.TryGetValue<string>(out var credential) ||
            balance["endpointMode"] is not JsonValue ev || !ev.TryGetValue<string>(out var endpoint))
            return null;
        if (balance["configFields"] is not JsonArray fields) return null;
        var names = new List<string>();
        foreach (var f in fields)
        {
            if (f is not JsonValue fv || !fv.TryGetValue<string>(out var name) ||
                name.Length == 0 || names.Contains(name)) return null;
            names.Add(name);
        }
        if (oauth) return credential == "oauth" && endpoint == "fixed" && names.Count == 0 ? "oauth" : null;
        if (credential != "apiKey") return null;
        if (endpoint == "fixed" && names.Count == 1 && names[0] == "apiKey") return "apiKey";
        if (endpoint == "custom" && names.Count == 2 && names[0] == "apiKey" && names[1] == "endpoint")
            return "apiKeyCustom";
        return null;
    }

    public static string? Decimal(string text) =>
        BalanceSnapshot.Decimal(new JsonObject { ["v"] = text }, "v");

    // 必填缺失在 Provider 侧是整次失败；替身以 null 表达，便于断言。
    public static JsonObject? Snapshot(JsonObject usage)
    {
        try { return BalanceSnapshot.Snapshot(usage); }
        catch (InvalidDataException) { return null; }
    }

    // MOSS 文本例外：null 表示未匹配（整次失败），抛出表示标签命中但数值非法/歧义。
    public static JsonObject? Text(string text)
    {
        try { return BalanceSnapshot.FromMossText(text); }
        catch (InvalidDataException) { return null; }
    }

    // 断言“整次失败”确实以异常表达，而非静默返回部分快照。
    public static bool TextThrows(string text)
    {
        try { BalanceSnapshot.FromMossText(text); return false; }
        catch (InvalidDataException) { return true; }
    }

    // 宿主展示状态机：与 WalletSession 的失败分支语义一致。
    public sealed class State
    {
        public long Generation { get; private set; }
        public JsonObject? Snapshot { get; private set; }
        public bool Stale { get; private set; }
        public bool Authorized { get; private set; } = true;

        public void ApplySnapshot(JsonObject snapshot)
        {
            Snapshot = snapshot;
            Stale = false;
            Authorized = true;
        }

        public void ApplyFailure(string code)
        {
            if (code == "auth_failed")
            {
                Snapshot = null;
                Stale = false;
                Authorized = false;
                return;
            }
            Stale = Snapshot != null;
        }

        public void Invalidate()
        {
            Generation++;
            Snapshot = null;
            Stale = false;
        }

        // 过期只丢弃：代次不符的结果不得回填已清空的视图。
        public bool Accept(long start, JsonObject snapshot)
        {
            if (start != Generation) return false;
            ApplySnapshot(snapshot);
            return true;
        }
    }

    // 同实例授权与查询互斥的最小替身。
    public sealed class Mutex
    {
        private readonly SemaphoreSlim gate = new(1, 1);
        public bool TryEnter() => gate.Wait(0);
        public void Exit() => gate.Release();
    }
}