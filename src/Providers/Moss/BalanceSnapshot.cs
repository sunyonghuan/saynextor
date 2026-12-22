using System.Text.Json.Nodes;

namespace Netor.Saynextor.Providers.Moss;

// 余额快照归一化纯函数：无网络、无凭据、无状态，便于离线替身直接验证。
// 数量按上游十进制精度原样保留：不经浮点、不舍入、不截断、不含指数。
internal static class BalanceSnapshot
{
    internal static string? Decimal(JsonObject source, params string[] path)
    {
        JsonNode? node = source;
        foreach (var key in path)
        {
            if (node is not JsonObject obj || obj[key] is not JsonNode next) return null;
            node = next;
        }
        if (node is not JsonValue value) return null;
        if (value.TryGetValue<string>(out var text))
            return IsDecimal(text) ? text : null;
        // 整数形态可无损转字符串；非整数 number 说明上游已用浮点，拒收。
        // JsonValue 的底值可能是 int 或 long，两者都要尝试。
        if (value.TryGetValue<long>(out var whole))
            return whole.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (value.TryGetValue<int>(out var small))
            return small.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return null;
    }

    internal static bool IsDecimal(string text)
    {
        if (text.Length == 0 || text.Length > 64) return false;
        int i = text[0] == '-' ? 1 : 0;
        if (i >= text.Length) return false;
        bool dot = false, digit = false;
        for (; i < text.Length; i++)
        {
            char c = text[i];
            if (c is >= '0' and <= '9') { digit = true; continue; }
            if (c == '.' && !dot && digit) { dot = true; continue; }
            return false;
        }
        return digit && !(dot && text[^1] == '.');
    }

    internal static JsonObject Snapshot(JsonObject usage)
    {
        // 官方文档只给语义，未给字段名；按候选键逐一尝试，全部落空则整次失败。
        string? available = First(usage, "available_credits", "available", "available_points", "balance");
        if (available is null) throw new InvalidDataException("available");
        var snapshot = new JsonObject
        {
            ["accountSource"] = "oauth",
            ["available"] = available,
            ["unit"] = "积分",
            ["queriedAt"] = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'",
                System.Globalization.CultureInfo.InvariantCulture)
        };
        void Optional(string name, params string[] keys)
        {
            if (First(usage, keys) is string value) snapshot[name] = value;
        }
        Optional("frozen", "frozen_credits", "frozen", "frozen_points");
        Optional("usedToday", "used_today", "today_used", "today_usage");
        Optional("usedMonth", "used_month", "month_used", "monthly_usage");
        return snapshot;
    }

    internal static string? First(JsonObject usage, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (Decimal(usage, key) is string direct) return direct;
            if (Decimal(usage, "data", key) is string nested) return nested;
        }
        return null;
    }

    // MOSS 文本快照例外（契约 2026-12-22 修订，仅限 MOSS get_usage）。
    // 上游无 outputSchema，只返回英文散文；此处按固定标签全匹配解析，
    // 任一必填缺失、数值非法、标签重复或匹配块不唯一即整次失败，绝不放宽去凑数值。
    // 官方一旦提供 structuredContent，调用方必须优先走结构化路径，本方法停用。
    internal static JsonObject? FromMossText(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 4096) return null;

        // 标签存在性用宽松捕获判定：标签在但数值非法必须整次失败，
        // 不能因为严格正则不匹配就当作“标签缺失”而静默省略。
        string? Unique(string label, string trailing)
        {
            var matches = System.Text.RegularExpressions.Regex.Matches(
                text, label + @"([^\s;)\n]+)" + trailing,
                System.Text.RegularExpressions.RegexOptions.CultureInvariant);
            if (matches.Count > 1) throw new InvalidDataException("ambiguous");
            if (matches.Count == 0) return null;
            string value = matches[0].Groups[1].Value;
            return IsDecimal(value) ? value : throw new InvalidDataException("number");
        }

        // available 必填：缺失即整次失败。
        string? available = Unique(@"Available credits: ", "");
        if (available is null) return null;

        var snapshot = new JsonObject
        {
            ["accountSource"] = "oauth",
            ["available"] = available,
            ["unit"] = "积分",
            ["queriedAt"] = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'",
                System.Globalization.CultureInfo.InvariantCulture)
        };
        // 可选项：标签缺失则省略；标签存在但数值非法由 Unique 抛出，整次失败。
        void Optional(string name, string label, string trailing)
        {
            if (Unique(label, trailing) is string value) snapshot[name] = value;
        }
        Optional("frozen", @"\(", @" frozen\)");
        Optional("usedToday", @"Used today: ", "");
        Optional("usedMonth", @"used this month: ", "");
        return snapshot;
    }
}
