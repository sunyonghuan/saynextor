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
            var config = JsonSerializer.Deserialize(File.ReadAllText(args[1]), McpConfigJson.Default.McpConfig)?.Normalize();
            if (config is null || McpConfigValidator.Validate(config).Count != 0)
            { Console.Error.WriteLine("invalid_config"); return 2; }
            store.Write(config); Console.WriteLine("added"); return 0;
        }
        case "remove" when args.Length == 2:
            if (store.Delete(args[1])) { Console.WriteLine("removed"); return 0; }
            Console.Error.WriteLine("not_found"); return 1;
        case "reload" when args.Length == 1:
        {
            // The pipe name is derived from the provider data root, so the running
            // worker and this CLI must agree on the same directory.
            var response = await McpReloadPipeClient.ReloadAsync(AppContext.BaseDirectory);
            if (response.Code == "provider_not_running")
            {
                Console.Error.WriteLine("provider_not_running"); return 3;
            }
            if (!response.Accepted)
            {
                Console.Error.WriteLine("reload_failed: " + response.Code); return 3;
            }
            Console.WriteLine("reload_accepted"); return 0;
        }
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
    McpReloadCoordinator? coordinator = null;
    McpReloadPipeServer? pipe = null;
    McpConfigWatcher? watcher = null;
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

    var callsGate = new object();
    var pendingGate = new object();
    var calls = new Dictionary<string, CancellationTokenSource>(StringComparer.Ordinal);
    var pending = new Dictionary<string, TaskCompletionSource<bool>>(StringComparer.Ordinal);
    var earlyReplies = new Dictionary<string, bool>(StringComparer.Ordinal);
    var invokeTasks = new HashSet<Task>();

    long outputId = 0;
    var eventSequences = new Dictionary<string, long>(StringComparer.Ordinal);
    var outputGate = new SemaphoreSlim(1, 1);
    var stdout = Console.OpenStandardOutput();
    async Task<string> Send(JsonObject frame)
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
        return (string)frame["id"]!;
    }
    async Task Reply(JsonObject frame, JsonObject? result = null, string? error = null)
    {
        var reply = new JsonObject { ["kind"] = error is null ? "result" : "error", ["name"] = frame["name"]!.GetValue<string>(),
            ["replyTo"] = frame["id"]!.GetValue<string>(), ["payload"] = result?.DeepClone() ?? new JsonObject { ["code"] = error, ["message"] = error, ["retryable"] = false, ["details"] = new JsonObject() } };
        if (frame["sessionId"] is JsonNode sid) reply["sessionId"] = sid.DeepClone();
        await Send(reply);
    }

    void CancelCall(string requestId)
    {
        lock (callsGate) if (calls.TryGetValue(requestId, out var cts)) cts.Cancel();
    }

    void CancelAll()
    {
        lock (callsGate) foreach (var cts in calls.Values.Distinct()) cts.Cancel();
    }

    try
    {
        await Send(new JsonObject { ["kind"] = "command", ["name"] = "plugin.hello", ["timeoutMs"] = 5000,
            ["payload"] = new JsonObject { ["id"] = "mcp", ["version"] = "0.0.1", ["role"] = "tools", ["protocolMajor"] = 1, ["protocolMinor"] = 1, ["capabilities"] = new JsonArray() } });
        using var reader = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false, true));
        string? line = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
        if (line is null) return 1;
        var (hello, helloKind, helloName) = ParseHostFrame(line);
        if (helloKind != "result" || helloName != "plugin.hello" ||
            hello["id"]!.GetValue<string>() != "h:1" || hello["replyTo"]!.GetValue<string>() != "p:1" ||
            hello.ContainsKey("sessionId") || hello["payload"] is not JsonObject payload ||
            !payload.ContainsKey("instanceId") || !payload.ContainsKey("protocolMajor") ||
            !payload.ContainsKey("protocolMinor") || !payload.ContainsKey("capabilities")) return 1;

        coordinator = new McpReloadCoordinator(new McpConfigStore(AppContext.BaseDirectory),
            McpServerManager.PrepareServerAsync, PublishCatalog, ReportDiagnostic);
        watcher = McpConfigWatcher.Start(Path.Combine(AppContext.BaseDirectory, "data", "mcp"), async (_, token) =>
        {
            await coordinator.ReloadConfigAsync(token);
            await coordinator.ApplyAsync(token);
        }, lifetime.Token);
        if (OperatingSystem.IsWindows())
            pipe = await McpReloadPipeServer.StartAsync(AppContext.BaseDirectory, async token =>
            {
                await coordinator.ReloadConfigAsync(token);
                return await coordinator.ApplyAsync(token);
            }, lifetime.Token);

        // The catalog ACK can only arrive on stdin, so the reader must run concurrently
        // with the first publication. Awaiting the apply here would deadlock.
        var initial = Task.Run(async () =>
        {
            try
            {
                await coordinator.ReloadConfigAsync(lifetime.Token);
                await coordinator.ApplyAsync(lifetime.Token);
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            catch { lifetime.Cancel(); }
        });

        var exit = await RunLoopAsync(reader);
        // The reader is gone, so no ACK can arrive any more; release the initial apply.
        lifetime.Cancel();
        try { await initial; } catch { }
        return exit;
    }
    catch { return 1; }
    finally
    {
        lifetime.Cancel();
        CancelAll();
        try { watcher?.Dispose(); } catch { }
        try { pipe?.Dispose(); } catch { }
        try { if (coordinator is not null) await coordinator.DisposeAsync(); } catch { }
    }

    async Task<bool> PublishCatalog(long rev, McpToolCatalogResult catalog, CancellationToken token)
    {
        var items = new JsonArray();
        foreach (var item in catalog.Items)
            items.Add((JsonNode)new JsonObject { ["name"] = item.Name, ["description"] = item.Description, ["inputSchema"] = item.InputSchema.DeepClone() });
        var request = new JsonObject { ["kind"] = "command", ["name"] = "tools.catalog", ["timeoutMs"] = 5000,
            ["payload"] = new JsonObject { ["revision"] = rev, ["items"] = items } };
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var requestId = await Send(request);
        // Register only after the id exists. A reply that outran the registration is
        // replayed from the park table instead of being dropped.
        lock (pendingGate)
        {
            if (earlyReplies.Remove(requestId, out bool early)) completion.TrySetResult(early);
            else pending[requestId] = completion;
        }
        return await completion.Task.WaitAsync(token);
    }

    async Task<int> RunLoopAsync(StreamReader reader)
    {
        while (!lifetime.IsCancellationRequested && await reader.ReadLineAsync() is { } line)
        {
            JsonObject frame; string kind; string name;
            try { (frame, kind, name) = ParseHostFrame(line); }
            catch (InvalidDataException) { return 1; }

            if (kind == "result" || kind == "error")
            {
                var replyTo = frame["replyTo"]!.GetValue<string>();
                TaskCompletionSource<bool>? waiting = null;
                lock (pendingGate)
                {
                    if (!pending.Remove(replyTo, out waiting)) earlyReplies[replyTo] = kind == "result";
                }
                waiting?.TrySetResult(kind == "result");
                continue;
            }
            if (kind == "event" && name == "rpc.cancel")
            {
                var requestId = frame["payload"]?["requestId"]?.GetValue<string>();
                if (requestId is not null) CancelCall(requestId);
                continue;
            }
            if (kind != "command") continue;
            if (name == "plugin.ping") { await Reply(frame, new JsonObject()); continue; }
            if (name == "plugin.shutdown")
            {
                lifetime.Cancel();
                CancelAll();
                await Reply(frame, new JsonObject());
                break;
            }
            if (name != "tool.invoke") { await Reply(frame, error: "unsupported_method"); continue; }
            ScheduleInvoke(frame, coordinator!);
        }
        return 0;
    }

    void ScheduleInvoke(JsonObject frame, McpReloadCoordinator active)
    {
        var callId = frame["payload"]?["callId"]?.GetValue<string>() ?? frame["id"]!.GetValue<string>();
        var hostRequestId = frame["id"]!.GetValue<string>();
        var tool = frame["payload"]?["name"]?.GetValue<string>();
        var argsNode = frame["payload"]?["arguments"] as JsonObject ?? new JsonObject();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        lock (callsGate) calls[hostRequestId] = cts;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (callsGate) invokeTasks.Add(completion.Task);
        _ = Task.Run(async () =>
        {
            try
            {
                if (string.IsNullOrEmpty(tool)) { await Reply(frame, error: "invalid_argument"); return; }
                var handle = active.ActiveServers.Values.FirstOrDefault(h => h.Catalog.Mappings.ContainsKey(tool));
                if (handle is null) { await Reply(frame, error: "tool_not_found"); return; }
                using var result = await handle.Router.InvokeAsync(tool, argsNode, cts.Token);
                if (!result.RootElement.TryGetProperty("result", out var toolResult)) throw new InvalidDataException();
                await Reply(frame, new JsonObject { ["callId"] = callId, ["value"] = JsonNode.Parse(toolResult.GetRawText()) });
            }
            catch (OperationCanceledException) { await Reply(frame, error: "cancelled"); }
            catch (KeyNotFoundException) { await Reply(frame, error: "tool_not_found"); }
            catch { await Reply(frame, error: "internal_error"); }
            finally
            {
                lock (callsGate) { if (calls.TryGetValue(hostRequestId, out var activeCts) && ReferenceEquals(activeCts, cts)) calls.Remove(hostRequestId); }
                cts.Dispose();
                completion.TrySetResult();
            }
        });
        _ = completion.Task.ContinueWith(done => { lock (callsGate) invokeTasks.Remove(done); },
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    void ReportDiagnostic(McpServerManagerDiagnostic diagnostic)
    {
        try
        {
            _ = Send(new JsonObject { ["kind"] = "event", ["name"] = "mcp.diagnostic",
                ["payload"] = new JsonObject { ["code"] = diagnostic.ErrorCode, ["serverId"] = diagnostic.ServerId } });
        }
        catch { }
    }
}
