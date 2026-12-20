using System.Net.WebSockets;
using System.Buffers.Binary;

using Netor.Seenextor.Core;

namespace Netor.Seenextor.Providers.Moss;

// One owner for the socket writer, audio devices and run state. One pending receive.
internal sealed partial class Live(Request start, Action<string, string?, JsonObject> publish)
{
    private readonly ClientWebSocket ws = new();
    private readonly Audio audio = new();
    private readonly CancellationTokenSource stop = new();
    private readonly Channel<Request> interrupts = Channel.CreateBounded<Request>(8);
    public string Id => start.Sid!;
    public Task Completion { get; private set; } = Task.CompletedTask;
    public bool Released { get; private set; }
    private bool voiceConfirmed;
    public string? RemoteId { get; private set; }
    public JsonNode? Usage { get; private set; }
    private bool closing, closed, active;
    private long closingAt;
    private Task<Packet>? pending;
    private sealed record Packet(JsonObject? Message, byte[]? Audio);

    public void Begin() => Completion = Task.Run(Run);
    public void Stop() => stop.Cancel();
    public void Interrupt(Request r)
    {
        if (!interrupts.Writer.TryWrite(r)) r.Reply(error: new Fault("invalid_state"));
    }

    private void Connection(string state) => publish("provider.connection", null, new() { ["state"] = state });
    private void Event(string name, JsonObject body) => publish(name, Id, body);

    private async Task<Packet> Receive()
    {
        using var body = new MemoryStream();
        byte[] buffer = new byte[8192];
        while (true)
        {
            var part = await ws.ReceiveAsync(buffer.AsMemory(), CancellationToken.None);
            if (part.MessageType == WebSocketMessageType.Close) throw new Fault("network_error");
            if (body.Length + part.Count > 4 * Limit) throw new Fault("protocol_error");
            body.Write(buffer, 0, part.Count);
            if (!part.EndOfMessage) continue;
            return part.MessageType == WebSocketMessageType.Text
                ? new(Parse(body.ToArray()), null) : new(null, body.ToArray());
        }
    }

    private async Task<Packet> Next(CancellationToken token)
    {
        pending ??= Receive();
        var packet = await pending.WaitAsync(token);
        pending = null;
        return packet;
    }

    private async Task Send(byte[] bytes, WebSocketMessageType type, CancellationToken token)
    {
        if (probe != null && type != WebSocketMessageType.Text) throw new InvalidOperationException();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(2000);
        await ws.SendAsync(bytes.AsMemory(), type, true, deadline.Token);
    }

    private Task Control(JsonObject message, CancellationToken token) =>
        Send(Encoding.UTF8.GetBytes(message.ToJsonString()), WebSocketMessageType.Text, token);

    private async Task<JsonObject> Expect(string action, CancellationToken token)
    {
        while (true)
        {
            var m = (await Next(token)).Message ?? throw new Fault("protocol_error");
            switch (m.Need("action"))
            {
                case "error": throw new Fault("protocol_error");
                case "session.closed": Closed(m); throw new Fault("network_error");
                case "session.closing": closing = true; throw new Fault("network_error");
                case var a when a == action: return m["data"]!.AsObject();
            }
        }
    }

    private VoiceStage phase = VoiceStage.Start;
    private void Phase(VoiceStage value, string? error = null)
    {
        phase = value;
        if (probe == null) VoiceLog.Mark(value, error);
    }

    private async Task Initialize(CancellationToken token)
    {
        var c = Config(start.Payload);
        ws.Options.CollectHttpResponseDetails = true;
        ws.Options.SetRequestHeader("Authorization", "Bearer " + c.Need("apiKey"));
        string model = c.Str("model") ?? "moss-live-1.1";
        if (probe != null) probe["connectStarted"] = true;
        Phase(VoiceStage.Connect);
        await ws.ConnectAsync(new Uri("wss://api.mosi.cn/v1/realtime?model=" + model), token);
        if (probe != null) probe["connected"] = true;
        Phase(VoiceStage.Attach);
        await Control(new() { ["action"] = "attach_session" }, token);
        if (probe != null) probe["attachSent"] = true;
        RemoteId = (await Expect("session_attached", token)).Need("session_id");
        if (c.Str("voiceId") is string voice)
        {
            Phase(VoiceStage.Voice);
            await Control(new() { ["action"] = "change_voice", ["voice_name"] = voice }, token);
            var changed = await Expect("voice_changed", token);
            if (changed.Str("name") != voice || (changed["error"] != null && changed.Str("error") != ""))
                throw new Fault("invalid_argument", "voiceId");
            voiceConfirmed = true;
        }
        if (c.Str("instructions") is string rules && !string.IsNullOrWhiteSpace(rules))
        {
            Phase(VoiceStage.Instructions);
            await Control(new() { ["action"] = "session.update", ["session"] = new JsonObject { ["instructions"] = rules } }, token);
            var data = await Expect("session.updated", token);
            if (data["error"] != null && data.Str("error") != "") throw new Fault("invalid_argument", "instructions");
        }
        token.ThrowIfCancellationRequested();
        Phase(VoiceStage.Tools);
        await ConfigureTools(token);
        token.ThrowIfCancellationRequested();
        Phase(VoiceStage.Device);
        if (probe == null) audio.Start();
        token.ThrowIfCancellationRequested();
    }

    private async Task Welcome(CancellationToken token)
    {
        var welcome = start.Payload["config"]!.AsObject().Str("welcomeText") ?? "你好，我是小未来，有什么可以帮你？";
        if (!string.IsNullOrWhiteSpace(welcome))
        {
            Phase(VoiceStage.Welcome);
            await Control(new()
            {
                ["action"] = "response.create",
                ["event_id"] = "welcome-" + Guid.NewGuid().ToString("N"),
                ["response"] = new JsonObject { ["speech"] = welcome, ["interrupt"] = false }
            }, token);
            Phase(VoiceStage.WelcomeSent);
        }
        else Phase(VoiceStage.WelcomeDisabled);
    }

    private async Task Run()
    {
        Fault? error = null;
        using var init = CancellationTokenSource.CreateLinkedTokenSource(stop.Token, start.Deadline.Token);
        init.CancelAfter(29000);
        try
        {
            Connection("connecting");
            await Initialize(init.Token);
            active = true;
            Phase(VoiceStage.Connected);
            Connection("connected");
            start.Reply(new() { ["state"] = "listening" });
            await Welcome(stop.Token);
            Phase(VoiceStage.AwaitAudio);
            await Pump();
        }
        catch (Exception ex)
        {
            error = stop.IsCancellationRequested ? new Fault("cancelled") :
                !active && start.Deadline.IsCancellationRequested ? start.Expired :
                ws.HttpStatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden ? new Fault("auth_failed") :
                ex as Fault ?? new Fault(ex is OperationCanceledException ? "timeout" :
                    ex is WebSocketException or IOException or HttpRequestException ? "network_error" : "protocol_error");
            if (!stop.IsCancellationRequested) Phase(phase, error.Message);
        }
        finally
        {
            EndUpdates();
            toolLife.Cancel();
            interrupts.Writer.TryComplete();
            while (interrupts.Reader.TryRead(out var r)) r.Reply(error: new Fault("stale_session"));
            try
            {
                ReportOutput(Meter?.Reset());
                audio.Dispose();
                await Finish();
                Released = true;
            }
            finally
            {
                ws.Dispose();
                Connection(error != null && !stop.IsCancellationRequested ? "failed" : "disconnected");
                if (!active) start.Reply(error: error ?? new Fault("internal_error"));
                else if (!stop.IsCancellationRequested)
                    Event("session.ended", new() { ["reason"] = error?.Message ?? "session.closed", ["released"] = Released });
            }
        }
    }

    private void Closed(JsonObject message)
    {
        closed = true;
        Usage = message["data"]?["usage"]?.DeepClone();
    }

    private async Task Finish()
    {
        using var deadline = new CancellationTokenSource(active ? 3200 : 400);
        try
        {
            if (ws.State != WebSocketState.Open || RemoteId == null) return;
            if (!closed && !closing)
            {
                // A hangup reply can be immediately followed by session.stop in the same pipe read.
                await FlushTools(deadline.Token, true);
                await Control(new() { ["action"] = "session.close" }, deadline.Token);
                if (probe != null) probe["closeSent"] = true;
            }
            while (!closed)
            {
                var m = (await Next(deadline.Token)).Message;
                if (m?.Str("action") == "session.closed") Closed(m);
            }
            await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, deadline.Token);
        }
        catch { ws.Abort(); } // Missing usage remains unknown.
    }

    private async Task Pump()
    {
        byte[] mic = new byte[640];
        long levelAt = 0, lastInput = Environment.TickCount64;
        while (!closed)
        {
            stop.Token.ThrowIfCancellationRequested();
            while (interrupts.Reader.TryRead(out var r)) await CancelRun(r);
            pending ??= Receive();
            if (pending.IsCompleted) await Handle(await Next(stop.Token));
            if (closed) return;
            if (!closing)
            {
                await PumpDirectory();
                await FlushTools(stop.Token, false);
            }
            await Progress();
            long now = Environment.TickCount64;
            if (!closing && audio.Read(mic))
            {
                lastInput = now;
                if (now >= levelAt)
                {
                    int peak = 0;
                    for (int i = 0; i < mic.Length; i += 2)
                        peak = Math.Max(peak, Math.Abs((int)BinaryPrimitives.ReadInt16LittleEndian(mic.AsSpan(i))));
                    Event("audio.level", new() { ["level"] = peak / 32768.0 });
                    levelAt = now + 60;
                }
                await Send(mic, WebSocketMessageType.Binary, stop.Token);
            }
            if (closing && now - closingAt > 5000) throw new Fault("timeout");
            if (!closing && now - lastInput > 3000) throw new Fault("device_unavailable");
            if (pending != null && !pending.IsCompleted) await Task.Delay(4, stop.Token);
        }
    }
}
