namespace Netor.Saynextor.Providers.Local.Runtime;

// A voice session owns this history. Commit only whole turns; no retry after tool side effects.
internal sealed class Conversation(WorkerClient worker, Settings settings, HostTools tools)
{
    private const int MaxTurns = 16, MaxHistoryBytes = 65536, MaxToolCalls = 32;
    private readonly Queue<(JsonArray Messages, int Bytes)> history = new();
    private int historyBytes;

    private static JsonObject Text(string value) => new() { ["type"] = "text", ["text"] = value };
    private static JsonObject Message(string role, params JsonNode[] content) =>
        new() { ["role"] = role, ["content"] = new JsonArray(content) };

    public async Task ReplyAsync(string input, Action<string> append, CancellationToken token)
    {
        var turn = new JsonArray(Message("user", Text(input)));
        var callIds = new HashSet<string>(StringComparer.Ordinal);
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var messages = new JsonArray(Message("system", Text(settings.Instructions)));
            foreach (var previous in history)
                foreach (var message in previous.Messages) messages.Add(message!.DeepClone());
            int historyCount = messages.Count - 1;
            foreach (var message in turn) messages.Add(message!.DeepClone());
            var catalog = tools.Snapshot;
            var request = new JsonObject
            {
                ["invocationId"] = Guid.NewGuid().ToString("N"), ["agentId"] = "local-voice",
                ["providerId"] = "local-llm", ["modelId"] = settings.Model, ["messages"] = messages,
                ["tools"] = catalog?.Functions.DeepClone() ?? new JsonArray(),
                ["isIdempotent"] = false, ["hasIrreversibleToolSideEffects"] = callIds.Count > 0
            };
            var text = new StringBuilder();
            var reasoning = new StringBuilder();
            var calls = new List<JsonObject>();
            await worker.InvokeAsync(settings, request, historyCount, e =>
            {
                switch (e.Str("type"))
                {
                    case "text_delta" when e.Str("delta") is { Length: > 0 } delta:
                        text.Append(delta);
                        append(delta);
                        break;
                    case "reasoning_delta":
                        // DeepSeek requires this on same-turn tool continuation. Never speak or persist it.
                        reasoning.Append(e.Str("delta"));
                        break;
                    case "tool_call_complete":
                        string callId = e.Need("callId");
                        if (!callIds.Add(callId) || callIds.Count > MaxToolCalls) throw new Fault("protocol_error");
                        JsonObject args;
                        try { args = Parse(Encoding.UTF8.GetBytes(e.Need("argumentsJson"))); }
                        catch (Exception) { throw new Fault("protocol_error"); }
                        calls.Add(new JsonObject
                        {
                            ["type"] = "tool_call", ["callId"] = callId, ["toolId"] = e.Need("toolId"),
                            ["name"] = e.Need("name"), ["arguments"] = args
                        });
                        break;
                }
                if (text.Length + reasoning.Length > 262144) throw new Fault("frame_too_large");
            }, token);
            token.ThrowIfCancellationRequested();
            var assistant = Message("assistant");
            var blocks = assistant["content"]!.AsArray();
            if (calls.Count > 0 && reasoning.Length > 0)
                blocks.Add((JsonNode)new JsonObject { ["type"] = "reasoning", ["content"] = reasoning.ToString() });
            if (text.Length > 0) blocks.Add((JsonNode)Text(text.ToString()));
            foreach (var call in calls) blocks.Add((JsonNode)call);
            if (blocks.Count == 0) throw new Fault("network_error");
            turn.Add((JsonNode)assistant);
            if (calls.Count == 0) break;
            foreach (var call in calls)
            {
                var result = await tools.InvokeAsync(catalog, call, token);
                turn.Add((JsonNode)Message("tool", result));
            }
        }
        // Strip model-internal blocks before retaining completed turns in memory.
        foreach (var message in turn)
        {
            var blocks = message!["content"]!.AsArray();
            if (blocks[0]?["type"]?.GetValue<string>() == "reasoning") blocks.RemoveAt(0);
        }
        int bytes = Encoding.UTF8.GetByteCount(turn.ToJsonString());
        while (history.Count > 0 && (history.Count >= MaxTurns || historyBytes + bytes > MaxHistoryBytes))
            historyBytes -= history.Dequeue().Bytes;
        if (bytes <= MaxHistoryBytes)
        {
            history.Enqueue((turn, bytes));
            historyBytes += bytes;
        }
    }
}
