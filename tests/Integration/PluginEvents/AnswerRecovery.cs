using System.IO.Pipes;
using System.Text.Json.Nodes;
using Netor.Seenextor.Animations.Atom;
using Netor.Seenextor.Core;
using Netor.Seenextor.PluginRuntime;
using static PluginEventBridgeTests;

internal static partial class Program
{
    private const string Steps = "SEENEXTOR_TEST_STEPS";
    private static async Task AnswerRecovery(VoiceSession voice)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var ct = deadline.Token;
        string pipe = Guid.NewGuid().ToString("N");
        using var steps = new NamedPipeServerStream(pipe, PipeDirection.Out, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        Environment.SetEnvironmentVariable(Steps, pipe);
        try
        {
            Task<JsonObject> Read(PluginPeer peer) => peer.CallAsync("test.status", new(), token: ct);
            async Task Next(PluginPeer peer)
            {
                await peer.CallAsync("test.next", new(), token: ct);
                await WaitFor(peer, "ready", ct);
            }
            await using var silent = await OpenProbe(voice, "probe-silent", ct);
            await using var input = await OpenProbe(voice, "probe-input", ct);
            await using var output = await OpenProbe(voice, "probe-output", ct);
            await using var change = await OpenProbe(voice, "probe-switch", ct);
            voice.Events.WakeDetected();
            var hit = await Read(change);
            Check((int)hit[Wake]! == 1);
            await using var late = await OpenProbe(voice, "probe-late", ct);
            var joined = await Read(late);
            Check(joined[Wake] == null && (long)joined["floor"]! == (long)hit["high"]!);
            Environment.SetEnvironmentVariable(Mode, "answer-provider");
            await voice.StartAsync(Fixture("provider"), new()).WaitAsync(ct);
            await steps.WaitForConnectionAsync(ct);
            Environment.SetEnvironmentVariable(Mode, "answer-animation");
            Task<PluginPeer> Subscribe() => PluginPeer.OpenAsync(Fixture("animation"), token: ct, subscriptions: voice.Events);
            await using (var first = await Subscribe())
                await WaitFor(first, "before", ct);

            // The level follows all gap frames on the same ordered provider pipe.
            steps.WriteByte(1);
            while (voice.Current.Level != .75) await Task.Delay(10, ct);
            var mic = await Read(input);
            var play = await Read(output);
            Check((double)mic["level"]! == .75 && (double)play["level"]! == .25 &&
                (string?)mic["session"] == (string?)play["session"] && voice.Current.Level == .75);
            await Next(change);
            var replaced = await Read(change);
            Check((string?)replaced["session"] == (string?)mic["session"] &&
                (long)replaced["floor"]! >= (long)mic["high"]! && replaced[Output] == null);
            await using var resumed = await Subscribe();
            await WaitFor(resumed, "restored", ct);
            steps.WriteByte(2);
            await WaitFor(resumed, "final", ct);
            await Next(change); // [] before the output reset; output-only peer remains subscribed.
            await voice.InterruptAsync().WaitAsync(ct);
            await WaitFor(resumed, "cleared", ct);
            var zero = await Read(output);
            Check((double)zero["level"]! == 0 && (int)zero[Output]! == 2);
            Check((await Read(change))[Output] == null);
            Check((double)(await Read(input))["level"]! == .75 && voice.Current.Level == .75);
            await using var after = await Subscribe();
            await WaitFor(after, "empty", ct);
            await voice.StopAsync().WaitAsync(ct);
            await WaitFor(resumed, "idle", ct);
            Check(voice.Current.Level == 0 && (await Read(late))[Wake] == null);
            voice.Events.WakeDetected();
            Check((int)(await Read(late))[Wake]! == 1 && (int)(await Read(change))[Wake]! == 1);
            await WaitFor(silent, "ready", ct);
            Check(!silent.FirstSnapshotWritten.IsCompleted);
            await WaitFor(input, "ready", ct);
            await WaitFor(output, "ready", ct);
            voice.Events.ResetWake();
        }
        finally { Environment.SetEnvironmentVariable(Steps, null); }
    }

    private delegate void WriteFrame(string kind, string name, JsonObject body, string? sid = null,
        string? reply = null, int seq = 1);

    private static void AnswerChild(string role, WriteFrame send)
    {
        var model = new AtomState();
        var status = new JsonObject();
        long floor = -1;
        string? session = null;
        int captions = 0;
        void Caption(string key, string text, bool final = false, string? id = null) =>
            send("event", "caption.changed", new() { ["segmentId"] = key, ["text"] = text, ["final"] = final },
                id ?? session, seq: ++captions);
        if (role == "animation") send("command", "events.subscribe", new() { ["topics"] = AtomState.FeedbackTopics });
        while (Console.ReadLine() is string line)
        {
            var f = JsonNode.Parse(line)!.AsObject();
            var name = f["name"]!.GetValue<string>();
            var body = f["payload"]!.AsObject();
            var sid = f["sessionId"]?.GetValue<string>();
            switch (f["kind"]!.GetValue<string>())
            {
                case "result":
                    Check(name == "events.subscribe");
                    floor = body["revision"]!.GetValue<long>();
                    session = body["sessionId"]!.GetValue<string>();
                    Check(body["snapshot"]![Wake] == null && JsonNode.DeepEquals(body["topics"], AtomState.FeedbackTopics));
                    model.Restore(body);
                    var view = model.Current;
                    status["restored"] = model.OutputLevel == .25 && view is { State: "speaking", Text: "断开期间", Level: .75,
                        Connection: "connected", Tools: 1 } &&
                        body["snapshot"]!["session.state"]!["responseId"]!.GetValue<string>() == "r";
                    status["empty"] = model.OutputLevel == 0 && view is { State: "listening", Text: "" } && body["snapshot"]!["caption.changed"] == null;
                    break;
                case "event":
                    Check(floor >= 0 && f["revision"]!.GetValue<long>() > floor);
                    if (name == "caption.changed")
                        Check(sid == session && body["text"]!.GetValue<string>() is "开头" or "续写" or "终稿");
                    if (name == Output && (double)body["level"]! == 0 && status["final"] != null)
                    {
                        Check(sid == session && model.OutputLevel == .25 && model.Current.Level == .75);
                        status["zero"] = true;
                    }
                    model.Accept(f);
                    if (model.Current.Text == "续写") status["continued"] = true;
                    if (model.Current.Text == "终稿" && name == "caption.changed")
                    {
                        Check(status["continued"]?.GetValue<bool>() == true && body["final"]!.GetValue<bool>());
                        status["final"] = true;
                    }
                    if (model.Current is { State: "listening", Text: "" } && status["zero"] != null && model.OutputLevel == 0) status["cleared"] = true;
                    if (model.OutputLevel == 0 && model.Current is { State: "idle", Text: "", Level: 0 }) status["idle"] = true;
                    break;
                case "command":
                    var result = new JsonObject();
                    switch (name)
                    {
                        case "test.status":
                            status["before"] = model.Current is { State: "speaking", Text: "开头" };
                            result = status;
                            break;
                        case "provider.configure": result["valid"] = true; break;
                        case "session.tools": result["revision"] = body["revision"]!.DeepClone(); break;
                        case "session.start":
                            session = sid;
                            result["state"] = "listening";
                            break;
                        case "session.interrupt":
                            Check(sid == session && body["responseId"]!.GetValue<string>() == "r");
                            send("event", "session.state", new() { ["state"] = "listening" }, session, seq: 3);
                            send("event", Output, new() { ["level"] = .8 }, session, seq: 4);
                            Caption("assistant:old2", "打断后迟到", true);
                            result["state"] = "listening";
                            break;
                        case "session.stop": result["released"] = true; break;
                    }
                    send("result", name, result.DeepClone().AsObject(), sid, f["id"]!.GetValue<string>());
                    if (name == "plugin.shutdown") return;
                    if (name == "session.start")
                    {
                        using var steps = new NamedPipeClientStream(".", Environment.GetEnvironmentVariable(Steps)!, PipeDirection.In);
                        steps.Connect(5000);
                        send("event", "provider.connection", new() { ["state"] = "connected" });
                        send("event", "session.state", new() { ["state"] = "thinking", ["responseId"] = "r" }, session);
                        Caption("assistant:r", "开头");
                        send("event", "session.state", new() { ["state"] = "speaking", ["responseId"] = "r" }, session, seq: 2);
                        Check(steps.ReadByte() == 1);
                        Caption("assistant:r", "断开期间");
                        Caption("user:u", "输入", true);
                        Caption("assistant:old", "过期", true);
                        Caption("assistant:r", "跨会话", true, "foreign");
                        send("event", Output, new() { ["level"] = .25 }, session);
                        send("event", Output, new() { ["level"] = .9 }, "foreign", seq: 2);
                        send("event", Output, new() { ["level"] = 1.5 }, session, seq: 3);
                        send("event", Input, new() { ["level"] = .75 }, session);
                        Check(steps.ReadByte() == 2);
                        Caption("assistant:r", "续写");
                        Caption("assistant:r", "终稿", true);
                        Caption("assistant:r", "终稿后改写");
                    }
                    break;
                default: throw new InvalidDataException();
            }
        }
    }
}
