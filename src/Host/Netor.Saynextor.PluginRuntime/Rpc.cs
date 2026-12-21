using System.Text.Json.Nodes;

namespace Netor.Saynextor.PluginRuntime;

public sealed partial class PluginPeer
{
    private sealed class Pending(string name, string? sid)
    {
        internal readonly string Name = name;
        internal readonly string? Session = sid;
        internal readonly TaskCompletionSource<JsonObject> Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal string? Id;
        internal bool Abandoned;
        internal long Deadline;
    }

    public event Action<JsonObject>? ResultWritten;
    private sealed record Item(JsonObject Frame, Pending? Request, int Bytes, JsonObject? Origin);
    private sealed class Lane(int capacity, PluginPeer owner)
    {
        private readonly Queue<Item> queue = new();
        private int bytes;
        private long pressureEpoch;
        private bool congested;
        private bool Full => queue.Count >= capacity || bytes >= 2 * Limit;

        // Bounded reserve absorbs a transient burst. All lane operations hold peer.gate.
        private void CheckPressure()
        {
            if (Full == congested) return;
            congested = !congested;
            var epoch = ++pressureEpoch;
            if (congested) _ = CheckLater(epoch);
        }

        private async Task CheckLater(long epoch)
        {
            await Task.Delay(2000).ConfigureAwait(false);
            lock (owner.gate)
                if (epoch == pressureEpoch && Full && !owner.lifetime.IsCancellationRequested)
                    _ = owner.lifetime.CancelAsync();
        }
        internal bool Offer(Item item)
        {
            bool pressure = Full || bytes + item.Bytes > 2 * Limit;
            if (pressure && (item.Request != null && this == owner.normal ||
                owner.meters.ContainsKey(Required(item.Frame, "name")) && !ResetFrame(item.Frame))) return false;
            if (queue.Count >= capacity + 16 || bytes + item.Bytes > 3 * Limit) return false;
            queue.Enqueue(item);
            bytes += item.Bytes;
            CheckPressure();
            return true;
        }
        internal void RemoveEvents(string? topic = null)
        {
            for (int i = queue.Count; i > 0; i--)
            {
                var item = queue.Dequeue();
                if (item.Frame.ContainsKey("revision") && (topic == null || (Required(item.Frame, "name") == topic && !ResetFrame(item.Frame))))
                    bytes -= item.Bytes;
                else queue.Enqueue(item);
            }
            CheckPressure();
        }
        internal Item? Take()
        {
            if (!queue.TryDequeue(out var item)) return null;
            bytes -= item.Bytes;
            CheckPressure();
            return item;
        }
    }

    private Lane? normalLane, priorityLane;
    private Lane normal => normalLane ??= new Lane(128, this);
    private Lane priority => priorityLane ??= new Lane(16, this);
    private readonly SemaphoreSlim signal = new(0, 1), slots = new(32, 32);

    private void Send(JsonObject frame, Pending? request = null, bool control = true, JsonObject? origin = null)
    {
        // Reserve space for the writer's monotonic id and optional cancel sequence.
        int bytes = Utf8.GetByteCount(frame.ToJsonString()) + 64;
        if (bytes > Limit) throw new RpcFault("invalid_argument");
        lock (gate)
        {
            if (lifetime.IsCancellationRequested) throw new RpcFault("plugin_exited");
            if (!(control ? priority : normal).Offer(new(frame, request, bytes, origin)))
            {
                if (control) _ = lifetime.CancelAsync();
                throw new RpcFault("busy");
            }
            WakeWriter();
        }
    }

    public async Task<JsonObject> CallAsync(string name, JsonObject payload, string? session = null,
        int timeout = 5000, CancellationToken token = default)
    {
        if (timeout is < 1 or > 120000 || name.Length == 0 || session == "") throw new ArgumentException();
        token.ThrowIfCancellationRequested();
        bool control = name is "plugin.ping" or "session.stop" or "plugin.shutdown";
        var r = new Pending(name, session);
        var frame = new JsonObject { ["kind"] = "command", ["name"] = name, ["payload"] = payload.DeepClone(), ["timeoutMs"] = timeout };
        if (session != null) frame["sessionId"] = session;
        if (!control && !slots.Wait(0)) throw new RpcFault("busy");
        try
        {
            r.Deadline = Environment.TickCount64 + timeout;
            Send(frame, r, control);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
            try { return await r.Done.Task.WaitAsync(TimeSpan.FromMilliseconds(timeout), linked.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { throw new RpcFault("plugin_exited"); }
        }
        finally
        {
            if (!control) slots.Release();
            lock (gate)
            {
                r.Abandoned = true;
                if (r.Id != null && pending.Remove(r.Id) && !lifetime.IsCancellationRequested && name is not ("session.stop" or "plugin.shutdown"))
                    Send(new() { ["kind"] = "event", ["name"] = "rpc.cancel", ["payload"] = new JsonObject { ["requestId"] = r.Id } });
            }
        }
    }

    private async Task Write()
    {
        var stream = process.StandardInput.BaseStream;
        while (true)
        {
            await signal.WaitAsync(lifetime.Token);
            JsonObject frame;
            Item item;
            lock (gate)
            {
                var next = priority.Take() ?? normal.Take();
                if (next == null) continue;
                WakeWriter();
                item = next;
                if (item.Frame.ContainsKey("revision"))
                {
                    if (!CanSubscribe) continue;
                    if (meters.TryGetValue(Required(item.Frame, "name"), out var meter) && !ResetFrame(item.Frame))
                    {
                        if (Environment.TickCount64 < meter.Next)
                        {
                            meter.Delayed = item.Frame;
                            ScheduleLevel(meter);
                            continue;
                        }
                        meter.Next = Environment.TickCount64 + 50;
                    }
                }
                if (item.Request?.Abandoned == true) continue;
                if (item.Request is { } queued)
                {
                    var left = queued.Deadline - Environment.TickCount64;
                    if (left <= 0)
                    {
                        queued.Done.TrySetException(new TimeoutException());
                        continue;
                    }
                    item.Frame["timeoutMs"] = (int)left;
                }
                if (++sent > Max) throw new InvalidDataException();
                var id = $"h:{sent}";
                frame = item.Frame;
                frame["id"] = id;
                if (item.Request is { } request) pending.Add(request.Id = id, request);
                if (frame["kind"]!.GetValue<string>() == "event")
                {
                    string topic = Required(frame, "name");
                    long seq = outgoing.GetValueOrDefault(topic) + 1;
                    if (seq > Max) throw new InvalidDataException();
                    frame["seq"] = outgoing[topic] = seq;
                }
            }
            byte[] line = Utf8.GetBytes(frame.ToJsonString() + "\n");
            await Task.Run(async () =>
            {
                await stream.WriteAsync(line, lifetime.Token);
                await stream.FlushAsync(lifetime.Token);
            }).WaitAsync(TimeSpan.FromSeconds(2));
            if (item.Origin != null)
            {
                if (Required(item.Origin, "name") == "events.subscribe") snapshotWritten.TrySetResult();
                ResultWritten?.Invoke(item.Origin);
            }
        }
    }

    private static string Required(JsonObject frame, string key) =>
        frame[key]?.GetValue<string>() is { Length: > 0 } value ? value : throw new InvalidDataException();

    private static long Number(string id, char prefix)
    {
        if (id.Length < 3 || id[0] != prefix || id[1] != ':' || !long.TryParse(id.AsSpan(2), out long n) ||
            n is < 1 or > Max || id != $"{prefix}:{n}") throw new InvalidDataException();
        return n;
    }

    private void Route(JsonObject frame)
    {
        var id = Required(frame, "id");
        long number = Number(id, 'p');
        if (number <= received) throw new InvalidDataException();
        received = number;
        var name = Required(frame, "name");
        var kind = Required(frame, "kind");
        var body = frame["payload"]!.AsObject();
        var sid = frame.ContainsKey("sessionId") ? Required(frame, "sessionId") : null;
        if (frame.ContainsKey("timeoutMs") != (kind == "command") || frame.ContainsKey("seq") != (kind == "event") ||
            frame.ContainsKey("replyTo") != (kind is "result" or "error")) throw new InvalidDataException();
        int ms = kind == "command" ? frame["timeoutMs"]!.GetValue<int>() : 1;
        if (ms is < 1 or > 120000) throw new InvalidDataException();
        if (!ready.Task.IsCompletedSuccessfully)
        {
            if (kind != "command" || name != "plugin.hello" || sid != null) throw new InvalidDataException();
            CheckIdentity(body, true);
            Reply(frame, new() { ["instanceId"] = InstanceId, ["protocolMajor"] = 1, ["protocolMinor"] = ProtocolMinor, ["capabilities"] = NeedsSnapshot ? new JsonArray("events.initialSnapshot") : new JsonArray() });
            ready.TrySetResult();
            return;
        }
        switch (kind)
        {
            case "result": case "error":
                var key = Required(frame, "replyTo");
                Number(key, 'h');
                lock (gate)
                {
                    if (!pending.TryGetValue(key, out var r)) return;
                    if (r.Name != name || r.Session != sid) throw new InvalidDataException();
                    if (kind == "error") r.Done.TrySetException(new RpcFault(Required(body, "code")));
                    else r.Done.TrySetResult(body);
                    pending.Remove(key);
                }
                break;
            case "event":
                long seq = frame["seq"]!.GetValue<long>();
                if (seq is < 1 or > Max) throw new InvalidDataException();
                if (seq <= sequences.GetValueOrDefault(name)) return;
                if (sequences.Count >= 256 && !sequences.ContainsKey(name)) throw new InvalidDataException();
                sequences[name] = seq;
                if (name == "rpc.cancel")
                {
                    lock (gate) incoming.GetValueOrDefault(Required(body, "requestId"))?.CancelAsync();
                }
                else if (!frame.ContainsKey("revision")) Notification?.Invoke(this, frame);
                break;
            case "command":
                if (name == "plugin.hello") throw new InvalidDataException();
                // Ordered local registration only. Never enter Core under the pipe lock.
                if (name == "events.subscribe")
                {
                    try
                    {
                        if (subscriptions == null || !CanSubscribe) throw new RpcFault("unsupported_method");
                        if (sid != null) throw new RpcFault("invalid_argument");
                        subscriptions.Replace(this, frame);
                    }
                    catch (RpcFault fault) { Reply(frame, null, fault.Message); }
                    return;
                }
                lock (gate)
                {
                    if (incoming.Count >= 32) { Reply(frame, null, "busy"); return; }
                    var cancel = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                    var deadline = Environment.TickCount64 + ms;
                    cancel.CancelAfter(ms);
                    incoming.Add(id, cancel);
                    _ = Task.Run(() => Handle(frame, id, cancel, deadline));
                }
                break;
            default: throw new InvalidDataException();
        }
    }

    private async Task Handle(JsonObject frame, string id, CancellationTokenSource cancel, long deadline)
    {
        JsonObject? result = null;
        string? error = null;
        try
        {
            cancel.Token.ThrowIfCancellationRequested();
            if (Handler == null) throw new RpcFault("unsupported_method");
            var left = deadline - Environment.TickCount64;
            if (left <= 0) throw new RpcFault("timeout");
            frame["timeoutMs"] = (int)left;
            result = await Handler(frame, cancel.Token).WaitAsync(cancel.Token);
        }
        catch (RpcFault f) { error = f.Message; }
        catch (OperationCanceledException) { error = Environment.TickCount64 >= deadline ? "timeout" : "cancelled"; }
        catch { error = "internal_error"; }
        finally
        {
            lock (gate) incoming.Remove(id);
            cancel.Dispose();
        }
        try { Reply(frame, result, error); }
        catch { lifetime.Cancel(); }
    }

    private void Reply(JsonObject frame, JsonObject? result, string? error = null)
    {
        var reply = new JsonObject
        {
            ["kind"] = error == null ? "result" : "error", ["name"] = Required(frame, "name"), ["replyTo"] = Required(frame, "id"),
            ["payload"] = result?.DeepClone() ?? new JsonObject { ["code"] = error, ["message"] = error, ["retryable"] = error == "busy", ["details"] = new JsonObject() }
        };
        if (frame.ContainsKey("sessionId")) reply["sessionId"] = Required(frame, "sessionId");
        Send(reply, origin: error == null ? frame : null);
    }
}
