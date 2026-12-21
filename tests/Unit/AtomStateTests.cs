using System.Text.Json.Nodes;
using Netor.Saynextor.Animations.Atom;
using static PluginEventBridgeTests;

internal static class AtomStateTests
{
    public static void Run()
    {
        var model = new AtomState();
        static JsonObject Caption(string key, string value, bool final = false) => new()
            { ["segmentId"] = key, ["text"] = value, ["final"] = final };
        static JsonObject State(string state, string? run = null) => new()
            { ["state"] = state, ["responseId"] = run };
        void Send(string name, string? id, long seq, long revision, JsonObject body) => model.Accept(new()
            { ["name"] = name, ["sessionId"] = id, ["seq"] = seq, ["revision"] = revision, ["payload"] = body });
        const string captions = "caption.changed", states = "session.state";
        model.Restore(new() { ["sessionId"] = "a", ["revision"] = 10L, ["snapshot"] = new JsonObject
        {
            [states] = State("speaking", "r"), [captions] = Caption("assistant:r", "当前"),
            ["audio.output.level"] = new JsonObject { ["level"] = .125 },
            ["audio.level"] = new JsonObject { ["level"] = .5 }
        } });
        Check(model.Current is { Text: "当前", Level: .5, Tools: null });
        Check(model.Current.MotionLevel == .125);
        Send("audio.output.level", "a", 1, 11, new() { ["level"] = .875 });
        Check(model.OutputLevel == .875 && model.Current.Level == .5);
        Send(captions, "a", 1, 10, Caption("assistant:r", "水位"));
        Send(captions, "a", 2, 11, Caption("user:r", "用户"));
        Send(captions, "a", 3, 12, Caption("assistant:old", "旧轮"));
        Send(captions, "b", 4, 13, Caption("assistant:r", "其他会话"));
        Send(captions, "a", 4, 14, Caption("assistant:r", "重复序号"));
        Check(model.Current.Text == "当前");
        Send(captions, "a", 5, 15, Caption("assistant:r", "完整", true));
        Send(captions, "a", 6, 16, Caption("assistant:r", "迟到"));
        Send("audio.level", "a", 1, 14, new() { ["level"] = .25 });
        Check(model.Current is { Text: "完整", Level: .25, MotionLevel: .875 });
        Send("audio.output.level", "a", 2, 16, new() { ["level"] = 0d });
        Check(model.Current is { Level: .25, MotionLevel: 0 });
        Send(states, "a", 1, 17, State("listening"));
        Check(model.Current is { Text: "", MotionLevel: .25, Output: 0 });
        Send(states, null, 2, 18, State("idle"));
        Send(states, "b", 3, 19, State("starting"));
        Send(states, "b", 4, 20, State("thinking", "r"));
        Send(captions, "b", 7, 21, Caption("assistant:r", "新轮", true));
        Check(model.Current is { Text: "", Level: 0 });
        Send(states, "b", 5, 22, State("speaking", "r"));
        Send(states, "a", 6, 23, State("listening"));
        Send("audio.output.level", "b", 3, 21, new() { ["level"] = .8 });
        Check(model.Current is { Text: "新轮", MotionLevel: 0 });
        model.Restore(new() { ["revision"] = 24L, ["snapshot"] = new JsonObject() });
        Check(model.Current is { State: "idle", Text: "", Level: 0 });
        Send("wake.detected", null, 1, 25, new());
        var wake = model.Current;
        Check(model.WakePending && wake.Waking(wake.WakeUntil - 1) && !wake.Waking(wake.WakeUntil));
        Send(states, null, 7, 26, State("idle"));
        Check(!model.WakePending && model.Current.WakeUntil == 0);
    }
}
