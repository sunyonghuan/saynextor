using System.Text.Json.Nodes;

namespace Netor.Saynextor.PluginRuntime;

public interface IPluginSubscriptions
{
    void Replace(PluginPeer peer, JsonObject command);
    void Remove(PluginPeer peer);
}

public sealed partial class PluginPeer
{
    private readonly TaskCompletionSource snapshotWritten = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task FirstSnapshotWritten => snapshotWritten.Task;
    private IPluginSubscriptions? subscriptions;
    private CancellationToken enabled;
    private readonly Dictionary<string, long> outgoing = new();
    private sealed class Meter
    {
        internal long Next;
        internal JsonObject? Delayed;
        internal bool Pending;
    }
    private readonly Dictionary<string, Meter> meters = new()
    {
        ["audio.level"] = new(), ["audio.output.level"] = new()
    };
    private static bool ResetFrame(JsonObject frame) => Required(frame, "name") == "audio.output.level" &&
        frame["payload"]!["level"]!.GetValue<double>() == 0;
    private bool CanSubscribe => (Manifest.Role == "animation" || (Manifest.Role == "tools" && enabled.CanBeCanceled)) &&
        !enabled.IsCancellationRequested && !lifetime.IsCancellationRequested &&
        Volatile.Read(ref closing) == 0;

    private void WakeWriter()
    {
        if (signal.CurrentCount == 0) signal.Release();
    }

    public void InstallSnapshot(JsonObject command, JsonObject result)
    {
        lock (gate)
        {
            if (!CanSubscribe) throw new RpcFault("plugin_exited");
            // Reject oversize snapshots before invalidating the previous generation.
            Reply(command, result);
            normal.RemoveEvents();
            foreach (var m in meters.Values) m.Delayed = null;
        }
    }

    public void ClearLevels()
    {
        lock (gate)
        {
            normal.RemoveEvents("audio.level");
            meters["audio.level"].Delayed = null;
        }
    }

    public void PostEvent(string topic, string? session, long revision, JsonObject payload)
    {
        lock (gate)
        {
            if (!CanSubscribe) return;
            var frame = new JsonObject { ["kind"] = "event", ["name"] = topic,
                ["revision"] = revision, ["payload"] = payload.DeepClone() };
            if (session != null) frame["sessionId"] = session;
            if (meters.TryGetValue(topic, out var meter))
            {
                normal.RemoveEvents(topic);
                meter.Delayed = null;
                if (!ResetFrame(frame) && Environment.TickCount64 < meter.Next)
                {
                    meter.Delayed = frame;
                    ScheduleLevel(meter);
                    return;
                }
            }
            EnqueueEvent(frame);
        }
    }

    private void EnqueueEvent(JsonObject frame)
    {
        try { Send(frame, control: false); }
        catch (RpcFault e) when (e.Message == "busy" && meters.ContainsKey(Required(frame, "name")) && !ResetFrame(frame))
        {
            var meter = meters[Required(frame, "name")];
            meter.Delayed = frame;
            ScheduleLevel(meter);
        }
        catch (RpcFault) { _ = lifetime.CancelAsync(); }
    }

    private void ScheduleLevel(Meter meter)
    {
        if (meter.Pending) return;
        meter.Pending = true;
        _ = FlushLevel(meter);
    }

    private async Task FlushLevel(Meter meter)
    {
        await Task.Delay((int)Math.Clamp(meter.Next - Environment.TickCount64, 10, 50)).ConfigureAwait(false);
        lock (gate)
        {
            meter.Pending = false;
            if (meter.Delayed == null || !CanSubscribe) return;
            var frame = meter.Delayed;
            meter.Delayed = null;
            EnqueueEvent(frame);
        }
    }
}
