using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Netor.Saynextor.Tools.Command;

internal sealed class Fault(string code, string? field = null) : Exception(code)
{
    public JsonObject Body() => new()
    {
        ["code"] = Message,
        ["retryable"] = Message is "network_error" or "busy" or "timeout",
        ["message"] = Message,
        ["details"] = field == null ? new JsonObject() : new JsonObject { ["field"] = field }
    };
}

// JSON Lines over stdin/stdout: one UTF-8 JSON object per line, LF terminated.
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
        o.Str(key) is { Length: > 0 } s ? s : throw new Fault("invalid_argument", key);

    public static JsonObject Identity() => new()
    {
        ["id"] = "command", ["role"] = "tools",
        ["version"] = typeof(Protocol).Assembly.GetName().Version!.ToString(3),
        ["protocolMajor"] = 1, ["protocolMinor"] = 1,
        ["capabilities"] = new JsonArray()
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
