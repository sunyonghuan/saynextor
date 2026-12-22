// Drives the real notes.tools.exe through the host's own PluginPeer/Rpc stack.
// No network, no audio, no billing. Verifies handshake, plugin-initiated
// tools.catalog, tool.invoke round trips, host-side ToolSchema acceptance and
// shutdown. Mirrors what ToolScope does, without opening a voice session.
using System.Text.Json.Nodes;
using Netor.Saynextor.Core;
using Netor.Saynextor.PluginRuntime;

if (args is ["--mcp-unit"])
{
    var mcpSw = System.Diagnostics.Stopwatch.StartNew();
    McpConfigStoreTests.Run();
    McpToolCatalogTests.Run();
    await McpReloadCoordinatorTests.Run();
    Console.WriteLine($"mcp-unit PASS in {mcpSw.ElapsedMilliseconds}ms");
    return 0;
}
// --mcp-cache <dataRoot> <mcp.tools.exe>: opens the real mcp worker via the host PluginPeer stack and
// measures handshake -> first tools.catalog, then waits for a possible background refresh publication.
if (args is ["--mcp-cache", var root, var mcpExe])
{
    var cacheSw = System.Diagnostics.Stopwatch.StartNew();
    var catalogs = new System.Collections.Concurrent.ConcurrentQueue<(long At, long Rev, int Count)>();
    await using var cachePeer = await PluginPeer.OpenAsync(new Plugin("tools", "mcp", "0.0.1", Path.GetFullPath(mcpExe)), handler: (f, ct) =>
    {
        if (f["name"]!.GetValue<string>() != "tools.catalog") return Task.FromResult(new JsonObject());
        var p = f["payload"]!.AsObject();
        catalogs.Enqueue((cacheSw.ElapsedMilliseconds, p["revision"]!.GetValue<long>(), ((JsonArray)p["items"]!).Count));
        return Task.FromResult(new JsonObject { ["revision"] = p["revision"]!.GetValue<long>() });
    }, subscriptions: new NoSubscriptions(), enabled: CancellationToken.None);
    Console.WriteLine($"handshake {cacheSw.ElapsedMilliseconds}ms");
    await Task.Delay(4000);
    foreach (var c in catalogs) Console.WriteLine($"tools.catalog rev={c.Rev} items={c.Count} at {c.At}ms");
    return catalogs.IsEmpty ? 1 : 0;
}
// --provider-tools <provider.exe> <config.json> <tools.json>: drives a real provider with the host
// stack against a mock upstream and prints what session.update carried in "tools".
if (args is ["--provider-tools", var provExe, var cfgPath, var toolsPath])
{
    var config = JsonNode.Parse(File.ReadAllText(cfgPath))!.AsObject();
    var toolItems = (JsonArray)JsonNode.Parse(File.ReadAllText(toolsPath))!;
    var updates = new System.Collections.Concurrent.ConcurrentQueue<string>();
    await using var provPeer = await PluginPeer.OpenAsync(new Plugin("provider", "aliyun", "0.0.1", Path.GetFullPath(provExe)),
        subscriptions: new NoSubscriptions(),
        notification: (peer, frame) =>
        {
            if (frame["name"]!.GetValue<string>() is "provider.connection" or "provider.session.error")
                Console.WriteLine($"  event {frame["name"]} {frame["payload"]?.ToJsonString()}");
        });
    var cfgReply = await provPeer.CallAsync("provider.configure", new JsonObject { ["config"] = config }, timeout: 5000);
    Console.WriteLine($"provider.configure -> {cfgReply.ToJsonString()}");
    var start = provPeer.CallAsync("session.start", new JsonObject { ["mode"] = "voice", ["config"] = config.DeepClone(),
        ["inputDeviceId"] = "default", ["outputDeviceId"] = "default" }, "s-tools", 30000);
    await Task.Delay(150);
    // Exactly what ToolScope.Sync sends: host.hangup + every plugin item.
    var items = new JsonArray(toolItems.Select(n => n!.DeepClone()).ToArray());
    items.Insert(0, JsonNode.Parse("""{"name":"host.hangup","description":"hangup","inputSchema":{"type":"object","properties":{},"additionalProperties":false}}"""));
    var toolsSw = System.Diagnostics.Stopwatch.StartNew();
    try
    {
        var ack = await provPeer.CallAsync("session.tools", new JsonObject { ["revision"] = 1, ["items"] = items }, timeout: 30000);
        Console.WriteLine($"session.tools ACK {toolsSw.ElapsedMilliseconds}ms -> {ack.ToJsonString()}");
    }
    catch (RpcFault e) { Console.WriteLine($"session.tools FAULT {toolsSw.ElapsedMilliseconds}ms -> {e.Message}"); }
    try { var startResult = await start; Console.WriteLine($"session.start -> {startResult.ToJsonString()}"); }
    catch (RpcFault e) { Console.WriteLine($"session.start FAULT -> {e.Message}"); }
    try { await provPeer.CallAsync("plugin.shutdown", new JsonObject { ["reason"] = "done" }, timeout: 3000); } catch { }
    return 0;
}
var exe = args.Length == 1 ? Path.GetFullPath(args[0]) : throw new ArgumentException("pass notes.tools.exe");
var manifest = new Plugin("tools", "notes", "0.0.1", exe);
int passed = 0, failed = 0;
void Check(bool ok, string label, object? extra = null)
{
    Console.WriteLine((ok ? "PASS " : "FAIL ") + label + (extra is null ? "" : "  " + extra));
    if (ok) passed++; else failed++;
}

// The host only permits tools to subscribe when "enabled"; emulate that token.
using var enabled = new CancellationTokenSource();
var catalogTcs = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);

await using var peer = await PluginPeer.OpenAsync(manifest, handler: (f, ct) =>
{
    // Host side of tools.catalog: validate like ToolScope does, then ack.
    if (f["name"]!.GetValue<string>() != "tools.catalog") throw new RpcFault("unsupported_method");
    var p = f["payload"]!.AsObject();
    long rev = p["revision"]!.GetValue<long>();
    var items = (JsonArray)p["items"]!;
    int valid = 0;
    foreach (var node in items)
    {
        var item = (JsonObject)node!;
        var schema = (JsonObject)item["inputSchema"]!;
        if (!ToolSchema.Valid(schema)) throw new RpcFault("invalid_argument");
        string local = item["name"]!.GetValue<string>();
        if (!char.IsAsciiLetter(local[0]) || local.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_')) throw new RpcFault("invalid_argument");
        valid++;
    }
    catalogTcs.TrySetResult(p);
    return Task.FromResult(new JsonObject { ["revision"] = rev });
}, subscriptions: new NoSubscriptions(), enabled: enabled.Token);

Check(peer.ProtocolMinor == 1, "negotiated protocolMinor=1", peer.ProtocolMinor);
var catalog = await catalogTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
var names = ((JsonArray)catalog["items"]!).Select(i => i!["name"]!.GetValue<string>()).ToHashSet();
Check(names.SetEquals(["write", "append", "read", "delete", "list"]), "catalog has 5 tools", string.Join(",", names.Order()));
Check(catalog["revision"]!.GetValue<long>() == 1, "catalog revision=1");

// ping goes through the real Pulse path; call it explicitly to check the reply.
var pong = await peer.CallAsync("plugin.ping", new(), timeout: 3000);
Check(pong.Count == 0, "plugin.ping -> {}");

// tool.invoke with sessionId, exactly as ToolScope.Invoke does.
async Task<JsonObject> Invoke(string callId, string local, JsonObject args)
{
    var reply = await peer.CallAsync("tool.invoke",
        new() { ["name"] = local, ["callId"] = callId, ["arguments"] = args }, "s1", 10000);
    Check(reply["callId"]!.GetValue<string>() == callId, $"reply callId matches for {local}");
    return reply["value"]!.AsObject();
}

var dataDir = Path.Combine(Path.GetDirectoryName(exe)!, "data");
if (Directory.Exists(dataDir)) Directory.Delete(dataDir, true);

var w = await Invoke("c1", "write", new() { ["name"] = "diary/a.md", ["text"] = "第一行\n" });
Check(w["bytes"]!.GetValue<long>() > 0 && File.Exists(Path.Combine(dataDir, "diary", "a.md")), "write creates file", w["bytes"]);
var a = await Invoke("c2", "append", new() { ["name"] = "diary/a.md", ["text"] = "第二行" });
Check(a["appended"]!.GetValue<bool>(), "append reports appended=true");
var r = await Invoke("c3", "read", new() { ["name"] = "diary/a.md" });
Check(r["text"]!.GetValue<string>() == "第一行\n第二行" && !r["truncated"]!.GetValue<bool>(), "read returns full text");
var l = await Invoke("c4", "list", new());
Check(((JsonArray)l["files"]!).Count == 1, "list sees one file");
var d = await Invoke("c5", "delete", new() { ["name"] = "diary/a.md" });
Check(d["deleted"]!.GetValue<bool>() && !File.Exists(Path.Combine(dataDir, "diary", "a.md")), "delete removes file");

// Structured error surfaces as RpcFault(code) on the host side.
async Task ExpectFault(string callId, string local, JsonObject args, string code)
{
    try { await Invoke(callId, local, args); Check(false, $"{local} should fault with {code}"); }
    catch (RpcFault e) { Check(e.Message == code, $"{local} -> RpcFault({code})", e.Message); }
}
await ExpectFault("e1", "read", new() { ["name"] = "missing.txt" }, "tool_not_found");
await ExpectFault("e2", "write", new() { ["name"] = "../escape.txt", ["text"] = "x" }, "invalid_argument");
await ExpectFault("e3", "rm_rf", new(), "tool_not_found");
Check(!File.Exists(Path.Combine(Path.GetDirectoryName(exe)!, "escape.txt")), "no sandbox escape");

// Two concurrent invokes must both be answered and correctly paired.
var t1 = peer.CallAsync("tool.invoke", new() { ["name"] = "write", ["callId"] = "p1", ["arguments"] = new JsonObject { ["name"] = "x.txt", ["text"] = "X" } }, "s1", 10000);
var t2 = peer.CallAsync("tool.invoke", new() { ["name"] = "write", ["callId"] = "p2", ["arguments"] = new JsonObject { ["name"] = "y.txt", ["text"] = "Y" } }, "s1", 10000);
var both = await Task.WhenAll(t1, t2);
Check(both[0]["callId"]!.GetValue<string>() == "p1" && both[1]["callId"]!.GetValue<string>() == "p2", "concurrent invokes paired");

// DisposeAsync sends plugin.shutdown and waits for exit; must be clean and prompt.
var sw = System.Diagnostics.Stopwatch.StartNew();
await peer.DisposeAsync();
sw.Stop();
Check(await peer.Exited, "plugin confirmed exit");
Check(sw.ElapsedMilliseconds < 3000, "shutdown within 3s", $"{sw.ElapsedMilliseconds}ms");

Console.WriteLine($"\n{passed}/{passed + failed} passed");
return failed == 0 ? 0 : 1;

sealed class NoSubscriptions : IPluginSubscriptions
{
    public void Replace(PluginPeer peer, JsonObject command) => throw new RpcFault("unsupported_method");
    public void Remove(PluginPeer peer) { }
}
