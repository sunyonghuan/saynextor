global using System.Text;
global using System.Text.Json;
global using System.Text.Json.Nodes;
global using System.Threading.Channels;
global using static Netor.Saynextor.Providers.Local.Protocol;

namespace Netor.Saynextor.Providers.Local;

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
            "auth_failed" => "服务拒绝鉴权，请检查密钥。",
            "network_error" => "无法维持连接或服务不可达。",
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
    public const string Id = "local";
    // 版本取自程序集，与 plugin.json 的 version 保持一致（与 MOSS、阿里云一致）。
    public static readonly string Version = typeof(Protocol).Assembly.GetName().Version!.ToString(3);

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
            ["id"] = Id, ["version"] = Version, ["protocolMajor"] = 1,
            ["protocolMinor"] = 1,
            ["capabilities"] = new JsonArray(JsonValue.Create("doctor"), JsonValue.Create("models.list"))
        };
        if (!describe) o["role"] = "provider";
        else
        {
            o["displayName"] = "本地语音";
            o["configVersion"] = 1;
            o["configSchema"] = JsonNode.Parse("""
                {"type":"object","additionalProperties":false,"properties":{
                  "llmProtocol":{"type":"string","title":"协议","enum":["deepseek","openai"],"default":"deepseek","x-inline":"provider"},
                  "llmBaseUrl":{"type":"string","title":"服务地址","x-placeholder":"留空用协议默认","default":""},
                  "apiKey":{"type":"string","title":"LLM API 密钥","format":"secret","default":""},
                  "llmModel":{"type":"string","title":"模型","x-source":"provider.models.list","x-placeholder":"请选择模型","default":""},
                  "sttModel":{"type":"string","title":"STT 模型","x-placeholder":"留空用内置流式模型","default":"sherpa-onnx-x-asr-480ms-streaming-zipformer-transducer-zh-en-punct-int8-2026-06-05"},
                  "ttsRate":{"type":"string","title":"晓晓语速","x-placeholder":"-100 ~ 100，0 为正常","default":"0"},
                  "welcomeText":{"type":"string","title":"欢迎语（留空关闭）","default":""},
                  "instructions":{"type":"string","title":"系统提示词","default":""}
                }}
                """);
        }
        return o;
    }

    private static readonly string[] Keys =
        ["llmProtocol", "llmBaseUrl", "apiKey", "llmModel", "sttModel", "ttsRate", "welcomeText", "instructions"];

    public static JsonObject Config(JsonObject payload)
    {
        if (payload["config"] is not JsonObject c || c.Any(k => Array.IndexOf(Keys, k.Key) < 0))
            throw new Fault("invalid_argument", "config");
        string protocol = c.ContainsKey("llmProtocol") ? c.Str("llmProtocol") ?? "" : "deepseek";
        if (protocol is not ("deepseek" or "openai")) throw new Fault("invalid_argument", "llmProtocol");
        if (c.ContainsKey("llmBaseUrl") && !ValidUrl(c.Str("llmBaseUrl"))) throw new Fault("invalid_argument", "llmBaseUrl");
        if (c.ContainsKey("apiKey") && (c.Str("apiKey") is not string key || key.Any(ch => ch < 33 || ch > 126)))
            throw new Fault("invalid_argument", "apiKey");
        if (protocol == "deepseek" && string.IsNullOrEmpty(c.Str("apiKey"))) throw new Fault("invalid_argument", "apiKey");
        // 模型由目录（provider.models.list）选择：允许留空（回落默认模型），只做格式校验。
        if (c.ContainsKey("llmModel"))
        {
            string? model = c.Str("llmModel");
            if (model == null || model.Length > 256 || model.Any(char.IsControl) || model.Any(char.IsWhiteSpace))
                throw new Fault("invalid_argument", "llmModel");
        }
        // 空串等价于留空：回落到内置流式模型 / 语速 0（schema 占位提示即此语义）。
        if (c.ContainsKey("sttModel") && c.Str("sttModel") is { Length: > 0 } stt &&
            (stt.Length > 256 || stt.Any(ch => ch is '/' or '\\' or ':' || char.IsControl(ch) || char.IsWhiteSpace(ch))))
            throw new Fault("invalid_argument", "sttModel");
        if (c.ContainsKey("ttsRate") && c.Str("ttsRate") is { Length: > 0 } rate &&
            (!int.TryParse(rate, out int r) || r is < -100 or > 100))
            throw new Fault("invalid_argument", "ttsRate");
        if (c.ContainsKey("instructions") && (c.Str("instructions") is not string ins || ins.EnumerateRunes().Count() > 16000))
            throw new Fault("invalid_argument", "instructions");
        if (c.ContainsKey("welcomeText") && (c.Str("welcomeText") is not string wt || wt.EnumerateRunes().Count() > 2000))
            throw new Fault("invalid_argument", "welcomeText");
        return c;
    }

    private static bool ValidUrl(string? text)
    {
        if (string.IsNullOrEmpty(text)) return true;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)) return false;
        return uri.Scheme is "http" or "https" && string.IsNullOrEmpty(uri.Query) &&
            string.IsNullOrEmpty(uri.UserInfo) && text.All(ch => ch > 32 && ch < 127);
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