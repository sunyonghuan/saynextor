namespace Netor.Seenextor.Providers.Moss;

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

    private static JsonObject Update(ToolDirectory next) => new()
    {
        ["action"] = "session.update",
        ["session"] = new JsonObject { ["tools"] = next.Functions.DeepClone() }
    };

    private static bool Confirmed(ToolDirectory next, JsonObject data) =>
        data.Str("error") == "" && data["tools"] is JsonArray names && names.Count == next.Names.Count &&
        names.All(n => n?.GetValueKind() == JsonValueKind.String) &&
        new HashSet<string>(names.Select(n => n!.GetValue<string>())).SetEquals(next.Names.Keys);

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
    internal Func<string, JsonObject, Action<string>, CancellationToken, Task>? InvokeTool { get; init; }
    private readonly CancellationTokenSource toolLife = new();
    private readonly HashSet<string> seen = new(), awaitingAck = new(), cancelledCalls = new();
    private readonly Dictionary<string, CancellationTokenSource> executing = new();
    private readonly Channel<(string Call, string Output, bool Hangup)> results =
        Channel.CreateUnbounded<(string, string, bool)>();
    private bool toolsReady;

    private async Task ConfigureTools(CancellationToken token)
    {
        if (Catalog == null || Catalog.Names.Count == 0 || InvokeTool == null) return;
        await Control(Update(Catalog), token);
        // Keep optional tools separate from instructions: a rejected update is atomic.
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(2500);
        while (true)
        {
            JsonObject msg;
            try { msg = (await Next(budget.Token)).Message ?? throw new Fault("protocol_error"); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                updatesBlocked = true;
                return;
            }
            switch (msg.Str("action"))
            {
                case "error": return;
                case "session.closed": Closed(msg); throw new Fault("network_error");
                case "session.closing": closing = true; throw new Fault("network_error");
                case "session.updated":
                    toolsReady = msg["data"] is JsonObject data && Confirmed(Catalog, data);
                    return;
            }
        }
    }

    private async Task<bool> ToolEvent(string action, JsonObject data)
    {
        if (updating is { } change && action is ("session.updated" or "error"))
        {
            updating = null;
            if (action == "session.updated" && Confirmed(change.Next, data) && !change.Request.Deadline.IsCancellationRequested)
            {
                Catalog = change.Next;
                toolsReady = true;
                change.Request.Reply(new() { ["revision"] = Catalog.Revision });
            }
            else
            {
                if (action == "error") updatesBlocked = true;
                if (data.Str("error") == "" || action == "error") toolsReady = false;
                change.Request.Reply(error: new Fault("unsupported_capability", "items"));
            }
            return true;
        }
        if (!toolsReady) return false;
        switch (action)
        {
            case "response.function_call_arguments.done":
                QueueTool(data);
                return true;
            case "response.done":
                if (data["response"] is JsonObject response && response.Str("status") == "completed" && response["output"] is JsonArray output)
                    foreach (var node in output)
                        if (node is JsonObject call && call.Str("type") == "function_call" && call.Str("status") == "completed") QueueTool(call);
                return true;
            case "response.function_call.cancel_requested":
                if (data.Str("call_id") is { Length: > 0 } cancelId)
                {
                    cancelledCalls.Add(cancelId);
                    awaitingAck.Remove(cancelId);
                    if (executing.Remove(cancelId, out var cts)) cts.Cancel();
                }
                return true;
            case "conversation.item.created":
                if (data["item"] is JsonObject item && item.Str("type") == "function_call_output" &&
                    item.Str("call_id") is string callId && awaitingAck.Remove(callId))
                    await Control(new()
                    {
                        ["action"] = "response.create",
                        ["response"] = new JsonObject { ["call_ids"] = new JsonArray(JsonValue.Create(callId)) }
                    }, stop.Token);
                return true;
            default: return false;
        }
    }

    private void QueueTool(JsonObject call)
    {
        if (call.Str("call_id") is not { Length: > 0 } id || cancelledCalls.Contains(id) || seen.Count >= 4096 || !seen.Add(id)) return;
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
                if (call.Str("execution_mode") is not (null or "sync")) throw new Fault("unsupported_capability");
                var args = Parse(Encoding.UTF8.GetBytes(call.Need("arguments")));
                var request = new JsonObject { ["callId"] = id, ["name"] = name, ["arguments"] = args };
                await InvokeTool!(Id, request, value => results.Writer.TryWrite((id, value, name == "host.hangup")), cancel.Token);
            }
            catch (OperationCanceledException) { }
            catch { results.Writer.TryWrite((id, "invalid_argument", false)); }
        });
    }

    // Only the session pump writes the socket. Pipe callbacks just enqueue data.
    private async Task FlushTools(CancellationToken token, bool finishing)
    {
        while (results.Reader.TryRead(out var result))
        {
            if (executing.Remove(result.Call, out var cts)) cts.Dispose();
            if (cancelledCalls.Contains(result.Call) || (finishing && !result.Hangup)) continue;
            bool accepted = result.Hangup && result.Output == "{\"accepted\":true}";
            await Control(new()
            {
                ["action"] = "conversation.item.create",
                ["item"] = new JsonObject
                {
                    ["type"] = "function_call_output", ["call_id"] = result.Call, ["output"] = result.Output
                }
            }, accepted ? CancellationToken.None : token);
            if (!accepted && !finishing) awaitingAck.Add(result.Call);
            if (!finishing) return;
        }
    }
}
