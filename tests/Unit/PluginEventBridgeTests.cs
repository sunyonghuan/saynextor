using System.Text.Json.Nodes;
using Netor.Saynextor.Core;
using Netor.Saynextor.PluginRuntime;

internal static class PluginEventBridgeTests
{
    internal static void Check(bool condition)
    {
        if (!condition) throw new InvalidDataException("事件契约断言失败");
    }

    public static void Run()
    {
        foreach (var role in new[] { "provider", "tools", "animation" })
        {
            try
            {
                PluginEventBridge.Validate(role, new() { ["topics"] = new JsonArray("session.state",
                    role == "animation" ? "session.ended" : "audio.level") });
                throw new InvalidDataException("越权订阅未被拒绝");
            }
            catch (RpcFault) { }
        }
        var meter = new Netor.Saynextor.Providers.Moss.PlaybackMeter();
        meter.QueuePcm([0, 64, 0, 128]);
        Check(meter.Poll(4, 0) == null); // queued only
        Check(meter.Poll(2, 1) == .5); // loud tail not yet consumed
        Check(meter.Poll(0, 20) == 0 && meter.Poll(0, 51) == null);
        meter.QueuePcm([0, 128, 0, 0]);
        Check(meter.Poll(2, 52) == 1);
        Check(meter.Poll(0, 53) == 0 && meter.Poll(0, 101) == null && meter.Poll(0, 151) == null);
        meter.QueuePcm([0, 64, 0, 128, 0, 0]);
        Check(meter.Poll(4, 160) == .5 && meter.Poll(2, 170) == null);
        Check(meter.Reset() == 0 && meter.Reset() == null);
        Check(meter.Poll(0, 211) == null);

        var bridge = new PluginEventBridge();
        var topics = new JsonArray("caption.changed", "audio.level", "tools.count", "session.state");
        var set = PluginEventBridge.Validate("animation", new() { ["topics"] = topics });
        JsonObject Read() => bridge.Snapshot(topics, set);
        JsonArray feedback = new("wake.detected", "audio.output.level");
        JsonObject request = new() { ["topics"] = feedback };
        foreach (var (role, minor) in new[] { ("tools", 1), ("provider", 1), ("animation", 0) })
        {
            try { PluginEventBridge.Validate(role, request, minor); Check(false); }
            catch (RpcFault) { }
        }
        var allowed = PluginEventBridge.Validate("animation", request);
        JsonObject Snapshot() => bridge.Snapshot(feedback, allowed)["snapshot"]!.AsObject();
        bridge.WakeDetected();
        Check(Snapshot().Count == 0 && Read()["revision"]!.GetValue<long>() == 1);
        bridge.ResetWake();
        Check(Read()["snapshot"]!["session.state"]!["state"]!.GetValue<string>() == "idle");
        bridge.Commit("a", "starting", null, "connecting", null);
        bridge.Commit("a", "speaking", "r", null, null);
        bridge.Output("a", .75);
        bridge.Output("a", double.NaN);
        bridge.Output("b", .25);
        Check(Snapshot()["audio.output.level"]!["level"]!.GetValue<double>() == .75);
        bridge.Count("a", 3);
        bridge.Commit("a", "listening", null, null, 0.5);
        Check(Snapshot()["audio.output.level"]!["level"]!.GetValue<double>() == 0);
        JsonObject caption = new() { ["segmentId"] = "x", ["final"] = true, ["text"] = "全文", ["extra"] = true };
        bridge.Caption("a", caption);
        var first = Read();
        caption["text"] = "过期";
        bridge.Caption("a", caption);
        bridge.Caption("b", caption);
        Check(JsonNode.DeepEquals(first, Read()));
        Check(first["snapshot"]!["caption.changed"]!.AsObject().Count == 3);
        Check(first["snapshot"]!["tools.count"]!["count"]!.GetValue<int>() == 3);
        bridge.Commit("a", "idle", null, "disconnected", 0);
        Check(Snapshot().Count == 0);
        var idle = Read();
        Check(idle["sessionId"] == null && idle["snapshot"]!["audio.level"] == null &&
            idle["snapshot"]!["caption.changed"] == null);
        bridge.Commit("b", "starting", null, null, null);
        bridge.Caption("b", caption);
        Check(Read()["snapshot"]!["caption.changed"] != null);
    }
}
