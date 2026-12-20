using System.Text.Json.Nodes;
using Netor.Seenextor.PluginRuntime;

namespace Netor.Seenextor.Core;

// Lock order: voice -> tool scope -> bridge -> peer. No reverse callbacks or pipe I/O.
public sealed class PluginEventBridge : IPluginSubscriptions
{
    private readonly object gate = new();
    private readonly Dictionary<PluginPeer, HashSet<string>> listeners = new();
    private readonly Dictionary<string, JsonObject> latest = new()
    {
        ["session.state"] = new() { ["state"] = "idle" }
    };
    private readonly HashSet<string> finalized = new();
    private string? session, answerSegment;
    private long revision;

    internal static HashSet<string> Validate(string role, JsonObject body, int minor = 1)
    {
        if (role is not ("animation" or "tools")) throw new RpcFault("unsupported_method");
        if (body["topics"] is not JsonArray array) throw new RpcFault("invalid_argument");
        HashSet<string> topics = new();
        foreach (var node in array)
        {
            if (node is not JsonValue value || !value.TryGetValue<string>(out var topic) ||
                !topics.Add(topic) || (minor < 1 && topic is "wake.detected" or "audio.output.level") || (topic != "session.state" && (role != "animation" ||
                topic is not ("wake.detected" or "audio.output.level" or "provider.connection" or "audio.level" or "caption.changed" or "tools.count"))))
                throw new RpcFault("invalid_argument");
        }
        return topics;
    }

    internal JsonObject Snapshot(JsonArray requested, HashSet<string> topics)
    {
        lock (gate)
        {
            var snapshot = new JsonObject();
            foreach (var topic in topics)
                if (latest.TryGetValue(topic, out var value)) snapshot[topic] = value.DeepClone();
            return new() { ["topics"] = requested.DeepClone(), ["revision"] = revision,
                ["sessionId"] = session, ["snapshot"] = snapshot };
        }
    }

    public void Replace(PluginPeer peer, JsonObject command)
    {
        var body = command["payload"]!.AsObject();
        var topics = Validate(peer.Manifest.Role, body, peer.ProtocolMinor);
        lock (gate)
        {
            peer.InstallSnapshot(command, Snapshot(body["topics"]!.AsArray(), topics));
            if (topics.Count == 0) listeners.Remove(peer);
            else listeners[peer] = topics;
        }
    }

    public void Remove(PluginPeer peer)
    {
        lock (gate) listeners.Remove(peer);
    }

    private void Publish(string name, string? id, JsonObject payload, bool retain = true)
    {
        if (retain) latest[name] = payload;
        revision++;
        foreach (var (peer, topics) in listeners)
            if (topics.Contains(name)) peer.PostEvent(name, id, revision, payload);
    }

    public void WakeDetected()
    {
        lock (gate) if (session == null) Publish("wake.detected", null, new(), retain: false);
    }

    public void ResetWake()
    {
        lock (gate) if (session == null) Publish("session.state", null, new() { ["state"] = "idle" });
    }

    internal void Output(string id, double level)
    {
        lock (gate)
        {
            if (id != session || !(level is >= 0 and <= 1) ||
                latest["session.state"]["state"]!.GetValue<string>() != "speaking") return;
            if (level == 0 && latest.GetValueOrDefault("audio.output.level")?["level"]?.GetValue<double>() == 0) return;
            Publish("audio.output.level", id, new() { ["level"] = level });
        }
    }

    internal void Commit(string? id, string? state, string? response, string? connection, double? level)
    {
        lock (gate)
        {
            if (state == "starting" && session == null && id != null) session = id;
            if (id != session) return;
            if (state is "stopping" or "recovering" or "idle")
            {
                latest.Remove("audio.level");
                latest.Remove("caption.changed");
                finalized.Clear();
                foreach (var peer in listeners.Keys) peer.ClearLevels();
                level = null;
            }
            if (session != null && state != null && state != "speaking" &&
                latest.GetValueOrDefault("audio.output.level")?["level"]?.GetValue<double>() > 0)
                Publish("audio.output.level", session, new() { ["level"] = 0d });
            if (state == "idle")
            {
                latest.Remove("audio.output.level");
                session = null;
            }
            if (state != null)
            {
                // Keep transcripts received in thinking across the transition to speaking.
                var next = state is "thinking" or "speaking" && response != null ? "assistant:" + response : null;
                if (answerSegment != next)
                {
                    latest.Remove("caption.changed");
                    answerSegment = next;
                }
                var payload = new JsonObject { ["state"] = state };
                if (response != null && state is "thinking" or "speaking") payload["responseId"] = response;
                Publish("session.state", session, payload);
            }
            if (connection != null) Publish("provider.connection", null, new() { ["state"] = connection });
            if (level is >= 0 and <= 1 && session != null)
                Publish("audio.level", session, new() { ["level"] = level.Value });
        }
    }

    internal void Caption(string id, JsonObject body)
    {
        if (body["segmentId"] is not JsonValue key || !key.TryGetValue<string>(out var segment) ||
            string.IsNullOrWhiteSpace(segment) || body["text"] is not JsonValue content ||
            !content.TryGetValue<string>(out var text) || body["final"] is not JsonValue flag ||
            !flag.TryGetValue<bool>(out var final)) return;
        lock (gate)
        {
            if (session != id || finalized.Contains(segment)) return;
            // MOSS can emit response.interrupted for an already retired run.
            if (segment.StartsWith("assistant:", StringComparison.Ordinal) && segment != answerSegment) return;
            if (final) finalized.Add(segment);
            // Continue forwarding other segments (including finals), but don't let
            // a late input transcript displace the active answer on reconnect.
            bool retain = answerSegment == null || segment == answerSegment ||
                latest.GetValueOrDefault("caption.changed")?["segmentId"]?.GetValue<string>() != answerSegment;
            Publish("caption.changed", id, new() { ["segmentId"] = segment, ["text"] = text, ["final"] = final }, retain);
        }
    }

    internal void Count(string id, int count)
    {
        lock (gate)
            if (session == id && latest.GetValueOrDefault("tools.count")?["count"]?.GetValue<int>() != count)
                Publish("tools.count", null, new() { ["count"] = count });
    }
}
