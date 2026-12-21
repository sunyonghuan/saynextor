namespace Netor.Saynextor.Providers.Aliyun;

internal sealed record ToolDirectory(long Revision, JsonArray Functions, Dictionary<string, string> Names)
{
    public static ToolDirectory Read(JsonObject p, ToolDirectory? previous)
    {
        if (p["revision"] is not JsonValue v || !v.TryGetValue<long>(out long rev) || rev is < 1 or > Max ||
            p["items"] is not JsonArray items) throw new Fault("invalid_argument");
        if (previous != null && rev <= previous.Revision) throw new Fault("conflict");
        var result = new ToolDirectory(rev, new(), new());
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
            if (alias.Length > 64 || result.Names.Count >= 128) throw new Fault("unsupported_capability", name);
            if (!result.Names.TryAdd(alias, name)) throw new Fault("conflict", name);
            result.Functions.Add((JsonNode)new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = alias, ["description"] = item.Need("description"),
                    ["parameters"] = schema.DeepClone()
                }
            });
        }
        return result;
    }
}

internal sealed partial class Program
{
    private ToolDirectory? directory;
    private sealed class PendingTool(string session, string call, Action<string> deliver)
    {
        internal readonly string Session = session, Call = call;
        internal readonly long Until = Environment.TickCount64 + 30000;
        internal readonly TaskCompletionSource<string> Result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal string? WireId;
        internal void Finish(string value)
        {
            if (Result.TrySetResult(value)) deliver(value);
        }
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
                pending.Finish("timeout");
                return false;
            }
            frame["timeoutMs"] = (int)left;
            sentTools.Add(pending.WireId = wireId, pending);
            return true;
        }
    }

    private async Task Ask(string sid, JsonObject payload, Action<string> deliver, CancellationToken ct)
    {
        JsonObject frame = new() { ["kind"] = "command", ["name"] = "tool.request", ["sessionId"] = sid, ["payload"] = payload };
        if (Encoding.UTF8.GetByteCount(frame.ToJsonString()) > Limit - 128) { deliver("frame_too_large"); return; }
        var pending = new PendingTool(sid, payload.Need("callId"), deliver);
        lock (queued)
        {
            if (queued.Count + sentTools.Count >= 32 || ct.IsCancellationRequested) { deliver("busy"); return; }
            queued.Add(frame, pending);
            Emit(frame);
        }
        try { await pending.Result.Task.WaitAsync(TimeSpan.FromSeconds(30), ct); }
        catch (TimeoutException) { pending.Finish("timeout"); }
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
            string output;
            if (frame.Str("kind") == "error") output = body.Str("code") ?? "internal_error";
            else if (body.Str("callId") != pending.Call || !body.ContainsKey("value")) output = "protocol_error";
            else output = body["value"]?.ToJsonString() ?? "null";
            sentTools.Remove(id);
            pending.Finish(output);
        }
    }
}
