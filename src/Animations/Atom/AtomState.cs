using System.Text.Json.Nodes;

namespace Netor.Seenextor.Animations.Atom;

internal sealed record View(string State, string Connection, double Level, string Text, int? Tools, long WakeUntil, double Output)
{
    internal bool Waking(long now) => State == "idle" && now < WakeUntil;
    internal double MotionLevel => State switch { "speaking" => Output, "listening" => Level, _ => 0 };
}

// Owned by the pipe reader. Only immutable views cross into the renderer.
internal sealed class AtomState
{
    internal static JsonArray Topics => new("session.state", "provider.connection", "audio.level", "caption.changed", "tools.count");
    internal static JsonArray FeedbackTopics
    {
        get
        {
            var topics = Topics;
            topics.Add((JsonNode)"wake.detected");
            topics.Add((JsonNode)"audio.output.level");
            return topics;
        }
    }
    private long wakeUntil;
    internal bool WakePending => wakeUntil > Environment.TickCount64;
    internal double OutputLevel { get; private set; }
    private readonly Dictionary<string, (long Seq, long Revision)> marks = new();
    private long floor = -1, boundary, playbackBoundary;
    private string? session, response;
    private string state = "idle", connection = "", text = "";
    private bool locked;
    private double level;
    private int? tools;
    internal View Current => new(state, connection, level, state == "speaking" ? text : "", tools, wakeUntil, OutputLevel);

    internal void Restore(JsonObject result)
    {
        var snapshot = result["snapshot"]!.AsObject();
        floor = result["revision"]!.GetValue<long>();
        if (floor is < 0 or > 9007199254740991) throw new InvalidDataException();
        session = response = null;
        state = "idle";
        connection = text = "";
        tools = null;
        locked = false;
        level = 0;
        OutputLevel = 0;
        wakeUntil = 0;
        boundary = floor;
        var id = result["sessionId"]?.GetValue<string>();
        foreach (var topic in FeedbackTopics)
        {
            var name = topic!.GetValue<string>();
            if (snapshot[name] is JsonObject body) Apply(name, id, body, floor, true);
        }
    }

    internal void Accept(JsonObject frame)
    {
        var name = frame["name"]!.GetValue<string>();
        var seq = frame["seq"]!.GetValue<long>();
        var revision = frame["revision"]!.GetValue<long>();
        if (floor < 0 || seq is < 1 or > 9007199254740991 || revision is < 1 or > 9007199254740991)
            throw new InvalidDataException();
        var last = marks.GetValueOrDefault(name);
        if (revision <= floor || seq <= last.Seq || revision <= last.Revision) return;
        marks[name] = (seq, revision);
        Apply(name, frame["sessionId"]?.GetValue<string>(), frame["payload"]!.AsObject(), revision, false);
    }

    private void Apply(string topic, string? id, JsonObject body, long revision, bool restoring)
    {
        switch (topic)
        {
            case "wake.detected":
                if (!restoring && id == null && session == null && body.Count == 0 && revision > boundary)
                    wakeUntil = Environment.TickCount64 + 2000;
                return;
            case "tools.count":
                if (body["count"] is JsonValue n && n.TryGetValue<int>(out var count) && count >= 0) tools = count;
                return;
            case "provider.connection":
                connection = body["state"]!.GetValue<string>();
                return;
            case "session.state":
                var next = body["state"]!.GetValue<string>();
                if (next == "idle")
                {
                    if (id != null) return;
                }
                else if (string.IsNullOrWhiteSpace(id) || (!restoring && id != session &&
                         (session != null || next != "starting"))) return;
                if (next is not ("idle" or "starting" or "listening" or "thinking" or "speaking" or "stopping" or "recovering")) return;
                wakeUntil = 0;
                if (state != "speaking" || next != "speaking" || response != body["responseId"]?.GetValue<string>())
                {
                    playbackBoundary = revision;
                    OutputLevel = 0;
                }
                var run = next is "thinking" or "speaking" ? body["responseId"]?.GetValue<string>() : null;
                if (session != id || response != run || next is "idle" or "stopping" or "recovering")
                {
                    boundary = revision;
                    text = "";
                    locked = false;
                }
                if (session != id || next is "idle" or "stopping" or "recovering") level = 0;
                (session, response, state) = (id, run, next);
                return;
        }
        if (session == null || session != id || state is "stopping" or "recovering") return;
        if (topic == "audio.output.level" && state == "speaking" && revision >= playbackBoundary &&
            body["level"] is JsonValue sample && sample.TryGetValue<double>(out var output) && output is >= 0 and <= 1)
            OutputLevel = output;
        if (topic == "audio.level" && body["level"] is JsonValue v && v.TryGetValue<double>(out var value) && value is >= 0 and <= 1)
            level = value;
        // MOSS can send output.transcript before response.audio.started.
        if (topic != "caption.changed" || locked || string.IsNullOrWhiteSpace(response) || revision < boundary ||
            body["segmentId"]?.GetValue<string>() != "assistant:" + response) return;
        if (body["text"] is JsonValue t && t.TryGetValue<string>(out var content) &&
            body["final"] is JsonValue f && f.TryGetValue<bool>(out var final))
            (text, locked) = (content, final);
    }
}
