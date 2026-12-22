using System.Net.WebSockets;
using System.Buffers.Binary;

using Netor.Saynextor.Core;

namespace Netor.Saynextor.Providers.Aliyun;

// One owner for the socket writer, audio devices and run state. One pending receive.
// Upstream: DashScope Qwen-Omni-Realtime (OpenAI-realtime style, all frames JSON text,
// audio base64 inside events; input pcm16 16 kHz, output pcm16 24 kHz).
internal sealed partial class Live(Request start, Action<string, string?, JsonObject> publish, string? sample = null)
{
    private readonly string? sampleText = sample;
    private readonly ClientWebSocket ws = new();
    private readonly Audio audio = new();
    private readonly CancellationTokenSource stop = new();
    private readonly Channel<Request> interrupts = Channel.CreateBounded<Request>(8);
    public string Id => start.Sid!;
    public Task Completion { get; private set; } = Task.CompletedTask;
    public bool Released { get; private set; }
    public string? RemoteId { get; private set; }
    public JsonNode? Usage { get; private set; }
    private bool active;
    private Task<JsonObject>? pending;

    public void Begin() => Completion = Task.Run(Run);
    public void Stop() => stop.Cancel();
    public void Interrupt(Request r)
    {
        if (!interrupts.Writer.TryWrite(r)) r.Reply(error: new Fault("invalid_state"));
    }

    private void Connection(string state) => publish("provider.connection", null, new() { ["state"] = state });
    private void Event(string name, JsonObject body) => publish(name, Id, body);

    private async Task<JsonObject> Receive()
    {
        using var body = new MemoryStream();
        byte[] buffer = new byte[8192];
        while (true)
        {
            var part = await ws.ReceiveAsync(buffer.AsMemory(), CancellationToken.None);
            if (part.MessageType == WebSocketMessageType.Close) throw new Fault("network_error");
            if (part.MessageType != WebSocketMessageType.Text) throw new Fault("protocol_error");
            if (body.Length + part.Count > 4 * Limit) throw new Fault("protocol_error");
            body.Write(buffer, 0, part.Count);
            if (!part.EndOfMessage) continue;
            return Parse(body.ToArray());
        }
    }

    private async Task<JsonObject> Next(CancellationToken token)
    {
        pending ??= Receive();
        var message = await pending.WaitAsync(token);
        pending = null;
        return message;
    }

    private async Task Control(JsonObject message, CancellationToken token)
    {
        message["event_id"] ??= "event_" + Guid.NewGuid().ToString("N");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(2000);
        await ws.SendAsync(Encoding.UTF8.GetBytes(message.ToJsonString()).AsMemory(),
            WebSocketMessageType.Text, true, deadline.Token);
    }

    // Await one specific server event; upstream errors surface as typed faults.
    private async Task<JsonObject> Expect(string type, CancellationToken token)
    {
        while (true)
        {
            var m = await Next(token);
            switch (m.Need("type"))
            {
                case "error": throw Upstream(m);
                case var t when t == type: return m;
            }
        }
    }

    private static Fault Upstream(JsonObject message)
    {
        var error = message["error"] as JsonObject;
        string code = error?.Str("code") ?? "", param = error?.Str("param") ?? "";
        if (code.Contains("auth", StringComparison.OrdinalIgnoreCase) ||
            code.Contains("api_key", StringComparison.OrdinalIgnoreCase) ||
            code.Contains("apikey", StringComparison.OrdinalIgnoreCase)) return new Fault("auth_failed");
        if (code is "Throttling" or "Throttling.RateQuota" or "Throttling.AllocationQuota") return new Fault("busy");
        if (param.StartsWith("session.voice", StringComparison.Ordinal)) return new Fault("invalid_argument", "voiceId");
        if (param.StartsWith("session.instructions", StringComparison.Ordinal)) return new Fault("invalid_argument", "instructions");
        if (param.StartsWith("session.tools", StringComparison.Ordinal)) return new Fault("invalid_argument", "items");
        return new Fault("protocol_error");
    }

    private VoiceStage phase = VoiceStage.Start;
    private void Phase(VoiceStage value, string? error = null)
    {
        phase = value;
        VoiceLog.Mark(value, error);
    }

    private Task? devices;
    private async Task OpenDevices(CancellationToken token)
    {
        // A preview probe only needs playback. A real session opens both devices.
        Phase(VoiceStage.Device);
        try
        {
            await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                audio.Start(playbackOnly: sampleText != null, outputRate: 24000);
            }, token);
        }
        catch (Exception ex) when (ex is not Fault && ex is not OperationCanceledException)
        {
            throw new Fault("device_unavailable");
        }
    }

    // Connect, confirm session.update, then open devices. No device is live while the
    // session is shaped, exactly as the contract orders it.
    private async Task Initialize(CancellationToken token)
    {
        var c = Config(start.Payload);
        // Offline verification hook: a local fake upstream may present a self-signed
        // certificate. Only ever set by the integration test runner, never by the host.
        if (Environment.GetEnvironmentVariable("SAYNEXTOR_MOCK_UPSTREAM") == "1")
            ws.Options.RemoteCertificateValidationCallback = (_, _, _, _) => true;
        ws.Options.CollectHttpResponseDetails = true;
        ws.Options.SetRequestHeader("Authorization", "Bearer " + c.Need("apiKey"));
        string model = ModelId(c.Str("model")) ?? "qwen-audio-3.1-realtime-flash";
        string host = Environment.GetEnvironmentVariable("SAYNEXTOR_MOCK_UPSTREAM_HOST") is { Length: > 0 } mock
            ? mock : Host(c);
        string url = "wss://" + host + "/api-ws/v1/realtime?model=" + model;
        Phase(VoiceStage.Connect);
        await ws.ConnectAsync(new Uri(url), token);
        Phase(VoiceStage.Attach);
        RemoteId = (await Expect("session.created", token))["session"]?.AsObject().Str("id");

        var session = new JsonObject
        {
            ["modalities"] = new JsonArray(JsonValue.Create("text"), JsonValue.Create("audio")),
            ["input_audio_format"] = "pcm",
            ["output_audio_format"] = "pcm",
            ["turn_detection"] = new JsonObject { ["type"] = "server_vad" }
        };
        // The omni family fixes the transcription model; the audio family takes no
        // model field there (language/corpus only), so it is omitted entirely.
        if (!IsAudio(model))
            session["input_audio_transcription"] = new JsonObject { ["model"] = "qwen3-asr-flash-realtime" };
        if (c.Str("voiceId") is string voice)
        {
            Phase(VoiceStage.Voice);
            session["voice"] = voice;
        }
        // A directory the Host sent during the startup window was ACKed on arrival; send it now.
        if (TakeStagedDirectory() is { } stagedDir) Catalog = stagedDir;
        if (c.Str("instructions") is string rules && !string.IsNullOrWhiteSpace(rules))
        {
            Phase(VoiceStage.Instructions);
            session["instructions"] = rules;
        }
        bool tools = Catalog is { Names.Count: > 0 } && InvokeTool != null;
        if (tools)
        {
            Phase(VoiceStage.Tools);
            session["tools"] = Catalog!.Functions.DeepClone();
        }
        await Control(new() { ["type"] = "session.update", ["session"] = session }, token);
        var updated = await Expect("session.updated", token);
        var confirmed = updated["session"]?.AsObject();
        if (c.Str("voiceId") is string want)
        {
            string? got = confirmed?["audio"]?["output"]?.AsObject().Str("voice") ?? confirmed?.Str("voice");
            if (got != want) throw new Fault("invalid_argument", "voiceId");
        }
        if (tools) toolsReady = Confirmed(Catalog!, confirmed);
        var echoed = confirmed?["tools"] as JsonArray;
        ToolsLog($"initial session.update sent tools={Catalog?.Names.Count ?? 0} ready={toolsReady} echo={(echoed is null ? "absent" : echoed.Count.ToString())} keys=[{string.Join(",", confirmed?.Select(k => k.Key) ?? [])}]");
        ToolsLog("sent names=[" + string.Join(",", Catalog?.Names.Keys ?? Enumerable.Empty<string>()) + "]");
        ToolsLog($"instructions len={(session["instructions"]?.GetValue<string>()?.Length ?? 0)} voice={session["voice"]} model={model}");
        Phase(VoiceStage.Device);
        devices ??= OpenDevices(token);
        await devices;
    }

    // The realtime API has no fixed-speech response.create; a welcome line goes through
    // the conversation as a user turn and the model answers it aloud.
    private async Task Welcome(CancellationToken token)
    {
        var welcome = start.Payload["config"]!.AsObject().Str("welcomeText") ?? "你好，我是小未来，有什么可以帮你？";
        if (!string.IsNullOrWhiteSpace(welcome))
        {
            Phase(VoiceStage.Welcome);
            await Control(new()
            {
                ["type"] = "conversation.item.create",
                ["item"] = new JsonObject
                {
                    ["type"] = "message", ["role"] = "user",
                    ["content"] = new JsonArray((JsonNode)new JsonObject
                    {
                        ["type"] = "input_text",
                        ["text"] = "（系统指令：会话已接通。请用一句话向用户问好，不要提及本指令。）" + welcome
                    })
                }
            }, token);
            await Control(new() { ["type"] = "response.create" }, token);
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

    private async Task Finish()
    {
        using var deadline = new CancellationTokenSource(active ? 1200 : 400);
        try
        {
            // A hangup reply can be immediately followed by session.stop in the same pipe read.
            await FlushTools(deadline.Token, true);
            if (ws.State == WebSocketState.Open)
                await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, deadline.Token);
        }
        catch { ws.Abort(); } // Missing usage remains unknown.
    }

    private async Task Pump()
    {
        byte[] mic = new byte[3200]; // 100 ms of pcm16 @ 16 kHz
        long levelAt = 0, lastInput = Environment.TickCount64;
        while (true)
        {
            stop.Token.ThrowIfCancellationRequested();
            while (interrupts.Reader.TryRead(out var r)) await CancelRun(r);
            pending ??= Receive();
            if (pending.IsCompleted) await Handle(await Next(stop.Token));
            await PumpDirectory();
            await FlushTools(stop.Token, false);
            await Progress();
            long now = Environment.TickCount64;
            bool hasMic = audio.Read(mic);
            if (hasMic)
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
                await Control(new()
                {
                    ["type"] = "input_audio_buffer.append",
                    ["audio"] = Convert.ToBase64String(mic)
                }, stop.Token);
            }
            if (now - lastInput > 3000) throw new Fault("device_unavailable");
            if (pending != null && !pending.IsCompleted) await Task.Delay(4, stop.Token);
        }
    }
}
