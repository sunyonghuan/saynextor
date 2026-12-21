using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Netor.Saynextor.Tools.Notes;

internal sealed class Fault(string code) : Exception(code)
{
    public JsonObject Body() => new()
    {
        ["code"] = Message, ["retryable"] = Message is "network_error" or "busy" or "timeout",
        ["message"] = Message switch
        {
            "invalid_argument" => "请检查参数的类型和取值。",
            "tool_disabled" => "工具已停用。",
            "stale_session" => "会话已结束。",
            "cancelled" => "调用已取消。",
            _ => Message
        },
        ["details"] = new JsonObject()
    };
}

// JSON Lines over stdin/stdout. One JSON object per line, UTF-8, LF terminated.
// stdout carries protocol only; diagnostics go to stderr.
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
        o.Str(key) is { Length: > 0 } s ? s : throw new Fault("invalid_argument");

    public static JsonObject Identity() => new()
    {
        ["id"] = "notes", ["role"] = "tools", ["version"] = typeof(Protocol).Assembly.GetName().Version!.ToString(3), ["protocolMajor"] = 1,
        ["protocolMinor"] = 1, ["capabilities"] = new JsonArray()
    };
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