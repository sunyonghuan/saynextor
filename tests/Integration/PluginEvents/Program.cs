using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Netor.EventHub;
using Netor.EventHub.Interfaces;
using Netor.Saynextor.Core;
using Netor.Saynextor.PluginRuntime;
using static PluginEventBridgeTests;

internal static partial class Program
{
    // End-to-end: real VoiceSession + ToolRegistry + real mcp plugin + real aliyun provider against a
    // mock upstream. Proves how many tools the Host actually delivered in session.update.
    private static async Task ToolsEndToEnd(string hostDir, string upstreamLog)
    {
        var services = new ServiceCollection();
        services.AddLogging(); services.AddEventHub();
        await using var container = services.BuildServiceProvider();
        var notes = new List<string>();
        var voice = new VoiceSession(container.GetRequiredService<IPublisher>()) {
            Registry = new ToolRegistry(m => { lock (notes) notes.Add(m); Console.WriteLine("  note: " + m); }) };
        string plugins = Path.Combine(hostDir, "plugins");
        var mcp = new PluginCatalog(plugins).For("tools").Single(p => p.Id == "mcp");
        var aliyun = new PluginCatalog(plugins).For("provider").Single(p => p.Id == "aliyun");
        Console.WriteLine($"mcp entry: {mcp.EntryPath}");
        voice.Registry.Start(mcp);
        int waited = 0;
        while (waited < 10000 && !voice.Registry.IsReady("mcp")) { await Task.Delay(200); waited += 200; }
        Console.WriteLine($"registry ready={voice.Registry.IsReady("mcp")} mcp tools={voice.Registry.Count("mcp")} (waited {waited}ms)");
        var settings = JsonNode.Parse(File.ReadAllText(Path.Combine(hostDir, "settings", "settings.json")))!["voice"]!["aliyun"]!.AsObject();
        var fields = settings["fields"]?.AsObject() ?? new JsonObject();
        var config = new JsonObject { ["apiKey"] = settings["apiKey"]!.DeepClone(), ["voiceId"] = settings["voiceId"]!.DeepClone(),
            ["model"] = settings["model"]!.DeepClone(), ["workspaceId"] = fields["workspaceId"]?.DeepClone() ?? "",
            ["region"] = fields["region"]?.DeepClone() ?? "cn-beijing", ["welcomeText"] = "", ["instructions"] = "" };
        var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        try { await voice.StartAsync(aliyun, config, [mcp]).WaitAsync(deadline.Token); }
        catch (Exception ex) { Console.WriteLine("StartAsync: " + ex.Message); }
        Console.WriteLine($"voice state={voice.Current.State} conn={voice.Current.Connection} tools={voice.Current.ToolCalls} note=[{voice.Current.Note}]");
        await Task.Delay(1500);
        await voice.StopAsync();
        voice.Registry.Dispose();
        var log = File.Exists(upstreamLog) ? await File.ReadAllTextAsync(upstreamLog) : "";
        foreach (var line in log.Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(l => l.Contains("tools")))
            Console.WriteLine("UPSTREAM " + line);
        var m = System.Text.RegularExpressions.Regex.Match(log, @"session.update tools count=(\d+)");
        bool ok = m.Success && int.Parse(m.Groups[1].Value) >= 12;
        Console.WriteLine(ok ? $"E2E PASS: upstream received {m.Groups[1].Value} tools" : "E2E FAIL: upstream did not receive the full tool list");
        Environment.ExitCode = ok ? 0 : 1;
    }

    private const string Mode = "SAYNEXTOR_TEST_EVENT_ROLE";
    private static readonly string App = Environment.ProcessPath!;
    private static Plugin Fixture(string role) => new(role, role, "1", App);

    public static async Task Main(string[] args)
    {
        if (args is ["--tools-e2e", var hostDir, var upstreamLog]) { await ToolsEndToEnd(hostDir, upstreamLog); return; }
        if (Environment.GetEnvironmentVariable(Mode) is string role) { Child(role); return; }
        Check(Path.GetFileNameWithoutExtension(App) == "PluginEventTests");
        Run();
        AtomStateTests.Run();
        AnimationRestartBudgetTests.Run();
        TrayFramesTests.Run();
        UsageRecorderTests.Run();
        PluginCatalogTests.Run();
        BalanceContractTests.Run();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddEventHub();
        await using var container = services.BuildServiceProvider();
        var voice = new VoiceSession(container.GetRequiredService<IPublisher>());
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;
        try
        {
            Environment.SetEnvironmentVariable(Mode, "animation");
            await using var animation = await PluginPeer.OpenAsync(Fixture("animation"), subscriptions: voice.Events);
            await WaitFor(animation, "ready", ct);
            Environment.SetEnvironmentVariable(Mode, "provider");
            await voice.StartAsync(Fixture("provider"), new()).WaitAsync(ct);
            Check(voice.Current.State == "listening");
            Environment.SetEnvironmentVariable(Mode, "tools");
            voice.EnableTool(Fixture("tools"), true);
            await WaitFor(animation, "catalog", ct);
            // Reattach a fresh subscriber during an active session. No audio device or cloud service.
            Environment.SetEnvironmentVariable(Mode, "resume");
            await using (var first = await PluginPeer.OpenAsync(Fixture("animation"), subscriptions: voice.Events))
                await WaitFor(first, "ready", ct);
            await using var resumed = await PluginPeer.OpenAsync(Fixture("animation"), subscriptions: voice.Events);
            await resumed.FirstSnapshotWritten.WaitAsync(ct);
            Check(animation.InstanceId != resumed.InstanceId);
            await WaitFor(resumed, "ready", ct);
            Environment.SetEnvironmentVariable(Mode, "slow");
            await using (var slow = await PluginPeer.OpenAsync(Fixture("animation"), subscriptions: voice.Events))
            {
                await WaitFor(slow, "ready", ct);
                // Send directly to this peer only: test the writer under a blocked pipe.
                var text = new string('x', 128 * 1024);
                for (int i = 0; i < 10; i++)
                    slow.PostEvent("caption.changed", "fixture", 1000 + i,
                        new() { ["segmentId"] = i.ToString(), ["text"] = text, ["final"] = true });
                await WaitFor(animation, "catalog", ct);
                Check(await slow.Exited.WaitAsync(TimeSpan.FromSeconds(10), ct));
                Check(voice.Current.State == "listening");
            }
            await voice.StopAsync().WaitAsync(ct);
            await WaitFor(resumed, "complete", ct);
            await WaitFor(animation, "complete", ct);
            await WaitFor(animation, "unsubscribed", ct);
            await AnswerRecovery(voice);
        }
        finally
        {
            Environment.SetEnvironmentVariable(Mode, null);
            await voice.StopAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    private static async Task WaitFor(PluginPeer peer, string key, CancellationToken ct)
    {
        while ((await peer.CallAsync("test.status", new(), token: ct))[key]?.GetValue<bool>() != true)
            await Task.Delay(20, ct);
    }

    private static void Child(string role)
    {
        string? probe = role.StartsWith("probe-", StringComparison.Ordinal) ? role : null;
        if (probe != null) role = "animation";
        bool answer = role.StartsWith("answer-", StringComparison.Ordinal);
        if (answer) role = role[7..];
        bool resuming = role is "resume" or "slow";
        bool stall = role == "slow";
        if (resuming) role = "animation";
        Console.InputEncoding = Console.OutputEncoding = new UTF8Encoding(false);
        int serial = 0;
        void Send(string kind, string name, JsonObject body, string? sid = null, string? reply = null, int seq = 1)
        {
            var frame = new JsonObject { ["kind"] = kind, ["id"] = $"p:{++serial}", ["name"] = name, ["payload"] = body };
            if (kind == "command") frame["timeoutMs"] = 5000;
            if (kind == "event") frame["seq"] = seq;
            if (reply != null) frame["replyTo"] = reply;
            if (sid != null) frame["sessionId"] = sid;
            Console.Write(frame.ToJsonString() + "\n");
            Console.Out.Flush();
        }
        int minor = answer || probe != null && probe != "probe-input" ? 1 : 0;
        var caps = probe == "probe-silent" ? new JsonArray("events.initialSnapshot") : new JsonArray();
        Send("command", "plugin.hello", new() { ["role"] = role, ["id"] = probe ?? role, ["version"] = "1",
            ["protocolMajor"] = 1, ["protocolMinor"] = minor, ["capabilities"] = caps });
        var hello = JsonNode.Parse(Console.ReadLine()!)!.AsObject();
        Check((string?)hello["kind"] == "result" && (string?)hello["name"] == "plugin.hello" &&
            (string?)hello["replyTo"] == "p:1" && (int)hello["payload"]!["protocolMinor"]! == minor &&
            JsonNode.DeepEquals(hello["payload"]!["capabilities"], caps));
        if (probe != null)
        {
            ProbeChild(probe, Send, () => serial);
            return;
        }
        if (answer)
        {
            AnswerChild(role, Send);
            return;
        }
        if (role != "provider")
        {
            var topics = role == "tools" ? new JsonArray("session.state") :
                new JsonArray("session.state", "caption.changed", "audio.level", "tools.count", "provider.connection");
            Send("command", "events.subscribe", new() { ["topics"] = topics });
            Send("command", "events.subscribe", new() { ["topics"] = new JsonArray("session.state", "session.ended") });
        }
        bool unsubscribed = false;
        long floor = -1;
        bool ready = false, catalog = false, caption = false, connected = false, level = false, complete = false;
        Dictionary<string, long> sequence = new();
        while (Console.ReadLine() is string line)
        {
            var f = JsonNode.Parse(line)!.AsObject();
            string name = f["name"]!.GetValue<string>();
            string? sid = f["sessionId"]?.GetValue<string>();
            var body = f["payload"]!.AsObject();
            switch (f["kind"]!.GetValue<string>())
            {
                case "result":
                    if (name != "events.subscribe") continue;
                    floor = body["revision"]!.GetValue<long>();
                    if (complete)
                    {
                        Check(body["snapshot"]!.AsObject().Count == 0 && body["sessionId"] == null);
                        unsubscribed = true;
                        continue;
                    }
                    if (resuming)
                    {
                        var snapshot = body["snapshot"]!.AsObject();
                        Check(body["sessionId"] != null && snapshot["tools.count"]!["count"]!.GetValue<int>() == 2);
                        Check(snapshot["caption.changed"]!["text"]!.GetValue<string>() == "全文");
                        Check(snapshot["caption.changed"]!["final"]!.GetValue<bool>());
                        Check(snapshot["provider.connection"]!["state"]!.GetValue<string>() == "connected");
                        Check(snapshot["audio.level"]!["level"]!.GetValue<double>() == 0.5);
                        caption = level = connected = catalog = true;
                    }
                    Check(body["snapshot"]!["session.state"]!["state"]!.GetValue<string>() ==
                        (resuming || role == "tools" ? "listening" : "idle"));
                    continue;
                case "error":
                    Check(name == "events.subscribe" && floor >= 0 && body["code"]!.GetValue<string>() == "invalid_argument");
                    ready = true;
                    if (role == "tools") Send("command", "tools.catalog", JsonNode.Parse("""
                        {"revision":1,"items":[{"name":"echo","description":"fixture","inputSchema":{"type":"object","properties":{},"additionalProperties":false}}]}
                        """)!.AsObject());
                    continue;
                case "event":
                    Check(ready && f["revision"]!.GetValue<long>() > floor);
                    Check(f["seq"]!.GetValue<long>() == (sequence[name] = sequence.GetValueOrDefault(name) + 1));
                    Check(role == "animation" || name == "session.state");
                    if (name == "tools.count" && body["count"]!.GetValue<int>() == 2) catalog = true;
                    if (name == "provider.connection" && sid == null && body["state"]!.GetValue<string>() == "connected") connected = true;
                    if (name == "caption.changed")
                    {
                        Check(body.Count == 3 && body["text"]!.GetValue<string>() == "全文" && sid != null);
                        caption = body["final"]!.GetValue<bool>();
                    }
                    if (name == "audio.level") level = body["level"]!.GetValue<double>() == 0.5;
                    if (name == "session.state" && sid == null && body["state"]!.GetValue<string>() == "idle")
                    {
                        complete = caption && level && connected && catalog;
                        if (complete) Send("command", "events.subscribe", new() { ["topics"] = new JsonArray() });
                    }
                    continue;
            }
            var result = new JsonObject();
            switch (name)
            {
                case "test.status":
                    result = new() { ["ready"] = ready, ["catalog"] = catalog, ["complete"] = complete, ["unsubscribed"] = unsubscribed };
                    break;
                case "provider.configure": result["valid"] = true; break;
                case "session.tools": result["revision"] = body["revision"]!.DeepClone(); break;
                case "session.start":
                    Send("event", "provider.connection", new() { ["state"] = "connected" });
                    Send("event", "audio.level", new() { ["level"] = 0.5 }, sid);
                    Send("event", "caption.changed", new() { ["segmentId"] = "a", ["text"] = "全文", ["final"] = true, ["extra"] = 1 }, sid);
                    Send("event", "caption.changed", new() { ["segmentId"] = "a", ["text"] = "旧", ["final"] = false }, sid, seq: 2);
                    result["state"] = "listening";
                    break;
                case "session.stop": result["released"] = true; break;
            }
            Send("result", name, result, sid, f["id"]!.GetValue<string>());
            if (stall && ready && name == "test.status") Thread.Sleep(TimeSpan.FromSeconds(15));
            if (name == "plugin.shutdown") return;
        }
    }
}
