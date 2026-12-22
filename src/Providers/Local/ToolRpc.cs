namespace Netor.Saynextor.Providers.Local;

internal sealed record ToolDirectory(long Revision, JsonArray Functions, Dictionary<string, string> Names)
{
    public static ToolDirectory Read(JsonObject p, ToolDirectory? previous)
    {
        if (p["revision"] is not JsonValue v || !v.TryGetValue<long>(out long rev) || rev is < 1 or > Max ||
            p["items"] is not JsonArray items) throw new Fault("invalid_argument");
        if (previous != null && rev <= previous.Revision) throw new Fault("conflict");
        var result = new ToolDirectory(rev, new(), new(StringComparer.Ordinal));
        foreach (var node in items)
        {
            if (node is not JsonObject item || item["inputSchema"] is not JsonObject schema || schema.Str("type") != "object")
                throw new Fault("invalid_argument", "items");
            string name = item.Need("name");
            var parts = name.Split('.');
            if (parts.Length != 2 || parts.Any(string.IsNullOrEmpty) || !char.IsAsciiLetterLower(parts[0][0]) ||
                parts[0].Any(c => !char.IsAsciiLetterLower(c) && !char.IsAsciiDigit(c) && c != '-') ||
                !char.IsAsciiLetter(parts[1][0]) || parts[1].Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_') ||
                (parts[0] == "host" && name != "host.hangup")) throw new Fault("invalid_argument", "name");
            // Neither '-' nor '.' can appear in the local name; the owner never contains '_'.
            string alias = parts[0].Replace("-", "_h") + "_d" + parts[1];
            if (alias.Length > 64)
                alias = alias[..31] + "_" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(name)))[..32];
            if (!result.Names.TryAdd("host." + alias, name)) throw new Fault("conflict", name);
            result.Functions.Add((JsonNode)new JsonObject
            {
                ["toolId"] = "host." + alias, ["namespace"] = "host", ["displayName"] = alias,
                ["description"] = item.Str("description") ?? throw new Fault("invalid_argument", "description"),
                ["inputSchemaJson"] = schema.ToJsonString(), ["executionTarget"] = 1, ["isIdempotent"] = false
            });
        }
        return result;
    }
}

internal sealed partial class Program
{
    private volatile ToolDirectory? directory;
    private sealed class PendingTool(string session, string call, int timeout)
    {
        internal readonly string Session = session, Call = call;
        internal readonly long Until = Environment.TickCount64 + timeout;
        internal readonly TaskCompletionSource<JsonElement> Result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal string? WireId;
    }
    private readonly Dictionary<JsonObject, PendingTool> queued = new();
    private readonly Dictionary<string, PendingTool> sentTools = new();

    private bool Bind(JsonObject frame, string wireId)
    {
        lock (queued)
        {
            if (!queued.Remove(frame, out var pending)) return false;
            long left = pending.Until - Environment.TickCount64;
            if (left <= 0)
            {
                pending.Result.TrySetException(new Fault("timeout"));
                return false;
            }
            frame["timeoutMs"] = (int)left;
            sentTools.Add(pending.WireId = wireId, pending);
            return true;
        }
    }

    private async Task<JsonElement> Ask(string sid, JsonObject payload, int timeout, CancellationToken ct)
    {
        JsonObject frame = new() { ["kind"] = "command", ["name"] = "tool.request", ["sessionId"] = sid, ["payload"] = payload };
        if (Encoding.UTF8.GetByteCount(frame.ToJsonString()) > Limit - 128) throw new Fault("frame_too_large");
        var pending = new PendingTool(sid, payload.Need("callId"), timeout);
        lock (queued)
        {
            if (queued.Count + sentTools.Count >= 32 || ct.IsCancellationRequested) throw new Fault("busy");
            queued.Add(frame, pending);
            Emit(frame);
        }
        try { return await pending.Result.Task.WaitAsync(TimeSpan.FromMilliseconds(timeout), ct); }
        catch (TimeoutException) { throw new Fault("timeout"); }
        finally
        {
            lock (queued)
            {
                queued.Remove(frame);
                if (pending.WireId is string id && sentTools.Remove(id)) Publish("rpc.cancel", null, new() { ["requestId"] = id });
            }
        }
    }

    private void Complete(JsonObject frame)
    {
        lock (queued)
        {
            string id = frame.Need("replyTo");
            if (!sentTools.TryGetValue(id, out var pending) || pending.Session != frame.Str("sessionId")) return;
            var body = frame["payload"]!.AsObject();
            sentTools.Remove(id);
            if (frame.Str("kind") == "error") pending.Result.TrySetException(new Fault(body.Str("code") ?? "internal_error"));
            else if (body.Str("callId") != pending.Call || !body.ContainsKey("value"))
                pending.Result.TrySetException(new Fault("protocol_error"));
            else pending.Result.TrySetResult(JsonElement.Parse(body["value"]?.ToJsonString() ?? "null"));
        }
    }
}
