global using System.Text;
global using System.Text.Json;
global using System.Text.Json.Nodes;
global using System.Threading.Channels;
global using static Netor.Saynextor.Providers.Aliyun.Protocol;

namespace Netor.Saynextor.Providers.Aliyun;

internal sealed class Fault(string code, string? field = null) : Exception(code)
{
    public string? Field => @field;
    public JsonObject Body() => new()
    {
        ["code"] = Message, ["retryable"] = Message is "network_error" or "busy" or "timeout",
        ["message"] = Message switch
        {
            "invalid_argument" => "请检查指定字段的类型和取值。",
            "device_unavailable" => "默认录音或播放设备不可用，请检查系统默认设备。",
            "audio_backend_unavailable" => "供应商音频组件缺失或无法加载，请重新安装完整程序包。",
            "auth_failed" => "服务拒绝鉴权，请检查密钥。",
            "network_error" => "无法维持实时连接。",
            "unsupported_capability" => "当前版本不支持此能力。",
            _ => Message
        },
        ["details"] = field == null ? new JsonObject() : new JsonObject { ["field"] = field }
    };
}

internal static class Protocol
{
    public const int Limit = 1024 * 1024;
    public const long Max = 9007199254740991;
    public static JsonObject Parse(byte[] bytes)
    {
        string text = new UTF8Encoding(false, true).GetString(bytes);
        using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { AllowDuplicateProperties = false });
        return JsonNode.Parse(text)!.AsObject();
    }

    public static string? Str(this JsonObject o, string key) =>
        o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    public static string Need(this JsonObject o, string key) =>
        o.Str(key) is { Length: > 0 } s ? s : throw new Fault("invalid_argument", key);

    public static JsonObject Identity(bool describe)
    {
        JsonObject o = new()
        {
            ["id"] = "aliyun", ["version"] = typeof(Protocol).Assembly.GetName().Version!.ToString(3), ["protocolMajor"] = 1,
            ["protocolMinor"] = 1, ["capabilities"] = new JsonArray(JsonValue.Create("doctor"), JsonValue.Create("voices.list"), JsonValue.Create("voices.preview"), JsonValue.Create("models.list"))
        };
        if (!describe) o["role"] = "provider";
        else
        {
            o["displayName"] = "阿里云百炼实时语音";
            o["configVersion"] = 1;
            o["configSchema"] = JsonNode.Parse("""
                {"type":"object","required":["apiKey"],"additionalProperties":false,"properties":{
                  "apiKey":{"type":"string","title":"API 密钥","format":"secret","minLength":1},
                  "voiceId":{"type":"string","title":"音色","x-source":"provider.voices.list","minLength":1,"maxLength":256},
                  "model":{"type":"string","title":"模型(价格:北京)","description":"","x-source":"provider.models.list","default":"qwen-audio-3.1-realtime-flash(工具)(音·入￥6/M 出￥12/M,推荐)"},
                  "workspaceId":{"type":"string","title":"业务空间 ID","description":"仅 qwen3.8 模型必填，使用业务空间专属域名；其他模型留空。","default":"","maxLength":128},
                  "region":{"type":"string","title":"地域","default":"cn-beijing","enum":["cn-beijing","ap-southeast-1"]},
                  "welcomeText":{"type":"string","title":"欢迎语（留空关闭）","description":"手动开启或语音唤醒成功后朗读一次，留空不播报。","default":"你好，我是小未来，有什么可以帮你？","maxLength":2000},
                  "instructions":{"type":"string","title":"系统提示词","description":"设置回答风格和对话规则，留空使用模型默认行为；未修改时由宿主统一下发系统默认提示词。","default":"","maxLength":16000}
                }}
                """);
        }
        if (describe) o["configSchema"]!["properties"]!["model"]!["description"] = ModelMenu();
        return o;
    }

    internal const string LegacyModel = "qwen3-omni-flash-realtime-2025-09-15";

    // Verified against the live service and the official pricing page on 2026-12-22.
    // Prices: yuan per million tokens, Beijing, (text in, audio in, text out, audio out).
    internal static readonly (string Id, string Note, double Tin, double Ain, double Tout, double Aout)[] Models =
    [
        ("qwen-audio-3.1-realtime-flash", "推荐,最便宜", 1.5, 6, 4.5, 12),
        ("qwen-audio-3.0-realtime-flash", "", 1.5, 6, 4.5, 12),
        ("qwen-audio-3.1-realtime-plus", "", 5, 40, 40, 150),
        ("qwen-audio-3.0-realtime-plus", "", 5, 40, 40, 150),
        ("qwen3-omni-flash-realtime-2025-09-15", "", 2.2, 3.9, 8.3, 75.1),
        ("qwen3.5-omni-flash-realtime", "", 3.3, 27, 20, 107),
        ("qwen3.5-omni-plus-realtime", "", 10, 80, 60, 300),
        ("qwen3.8-omni-flash-realtime", "需业务空间", 1.5, 6, 4.5, 12),
    ];

    public static bool IsAudio(string? id) => id != null && id.StartsWith("qwen-audio-", StringComparison.Ordinal);

    private static string Fmt(double v) => v.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);

    public static string ModelMenu()
    {
        var parts = new List<string>();
        foreach (var m in Models)
        {
            string extra = m.Note.Length > 0 ? "," + m.Note : "";
            parts.Add($"{m.Id}(工具)(文·入￥{Fmt(m.Tin)}/M 出￥{Fmt(m.Tout)}/M,音·入￥{Fmt(m.Ain)}/M 出￥{Fmt(m.Aout)}/M{extra})");
        }
        return string.Join(";", parts) + ".M=百万Token,官方计费单位;北京,2026-12-22官方计费页+实测;(工具)=Function Calling.";
    }

    // The model field may carry a human price annotation after the id, e.g.
    // "qwen3.5-omni-flash-realtime（输入音频27 输出音频107）". Only the id is sent upstream.
    public static string? ModelId(string? value)
    {
        if (value is null) return null;
        int cut = value.IndexOfAny(['（', '(', ' ', '\t']);
        return cut < 0 ? value : value[..cut];
    }

    // The workspace-scoped host is mandatory for qwen3.8 and optional for the rest.
    public static string Host(JsonObject c)
    {
        string region = c.Str("region") ?? "cn-beijing";
        string workspace = c.Str("workspaceId") ?? "";
        if (workspace.Length > 0) return workspace + "." + region + ".maas.aliyuncs.com";
        // Only qwen3.8 mandates the workspace host; every other verified model still
        // works on the shared dashscope endpoint (probed 2026-12-22).
        if (ModelId(c.Str("model")) == "qwen3.8-omni-flash-realtime")
            throw new Fault("invalid_argument", "workspaceId");
        return region == "ap-southeast-1" ? "dashscope-intl.aliyuncs.com" : "dashscope.aliyuncs.com";
    }

    public static JsonObject Config(JsonObject payload)
    {
        if (payload["config"] is not JsonObject c || c.Any(k => k.Key is not ("apiKey" or "voiceId" or "model" or "instructions" or "welcomeText" or "workspaceId" or "region")))
            throw new Fault("invalid_argument", "config");
        if (c.Need("apiKey").Any(ch => ch < 33 || ch > 126)) throw new Fault("invalid_argument", "apiKey");
        if (c.ContainsKey("voiceId") && (c.Str("voiceId") is not { Length: > 0 and <= 256 } id ||
            id.Any(ch => char.IsControl(ch) || char.IsWhiteSpace(ch)) || id == c.Str("apiKey")))
            throw new Fault("invalid_argument", "voiceId");
        // 模型目录契约：configure 只做格式校验，成员有效性由会话启动时上游裁决。
        if (c.ContainsKey("model") && (ModelId(c.Str("model")) is not { Length: > 0 and <= 256 } model ||
            model.Any(ch => char.IsControl(ch) || char.IsWhiteSpace(ch)) || model == c.Str("apiKey")))
            throw new Fault("invalid_argument", "model");
        if (c.ContainsKey("region") && c.Str("region") is not ("cn-beijing" or "ap-southeast-1"))
            throw new Fault("invalid_argument", "region");
        if (c.ContainsKey("workspaceId") && (c.Str("workspaceId") is not string ws || ws.Length > 128 ||
            ws.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch != '-' && ch != '_')))
            throw new Fault("invalid_argument", "workspaceId");
        if (ModelId(c.Str("model")) == "qwen3.8-omni-flash-realtime" && string.IsNullOrEmpty(c.Str("workspaceId")))
            throw new Fault("invalid_argument", "workspaceId");
        if (c.ContainsKey("instructions") && (c.Str("instructions") is not string s || s.EnumerateRunes().Count() > 16000))
            throw new Fault("invalid_argument", "instructions");
        if (c.ContainsKey("welcomeText") && (c.Str("welcomeText") is not string text || text.EnumerateRunes().Count() > 2000))
            throw new Fault("invalid_argument", "welcomeText");
        return c;
    }
}

internal sealed class Request(JsonObject frame, Action<JsonObject> emit) : IDisposable
{
    public string Id => frame.Need("id");
    public string Name => frame.Need("name");
    public string? Sid => frame.Str("sessionId");
    public JsonObject Payload => frame["payload"]!.AsObject();
    public readonly CancellationTokenSource Deadline = new(frame["timeoutMs"]!.GetValue<int>());
    private bool cancelled;
    public void Cancel() { cancelled = true; Deadline.Cancel(); }
    public Fault Expired => new(cancelled ? "cancelled" : "timeout");
    public TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public void Reply(JsonObject? result = null, Fault? error = null)
    {
        if (!Done.TrySetResult()) return;
        JsonObject response = new()
        {
            ["kind"] = error == null ? "result" : "error", ["replyTo"] = Id,
            ["name"] = Name, ["payload"] = error?.Body() ?? result ?? new JsonObject()
        };
        if (Sid != null) response["sessionId"] = Sid;
        emit(response);
    }
    public void Dispose() => Deadline.Dispose();
}
