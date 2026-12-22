using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Linq;

using Netor.Saynextor.Tools.Mcp;

if (args.Length == 0)
    return await RunWorkerAsync();

// CLI 模式下 stdout/stderr 固定用 UTF-8：宿主没有控制台时，子进程默认按系统 ANSI 代码页输出，
// 中文会变成乱码。这里直接换掉标准输出/错误的写入器，不改控制台代码页。
var cliUtf8 = new UTF8Encoding(false);
Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), cliUtf8) { AutoFlush = true });
Console.SetError(new StreamWriter(Console.OpenStandardError(), cliUtf8) { AutoFlush = true });

if (args.Length == 1 && args[0] is "help" or "--help" or "-h")
{
    Console.Write(McpHelp.Text);
    return 0;
}

var dataRoot = McpPaths.ResolveDataRoot();
McpConfigStore.MigrateLegacy(Path.Combine(AppContext.BaseDirectory, "data", "mcp"), dataRoot);
var store = new McpConfigStore(dataRoot);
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
        case "show" when args.Length == 2:
        {
            var config = store.LoadAll().FirstOrDefault(c => string.Equals(c.Id, args[1], StringComparison.Ordinal));
            if (config is null) { Console.Error.WriteLine("not_found"); return 1; }
            Console.WriteLine(JsonSerializer.Serialize(config, McpConfigJson.Default.McpConfig));
            return 0;
        }
        case "add" when args.Length == 2:
        {
            var config = JsonSerializer.Deserialize(ReadJsonArgument(args[1]), McpConfigJson.Default.McpConfig)?.Normalize();
            if (config is null || McpConfigValidator.Validate(config).Count != 0)
            { Console.Error.WriteLine("invalid_config"); return 2; }
            store.Write(config);
            // Refresh the startup cache for this server now; failure here does not fail the add.
            if (config.Enabled) await RefreshCacheAsync(config, dataRoot);
            Console.WriteLine("added"); return 0;
        }
        case "remove" when args.Length >= 2:
        {
            bool missing = false;
            foreach (var id in args.Skip(1))
            {
                McpCatalogCache.Remove(dataRoot, id);
                if (!store.Delete(id)) missing = true;
            }
            if (missing) { Console.Error.WriteLine("not_found"); return 1; }
            Console.WriteLine("removed"); return 0;
        }
        case "test" when args.Length == 2 || (args.Length == 4 && args[2] == "--timeout"):
        {
            int seconds = 20;
            if (args.Length == 4 && (!int.TryParse(args[3], out seconds) || seconds is < 1 or > 120))
            { Console.Error.WriteLine("invalid_timeout"); return 2; }
            McpConfig? input;
            try { input = JsonSerializer.Deserialize(ReadJsonArgument(args[1]), McpConfigJson.Default.McpConfig)?.Normalize(); }
            catch (JsonException) { Console.Error.WriteLine("invalid_json"); return 2; }
            if (input is null || McpConfigValidator.Validate(input).Count != 0)
            { Console.Error.WriteLine("invalid_config"); return 2; }
            // Test never depends on the Enabled flag and never touches the stored configuration.
            var candidate = new McpConfig
            {
                Version = input.Version, Id = input.Id, DisplayName = input.DisplayName, Enabled = true,
                Transport = input.Transport, Command = input.Command, Url = input.Url,
                Authorization = input.Authorization, Arguments = input.Arguments,
                WorkingDirectory = input.WorkingDirectory, Environment = input.Environment
            };
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
            try
            {
                var handle = await McpServerManager.PrepareServerAsync(candidate, deadline.Token);
                int tools = handle.Catalog.Items.Count;
                handle.Dispose();
                // Only a test of the exact stored config may refresh the cache (an unsaved edit must not).
                if (store.LoadAll().FirstOrDefault(c => c.Id == candidate.Id) is { } stored && SameMcpConfig(stored, input))
                    McpCatalogCache.Save(dataRoot, candidate.Id, 1, handle.Catalog.Items);
                Console.WriteLine($"{{\"ok\":true,\"tools\":{tools}}}");
                return 0;
            }
            catch (OperationCanceledException)
            {
                Console.WriteLine("{\"ok\":false,\"code\":\"timeout\"}");
                return 1;
            }
            catch (InvalidDataException ex) when (ex.Message == "duplicate_tool_name")
            {
                Console.WriteLine("{\"ok\":false,\"code\":\"duplicate_tool_name\"}");
                return 1;
            }
            catch (Exception)
            {
                Console.WriteLine("{\"ok\":false,\"code\":\"start_failed\"}");
                return 1;
            }
        }
        case "reload" when args.Length == 1:
        {
            // The pipe name is derived from the provider data root, so the running
            // worker and this CLI must agree on the same directory.
            var response = await McpReloadPipeClient.ReloadAsync(dataRoot);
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
            Console.Error.WriteLine("usage: mcp list | mcp show <id> | mcp add <jsonFile|-> | mcp remove <id>... | mcp test <jsonFile|-> [--timeout <seconds>] | mcp reload | mcp help");
            return 2;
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

// Connects one server and stores its catalog under revision 1; the worker assigns real revisions.
async Task RefreshCacheAsync(McpConfig config, string dataRoot)
{
    try
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var handle = await McpServerManager.PrepareServerAsync(config, deadline.Token);
        McpCatalogCache.Save(dataRoot, config.Id, 1, handle.Catalog.Items);
        handle.Dispose();
    }
    catch (Exception) { /* The worker refreshes the cache on its next start; adding must still succeed. */ }
}

static bool SameMcpConfig(McpConfig left, McpConfig right) =>
    left.Version == right.Version && left.Id == right.Id && left.Enabled == right.Enabled &&
    left.DisplayName == right.DisplayName && left.Transport == right.Transport &&
    left.Command == right.Command && left.WorkingDirectory == right.WorkingDirectory &&
    left.Url == right.Url && left.Authorization == right.Authorization &&
    left.Arguments.SequenceEqual(right.Arguments, StringComparer.Ordinal) &&
    left.Environment.Count == right.Environment.Count &&
    left.Environment.All(pair => right.Environment.TryGetValue(pair.Key, out var value) && value == pair.Value);

static string ReadJsonArgument(string argument)
{
    if (argument != "-") return File.ReadAllText(argument);
    using var reader = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false), detectEncodingFromByteOrderMarks: false);
    return reader.ReadToEnd();
}

static async Task<int> RunWorkerAsync()
{
    var root = McpPaths.ResolveDataRoot();
    McpConfigStore.MigrateLegacy(Path.Combine(AppContext.BaseDirectory, "data", "mcp"), root);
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
        // 版本必须与清单一致：宿主用 plugin.json 的 version 校验 hello，写死会在发布后握手失败。
        await Send(new JsonObject { ["kind"] = "command", ["name"] = "plugin.hello", ["timeoutMs"] = 5000,
            ["payload"] = new JsonObject { ["id"] = "mcp", ["version"] = typeof(McpConfig).Assembly.GetName().Version!.ToString(3), ["role"] = "tools", ["protocolMajor"] = 1, ["protocolMinor"] = 1, ["capabilities"] = new JsonArray() } });
        using var reader = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false, true));
        string? line = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
        if (line is null) return 1;
        var (hello, helloKind, helloName) = ParseHostFrame(line);
        if (helloKind != "result" || helloName != "plugin.hello" ||
            hello["id"]!.GetValue<string>() != "h:1" || hello["replyTo"]!.GetValue<string>() != "p:1" ||
            hello.ContainsKey("sessionId") || hello["payload"] is not JsonObject payload ||
            !payload.ContainsKey("instanceId") || !payload.ContainsKey("protocolMajor") ||
            !payload.ContainsKey("protocolMinor") || !payload.ContainsKey("capabilities")) return 1;

        coordinator = new McpReloadCoordinator(new McpConfigStore(root),
            (c, t) => McpServerManager.PrepareServerAsync(c, t), PublishCatalog, ReportDiagnostic, cacheRoot: root);
        watcher = McpConfigWatcher.Start(Path.Combine(root, "data", "mcp"), async (_, token) =>
        {
            await coordinator.ReloadConfigAsync(token);
            await coordinator.ApplyAsync(token);
        }, lifetime.Token);
        if (OperatingSystem.IsWindows())
            pipe = await McpReloadPipeServer.StartAsync(root, async token =>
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
                if (handle is { FromCache: true })
                {
                    // Never dispatch to a sessionless startup cache. Resolve again after the live swap.
                    await active.ApplyAsync(cts.Token);
                    handle = active.ActiveServers.Values.FirstOrDefault(h => h.Catalog.Mappings.ContainsKey(tool));
                    if (handle is { FromCache: true }) { await Reply(frame, error: "busy"); return; }
                }
                if (handle is null) { await Reply(frame, error: "tool_not_found"); return; }
                using var result = await handle.Router.InvokeAsync(tool, argsNode, cts.Token);
                if (!result.RootElement.TryGetProperty("result", out var toolResult)) throw new InvalidDataException();
                await Reply(frame, new JsonObject { ["callId"] = callId, ["value"] = JsonNode.Parse(toolResult.GetRawText()) });
            }
            catch (OperationCanceledException) { await Reply(frame, error: "cancelled"); }
            catch (KeyNotFoundException) { await Reply(frame, error: "tool_not_found"); }
            catch (InvalidOperationException) { await Reply(frame, error: "busy"); }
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
