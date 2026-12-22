namespace Netor.Saynextor.Providers.Aliyun;

internal sealed partial class Live
{
    internal ToolDirectory? Catalog { get; set; }
    private readonly Channel<Request> updates = Channel.CreateBounded<Request>(1);
    private (Request Request, ToolDirectory Next)? updating;
    private bool updatesBlocked;

    public void UpdateDirectory(Request request)
    {
        if (!updates.Writer.TryWrite(request)) request.Reply(error: new Fault("busy"));
    }

    // Startup window: the session pump is not running yet, so a directory that arrives before
    // Connected cannot be confirmed through session.update. Accept it at once (the Host needs the
    // ACK to finish its own startup), keep only the newest one, and let Initialize send it with
    // the first session.update. Upstream rejection then surfaces as the session's own error.
    private readonly object stagedGate = new();
    private ToolDirectory? staged;
    public bool AcceptsStagedDirectory => !active;
    public void StageDirectory(Request request)
    {
        var next = ToolDirectory.Read(request.Payload, Catalog);
        ToolDirectory? superseded;
        lock (stagedGate) { superseded = staged; staged = next; }
        request.Reply(new() { ["revision"] = next.Revision });
    }
    private ToolDirectory? TakeStagedDirectory()
    {
        ToolDirectory? taken;
        lock (stagedGate) { taken = staged; staged = null; }
        return taken;
    }

    private static JsonObject Update(ToolDirectory next) => new()
    {
        ["type"] = "session.update",
        ["session"] = new JsonObject { ["tools"] = next.Functions.DeepClone() }
    };

    // session.updated echoes the accepted tool list; match by alias or qualified name.
    // The legacy dashscope model accepts tools but omits them from the echo (verified
    // against the live service 2026-12-22); a successful session.updated without an
    // error is then the only confirmation available.
    private static bool Confirmed(ToolDirectory next, JsonObject? session)
    {
        if (session == null) return false;
        if (!session.ContainsKey("tools")) return true;
        if (session["tools"] is not JsonArray tools || tools.Count != next.Names.Count) return false;
        var seen = new HashSet<string>();
        foreach (var node in tools)
        {
            string? name = node?["function"]?.AsObject().Str("name") ?? node?.AsObject().Str("name");
            if (string.IsNullOrEmpty(name) || !seen.Add(name)) return false;
        }
        return seen.SetEquals(next.Names.Keys) || seen.SetEquals(next.Names.Values);
    }

    private async Task PumpDirectory()
    {
        if (updating is { } current && current.Request.Deadline.IsCancellationRequested)
        {
            // No upstream correlation id: never attribute a late ACK to a different revision.
            updatesBlocked = true;
            toolsReady = false;
            updating = null;
            current.Request.Reply(error: current.Request.Expired);
        }
        if (updating != null || !updates.Reader.TryRead(out var request)) return;
        try
        {
            if (updatesBlocked) throw new Fault("unsupported_capability", "items");
            if (request.Deadline.IsCancellationRequested) throw request.Expired;
            var next = ToolDirectory.Read(request.Payload, Catalog);
            updating = (request, next);
            await Control(Update(next), stop.Token);
        }
        catch (Fault f) { updating = null; request.Reply(error: f); }
    }

    private void EndUpdates()
    {
        updates.Writer.TryComplete();
        if (updating is { } current) current.Request.Reply(error: new Fault("stale_session"));
        while (updates.Reader.TryRead(out var request)) request.Reply(error: new Fault("stale_session"));
    }
    // Diagnostics for the tool directory actually handed to the upstream. Separate from voice.log
    // because VoiceLog only admits a fixed set of codes.
    private void ToolsLog(string line)
    {
        try
        {
            var dir = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "data", "diagnostics"));
            using var mutex = new Mutex(false, "Local\\SaynextorToolsLog");
            try { if (!mutex.WaitOne(50)) return; } catch (AbandonedMutexException) { }
            try { File.AppendAllText(Path.Combine(dir.FullName, "tools.log"), $"{DateTime.UtcNow:O} {line}\n"); }
            finally { mutex.ReleaseMutex(); }
        }
        catch (Exception) { }
    }

    internal Func<string, JsonObject, Action<string>, CancellationToken, Task>? InvokeTool { get; init; }
    private readonly CancellationTokenSource toolLife = new();
    private readonly HashSet<string> seen = new();
    private readonly Dictionary<string, CancellationTokenSource> executing = new();
    private readonly Channel<(string Call, string Output, bool Hangup)> results =
        Channel.CreateUnbounded<(string, string, bool)>();
    private bool toolsReady;

    private async Task<bool> ToolEvent(string type, JsonObject msg)
    {
        if (updating is { } change && type is ("session.updated" or "error"))
        {
            updating = null;
            if (type == "session.updated" && Confirmed(change.Next, msg["session"] as JsonObject) &&
                !change.Request.Deadline.IsCancellationRequested)
            {
                Catalog = change.Next;
                toolsReady = true;
                change.Request.Reply(new() { ["revision"] = Catalog.Revision });
                ToolsLog($"hot update confirmed rev={Catalog.Revision} tools={Catalog.Names.Count}");
            }
            else
            {
                if (type == "error") updatesBlocked = true;
                toolsReady = false;
                change.Request.Reply(error: new Fault("unsupported_capability", "items"));
            }
            return true;
        }
        if (!toolsReady) return false;
        switch (type)
        {
            case "response.function_call_arguments.done":
                QueueTool(msg);
                return true;
            case "response.done":
                if (msg["response"] is JsonObject response && response["output"] is JsonArray output)
                    foreach (var node in output)
                        if (node is JsonObject call && call.Str("type") == "function_call" && call.Str("status") == "completed") QueueTool(call);
                // A tool-only response carries no message item: fall through so Handle
                // still retires the run and returns the session to listening.
                if (msg["response"]?["output"] is JsonArray items &&
                    items.All(n => n is JsonObject o && o.Str("type") == "function_call")) return false;
                return true;
            default: return false;
        }
    }

    private void QueueTool(JsonObject call)
    {
        if (call.Str("call_id") is not { Length: > 0 } id || seen.Count >= 4096 || !seen.Add(id)) return;
        if (call.Str("name") is not string alias || !Catalog!.Names.TryGetValue(alias, out var name))
        {
            results.Writer.TryWrite((id, "tool_not_found", false));
            return;
        }
        if (executing.Count >= 32)
        {
            results.Writer.TryWrite((id, "busy", false));
            return;
        }
        var cancel = CancellationTokenSource.CreateLinkedTokenSource(toolLife.Token);
        executing.Add(id, cancel);
        _ = Task.Run(async () =>
        {
            try
            {
                var args = Parse(Encoding.UTF8.GetBytes(call.Need("arguments")));
                var request = new JsonObject { ["callId"] = id, ["name"] = name, ["arguments"] = args };
                await InvokeTool!(Id, request, value => results.Writer.TryWrite((id, value, name == "host.hangup")), cancel.Token);
            }
            catch (OperationCanceledException) { }
            catch { results.Writer.TryWrite((id, "invalid_argument", false)); }
        });
    }

    // Only the session pump writes the socket. Pipe callbacks just enqueue data.
    // After each tool output the model needs an explicit response.create to continue.
    private async Task FlushTools(CancellationToken token, bool finishing)
    {
        while (results.Reader.TryRead(out var result))
        {
            if (executing.Remove(result.Call, out var cts)) cts.Dispose();
            if (finishing && !result.Hangup) continue;
            bool accepted = result.Hangup && result.Output == "{\"accepted\":true}";
            await Control(new()
            {
                ["type"] = "conversation.item.create",
                ["item"] = new JsonObject
                {
                    ["type"] = "function_call_output", ["call_id"] = result.Call, ["output"] = result.Output
                }
            }, accepted ? CancellationToken.None : token);
            if (!accepted && !finishing)
                await Control(new() { ["type"] = "response.create" }, token);
            if (!finishing) return;
        }
    }
}
