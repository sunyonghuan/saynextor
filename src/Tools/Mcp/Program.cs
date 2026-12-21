using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Linq;

using Netor.Saynextor.Tools.Mcp;

if (args.Length == 0)
    return await RunWorkerAsync();

var store = new McpConfigStore(AppContext.BaseDirectory);
try
{
    switch (args[0])
    {
        case "list" when args.Length == 1:
        {
            var configs = store.LoadAll();
            foreach (var config in configs) Console.WriteLine($"{config.Id}\t{config.DisplayName}\t{config.Enabled}");
            foreach (var diagnostic in store.LastLoadDiagnostics) Console.WriteLine($"diagnostic\t{diagnostic.ErrorCode}");
            return 0;
        }
        case "add" when args.Length == 2:
        {
            var config = JsonSerializer.Deserialize<McpConfig>(File.ReadAllText(args[1]));
            if (config is null || McpConfigValidator.Validate(config).Count != 0)
            { Console.Error.WriteLine("invalid_config"); return 2; }
            store.Write(config); Console.WriteLine("added"); return 0;
        }
        case "remove" when args.Length == 2:
            if (store.Delete(args[1])) { Console.WriteLine("removed"); return 0; }
            Console.Error.WriteLine("not_found"); return 1;
        case "reload" when args.Length == 1:
            Console.Error.WriteLine("unsupported: provider_not_running"); return 3;
        default:
            Console.Error.WriteLine("usage: mcp list | mcp add <jsonFile> | mcp remove <id> | mcp reload"); return 2;
    }
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException)
{
    Console.Error.WriteLine(ex switch
    {
        JsonException => "invalid_json", UnauthorizedAccessException => "access_denied", ArgumentException => "invalid_config",
        NotSupportedException => "unsupported_format", _ => "io_error"
    });
    return 1;
}

static async Task<int> RunWorkerAsync()
{
    using var lifetime = new CancellationTokenSource();
    var calls = new Dictionary<string, CancellationTokenSource>(StringComparer.Ordinal);
    var callsGate = new object();
    var invokeTasks = new HashSet<Task>();
    var eventSequences = new Dictionary<string, long>(StringComparer.Ordinal);
    McpServerManager? manager = null;
    long outputId = 0, revision = 0;
    var outputGate = new SemaphoreSlim(1, 1);
    var stdout = Console.OpenStandardOutput();
    const long MaxFrameNumber = 9_007_199_254_740_991;
    static long FrameNumber(JsonNode? node, char prefix)
    {
        var id = node?.GetValue<string>();
        if (id is not { Length: >= 3 } || id[0] != prefix || id[1] != ':' ||
            !long.TryParse(id.AsSpan(2), out long number) || number is < 1 or > MaxFrameNumber ||
            id != $"{prefix}:{number}") throw new InvalidDataException();
        return number;
    }

    long lastHostId = 0;
    (JsonObject Frame, string Kind, string Name) ParseHostFrame(string line)
    {
        if (JsonNode.Parse(line) is not JsonObject frame || frame["payload"] is not JsonObject)
            throw new InvalidDataException();
        var kind = frame["kind"]?.GetValue<string>();
        var name = frame["name"]?.GetValue<string>();
        var id = FrameNumber(frame["id"], 'h');
        if (id <= lastHostId || string.IsNullOrWhiteSpace(kind) || string.IsNullOrWhiteSpace(name))
            throw new InvalidDataException();

        bool valid = kind switch
        {
            "command" => !frame.ContainsKey("seq") && !frame.ContainsKey("replyTo") &&
                frame["timeoutMs"]?.GetValue<int>() is >= 1 and <= 120000,
            "event" => !frame.ContainsKey("timeoutMs") && !frame.ContainsKey("replyTo") &&
                frame["seq"]?.GetValue<long>() is >= 1 and <= MaxFrameNumber,
            "result" or "error" => !frame.ContainsKey("timeoutMs") && !frame.ContainsKey("seq") &&
                FrameNumber(frame["replyTo"], 'p') > 0,
            _ => false
        };
        if (!valid) throw new InvalidDataException();
        lastHostId = id;
        return (frame, kind, name);
    }

    async Task Send(JsonObject frame)
    {
        await outputGate.WaitAsync();
        try
        {
            frame["id"] = $"p:{++outputId}";
            if (frame["kind"]?.GetValue<string>() == "event")
            {
                var eventName = frame["name"]!.GetValue<string>();
                eventSequences.TryGetValue(eventName, out var sequence);
                frame["seq"] = eventSequences[eventName] = checked(sequence + 1);
            }
            var bytes = Encoding.UTF8.GetBytes(frame.ToJsonString() + "\n");
            await stdout.WriteAsync(bytes); await stdout.FlushAsync();
        }
        finally { outputGate.Release(); }
    }
    async Task Reply(JsonObject frame, JsonObject? result = null, string? error = null)
    {
        var reply = new JsonObject { ["kind"] = error is null ? "result" : "error", ["name"] = frame["name"]!.GetValue<string>(),
            ["replyTo"] = frame["id"]!.GetValue<string>(), ["payload"] = result?.DeepClone() ?? new JsonObject { ["code"] = error, ["message"] = error, ["retryable"] = false, ["details"] = new JsonObject() } };
        if (frame["sessionId"] is JsonNode sid) reply["sessionId"] = sid.DeepClone();
        await Send(reply);
    }
    async Task PublishCatalog()
    {
        if (manager is null) return;
        var items = new JsonArray();
        foreach (var item in manager.Catalog.Items)
            items.Add(new JsonObject { ["name"] = item.Name, ["description"] = item.Description, ["inputSchema"] = item.InputSchema.DeepClone() });
        await Send(new JsonObject { ["kind"] = "event", ["name"] = "tools.catalog", ["payload"] = new JsonObject { ["revision"] = ++revision, ["items"] = items } });
    }
    try
    {
        await Send(new JsonObject { ["kind"] = "command", ["name"] = "plugin.hello", ["timeoutMs"] = 5000,
            ["payload"] = new JsonObject { ["id"] = "mcp", ["version"] = "0.0.1", ["role"] = "tools", ["protocolMajor"] = 1, ["protocolMinor"] = 1, ["capabilities"] = new JsonArray() } });
        var reader = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false, true));
        string? line = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
        if (line is null) return 1;
        var (hello, helloKind, helloName) = ParseHostFrame(line);
        if (helloKind != "result" || helloName != "plugin.hello" ||
            hello["id"]!.GetValue<string>() != "h:1" || hello["replyTo"]!.GetValue<string>() != "p:1" ||
            hello.ContainsKey("sessionId") || hello["payload"] is not JsonObject payload ||
            !payload.ContainsKey("instanceId") || !payload.ContainsKey("protocolMajor") ||
            !payload.ContainsKey("protocolMinor") || !payload.ContainsKey("capabilities")) return 1;
        manager = await McpServerManager.CreateAsync(new McpConfigStore(AppContext.BaseDirectory), lifetime.Token);
        await PublishCatalog();
        while (!lifetime.IsCancellationRequested && (line = await reader.ReadLineAsync()) is not null)
        {
            var (frame, kind, name) = ParseHostFrame(line);
            if (kind == "event" && name == "rpc.cancel")
            {
                var requestId = frame["payload"]?["requestId"]?.GetValue<string>();
                if (requestId is not null)
                {
                    lock (callsGate) if (calls.TryGetValue(requestId, out var token)) token.Cancel();
                }
                continue;
            }
            if (kind != "command") continue;
            if (name == "plugin.ping") { await Reply(frame, new JsonObject()); continue; }
            if (name == "plugin.shutdown")
            {
                lifetime.Cancel(); lock (callsGate) foreach (var token in calls.Values.Distinct()) token.Cancel();
                await Reply(frame, new JsonObject()); break;
            }
            if (name != "tool.invoke") { await Reply(frame, error: "unsupported_method"); continue; }
            var callId = frame["payload"]?["callId"]?.GetValue<string>() ?? frame["id"]!.GetValue<string>();
            var cts = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            var hostRequestId = frame["id"]!.GetValue<string>();
            lock (callsGate) calls[hostRequestId] = cts;
            var invokeCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var invokeTask = invokeCompletion.Task;
            lock (callsGate) invokeTasks.Add(invokeTask);
            _ = Task.Run(async () =>
            {
                try
                {
                    string tool = frame["payload"]!["name"]!.GetValue<string>();
                    var argsNode = frame["payload"]!["arguments"] as JsonObject ?? new JsonObject();
                    using var result = await manager!.Router.InvokeAsync(tool, argsNode, cts.Token);
                    if (!result.RootElement.TryGetProperty("result", out var toolResult)) throw new InvalidDataException("MCP JSON-RPC response has no result.");
                    await Reply(frame, new JsonObject { ["callId"] = callId, ["value"] = JsonNode.Parse(toolResult.GetRawText()) });
                }
                catch (OperationCanceledException) { await Reply(frame, error: "cancelled"); }
                catch (KeyNotFoundException) { await Reply(frame, error: "tool_not_found"); }
                catch { await Reply(frame, error: "internal_error"); }
                finally
                {
                    lock (callsGate) { if (calls.TryGetValue(hostRequestId, out var active) && ReferenceEquals(active, cts)) calls.Remove(hostRequestId); }
                    cts.Dispose();
                    invokeCompletion.TrySetResult();
                }
            });

            _ = invokeTask.ContinueWith(completed =>
            {
                lock (callsGate) invokeTasks.Remove(completed);
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
        return 0;
    }
    catch { return 1; }
    finally
    {
        lifetime.Cancel();
        lock (callsGate) foreach (var token in calls.Values.Distinct()) token.Cancel();
        Task[] pendingInvocations;
        lock (callsGate) pendingInvocations = invokeTasks.ToArray();
        try { await Task.WhenAll(pendingInvocations); }
        catch { }
        finally { manager?.Dispose(); }
    }
}
