using System.Text.Json.Nodes;
using Netor.Seenextor.Core;
using Netor.Seenextor.PluginRuntime;
using static PluginEventBridgeTests;

internal static partial class Program
{
    private const string Input = "audio.level", Output = "audio.output.level", Wake = "wake.detected";

    private static async Task<PluginPeer> OpenProbe(VoiceSession voice, string id, CancellationToken ct)
    {
        var previous = Environment.GetEnvironmentVariable(Mode);
        Environment.SetEnvironmentVariable(Mode, id);
        try
        {
            var peer = await PluginPeer.OpenAsync(new Plugin("animation", id, "1", App),
                subscriptions: voice.Events, token: ct);
            try
            {
                await WaitFor(peer, "ready", ct);
                Check(peer.ProtocolMinor == (id == "probe-input" ? 0 : 1));
                Check(peer.NeedsSnapshot == (id == "probe-silent"));
                if (id != "probe-silent") await peer.FirstSnapshotWritten.WaitAsync(ct);
                return peer;
            }
            catch { await peer.DisposeAsync(); throw; }
        }
        finally { Environment.SetEnvironmentVariable(Mode, previous); }
    }

    // The child owns the topic plan. The parent only advances phases and reads observations.
    private static void ProbeChild(string id, WriteFrame send, Func<int> serial)
    {
        var status = new JsonObject();
        var marks = new Dictionary<string, (long Seq, long Revision)>();
        JsonArray active = new();
        long floor = -1, high = -1;
        string? session = null, pending = null;
        var plan = new Queue<(JsonArray Topics, bool Reject)>();
        void Advance()
        {
            status["ready"] = plan.Count == 0;
            if (plan.Count == 0) return;
            send("command", "events.subscribe", new() { ["topics"] = plan.Peek().Topics.DeepClone() });
            pending = $"p:{serial()}";
        }
        switch (id)
        {
            case "probe-input":
                plan.Enqueue((new(Input), false));
                plan.Enqueue((new("session.state", Output), true));
                plan.Enqueue((new("session.state", Wake), true));
                break;
            case "probe-output":
                plan.Enqueue((new(Output), false));
                plan.Enqueue((new(Input, Input), true));
                plan.Enqueue((new(Input, "unknown.topic"), true));
                plan.Enqueue((new(Input, "session.ended"), true));
                break;
            case "probe-switch": case "probe-late": plan.Enqueue((new(Wake), false)); break;
            case "probe-silent": break;
            default: throw new InvalidDataException();
        }
        Advance();
        while (Console.ReadLine() is string line)
        {
            var f = JsonNode.Parse(line)!.AsObject();
            string kind = (string)f["kind"]!, name = (string)f["name"]!;
            var body = f["payload"]!.AsObject();
            if (kind is "result" or "error")
            {
                Check(name == "events.subscribe" && pending != null && (string?)f["replyTo"] == pending);
                pending = null;
                var (topics, reject) = plan.Dequeue();
                if (reject) Check(kind == "error" && (string?)body["code"] == "invalid_argument");
                else
                {
                    Check(kind == "result" && JsonNode.DeepEquals(topics, body["topics"]));
                    active = topics;
                    floor = (long)body["revision"]!;
                    Check(floor >= 0 && floor >= high && body.ContainsKey("sessionId"));
                    high = floor;
                    var snapshot = body["snapshot"]!.AsObject();
                    session = (string?)body["sessionId"];
                    if (session == null || topics.Count == 0) Check(snapshot.Count == 0);
                    else Check(topics.Count == 1 && (string?)topics[0] == Output && snapshot.Count == 1 &&
                        (double)snapshot[Output]!["level"]! == .25);
                    status["floor"] = floor;
                    status["session"] = session;
                }
                Advance();
                continue;
            }
            if (kind == "event")
            {
                Check(floor >= 0 && active.Any(t => (string?)t == name));
                long seq = (long)f["seq"]!, rev = (long)f["revision"]!;
                var last = marks.GetValueOrDefault(name);
                Check(seq > last.Seq && rev > last.Revision && rev > floor);
                marks[name] = (seq, rev);
                high = Math.Max(high, rev);
                if (name == Wake) Check(!f.ContainsKey("sessionId") && body.Count == 0);
                else
                {
                    session ??= (string?)f["sessionId"];
                    Check(!string.IsNullOrEmpty(session) && session == (string?)f["sessionId"] && body.Count == 1);
                    status["session"] = session;
                    double level = (double)body["level"]!;
                    Check(level is >= 0 and <= 1);
                    status["level"] = level;
                }
                status[name] = (int?)status[name] + 1 ?? 1;
                status["high"] = high;
                continue;
            }
            Check(kind == "command");
            if (name == "test.next")
            {
                Check(id == "probe-switch" && pending == null);
                plan.Enqueue((active.Count == 1 && (string?)active[0] == Wake ? new JsonArray(Output) : new JsonArray(), false));
                Advance();
            }
            send("result", name, name == "test.status" ? status.DeepClone().AsObject() : new JsonObject(),
                reply: (string)f["id"]!);
            if (name == "plugin.shutdown") return;
        }
    }
}
