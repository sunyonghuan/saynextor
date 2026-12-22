global using System.Text;
global using System.Text.Json;
global using System.Text.Json.Nodes;
global using System.Threading.Channels;
global using static Netor.Saynextor.Providers.Moss.Protocol;

namespace Netor.Saynextor.Providers.Moss;

internal sealed class Fault(string code, string? field = null, string? stage = null) : Exception(code)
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
            // 余额通道（带 stage）是 OAuth 授权，不是语音密钥问题。
            "auth_failed" => stage == null ? "服务拒绝鉴权，请检查密钥。" : "账户授权已失效，请重新连接。",
            "network_error" => "无法维持实时连接。",
            "unsupported_capability" => "当前版本不支持此能力。",
            _ => Message
        },
        ["details"] = stage != null ? new JsonObject { ["stage"] = stage }
            : field == null ? new JsonObject() : new JsonObject { ["field"] = field }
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
            ["id"] = "moss", ["version"] = typeof(Protocol).Assembly.GetName().Version!.ToString(3), ["protocolMajor"] = 1,
            ["protocolMinor"] = 1, ["capabilities"] = new JsonArray(JsonValue.Create("doctor"), JsonValue.Create("voices.list"), JsonValue.Create("voices.preview"), JsonValue.Create("models.list"), JsonValue.Create("balance.query"), JsonValue.Create("balance.oauth"))
        };
        if (!describe) o["role"] = "provider";
        else
        {
            o["displayName"] = "MOSS Live";
            o["configVersion"] = 1;
            // 余额契约：MOSS 只允许 oauth + fixed + 空 configFields，绝不读取语音 apiKey。
            o["balance"] = new JsonObject
            {
                ["credentialMode"] = "oauth", ["endpointMode"] = "fixed",
                ["configFields"] = new JsonArray()
            };
            o["configSchema"] = JsonNode.Parse("""
                {"type":"object","required":["apiKey"],"additionalProperties":false,"properties":{
                  "apiKey":{"type":"string","title":"API 密钥","format":"secret","minLength":1},
                  "voiceId":{"type":"string","title":"音色","x-source":"provider.voices.list","minLength":1,"maxLength":256},
                  "model":{"type":"string","title":"模型","default":"moss-live-1.1",
                    "x-source":"provider.models.list",
                    "enum":["moss-live-1.1","moss-live-1.1-2026-12-03","moss-live-1.0"]},
                  "welcomeText":{"type":"string","title":"欢迎语（留空关闭）","description":"手动开启或语音唤醒成功后朗读一次，留空不播报。","default":"你好，我是小未来，有什么可以帮你？","maxLength":2000},
                  "instructions":{"type":"string","title":"系统提示词","description":"设置回答风格和对话规则，留空使用模型默认行为；未修改时由宿主统一下发系统默认提示词。","default":"","maxLength":16000}
                }}
                """);
        }
        return o;
    }

    public static JsonObject Config(JsonObject payload)
    {
        if (payload["config"] is not JsonObject c || c.Any(k => k.Key is not ("apiKey" or "voiceId" or "model" or "instructions" or "welcomeText")))
            throw new Fault("invalid_argument", "config");
        if (c.Need("apiKey").Any(ch => ch < 33 || ch > 126)) throw new Fault("invalid_argument", "apiKey");
        if (c.ContainsKey("voiceId") && (c.Str("voiceId") is not { Length: > 0 and <= 256 } id ||
            id.Any(ch => char.IsControl(ch) || char.IsWhiteSpace(ch)) || id == c.Str("apiKey")))
            throw new Fault("invalid_argument", "voiceId");
        // 模型目录契约：configure 只做格式校验，成员有效性由会话启动时上游裁决。
        if (c.ContainsKey("model") && (c.Str("model") is not { Length: > 0 and <= 256 } model ||
            model.Any(ch => char.IsControl(ch) || char.IsWhiteSpace(ch)) || model == c.Str("apiKey")))
            throw new Fault("invalid_argument", "model");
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
