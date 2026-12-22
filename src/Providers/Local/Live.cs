using System.Buffers.Binary;
using Netor.Saynextor.Providers.Local.Runtime;

namespace Netor.Saynextor.Providers.Local;

// 单个语音会话：半双工采集 → VAD → 流式 STT → Worker IPC → 晓晓 TTS → SDL2 播放。
internal sealed class Live(Request start, Action<string, string?, JsonObject> publish, HostTools tools)
{
    private const int FrameBytes = 640;          // 20 ms @16 kHz S16LE
    private const int FrameSamples = FrameBytes / 2;
    private const long InputStallMs = 3000;
    private const long PartialMs = 150;
    private const long LevelMs = 60;

    private readonly Settings settings = Settings.Parse(start.Payload["config"]!.AsObject());
    private readonly CancellationTokenSource stop = new();
    private readonly Channel<Request> interrupts = Channel.CreateBounded<Request>(8);
    private readonly Audio audio = new();
    private readonly PlaybackMeter meter = new();
    private Stt? stt;
    private Vad? vad;
    private WorkerClient? worker;
    private Conversation? conversation;
    private string? runId;
    private bool speaking, released, active, closed;

    public string Id => start.Sid!;
    public Task Completion { get; private set; } = Task.CompletedTask;
    public bool Released => released;

    public void Begin() => Completion = Task.Run(Run);

    public void Stop()
    {
        closed = true;
        stop.Cancel();
    }

    public void Interrupt(Request r)
    {
        if (!interrupts.Writer.TryWrite(r)) r.Reply(error: new Fault("invalid_state"));
    }

    private void Event(string name, JsonObject body) => publish(name, Id, body);

    private void State(string state)
    {
        JsonObject body = new() { ["state"] = state };
        if (state != "listening" && runId != null) body["responseId"] = runId;
        Event("session.state", body);
    }

    private void ReportOutput(double? level)
    {
        if (level.HasValue) Event("audio.output.level", new() { ["level"] = level.Value });
    }

    private Fault Failure(Exception ex) => stop.IsCancellationRequested ? new Fault("cancelled") :
        !active && start.Deadline.IsCancellationRequested ? start.Expired :
        ex as Fault ?? new Fault("internal_error");

    private async Task Run()
    {
        Fault? error = null;
        using var init = CancellationTokenSource.CreateLinkedTokenSource(stop.Token, start.Deadline.Token);
        init.CancelAfter(29000);
        try
        {
            worker = await WorkerClient.OpenAsync(settings, init.Token);
            conversation = new Conversation(worker, settings, tools);
            try
            {
                await Task.Run(() =>
                {
                    init.Token.ThrowIfCancellationRequested();
                    // 先加载 ONNX Runtime 的识别器与 VAD，再初始化 SDL 音频子系统：
                    // 反过来（SDL 先初始化）时 OnlineRecognizer 构造会崩进程（实测 0xC0000374）。
                    // 先按 manifest.json 核对模型目录完整性与哈希，再加载 ONNX Runtime 模型。
                    Models.VerifyStt(settings.SttModel, true);
                    Models.VerifyVad(true);
                    stt = new Stt(Models.SttDirectory(settings.SttModel));
                    vad = new Vad(Models.VadFile());
                    audio.Start();
                }, init.Token);
            }
            catch (Exception ex) when (ex is not Fault and not OperationCanceledException)
            {
                throw new Fault("audio_backend_unavailable");
            }
            active = true;
            start.Reply(new() { ["state"] = "listening" });
            if (!string.IsNullOrWhiteSpace(settings.WelcomeText))
                await Turn(settings.WelcomeText, welcome: true);
            await Listen();
        }
        catch (Exception ex)
        {
            error = Failure(ex);
        }
        finally
        {
            await Cleanup();
            if (!active) start.Reply(error: error ?? new Fault("internal_error"));
            else if (!closed && error != null)
                Event("session.ended", new() { ["reason"] = error.Message, ["released"] = released });
        }
    }

    private async Task Cleanup()
    {
        interrupts.Writer.TryComplete();
        while (interrupts.Reader.TryRead(out var pending)) pending.Reply(error: new Fault("stale_session"));
        ReportOutput(meter.Reset());
        try { audio.Dispose(); } catch { }
        bool stopped = true;
        if (worker != null)
        {
            try { await worker.DisposeAsync(); } catch { stopped = false; }
        }
        try { stt?.Dispose(); } catch { }
        try { vad?.Dispose(); } catch { }
        stt = null; vad = null; worker = null; conversation = null;
        released = stopped;
    }

    private async Task Listen()
    {
        long inputNumber = 0;
        byte[] mic = new byte[FrameBytes];
        float[] samples = new float[FrameSamples];
        while (true)
        {
            stop.Token.ThrowIfCancellationRequested();
            string segment = $"user:{++inputNumber}";
            string? final = await Capture(mic, samples, segment);
            if (closed) return;
            if (final == null) continue;
            Event("caption.changed", new() { ["segmentId"] = segment, ["text"] = final, ["final"] = true });
            await Turn(final);
            if (closed) return;
        }
    }

    // 采集到端点为止；返回最终文本，空则返回 null。
    private async Task<string?> Capture(byte[] mic, float[] samples, string segment)
    {
        long levelAt = 0, partialAt = 0, lastInput = Environment.TickCount64;
        string partial = "";
        int levelPeak = 0;
        vad!.Reset();
        stt!.Reset();
        while (true)
        {
            stop.Token.ThrowIfCancellationRequested();
            while (interrupts.Reader.TryRead(out var r)) r.Reply(error: new Fault("invalid_state"));
            long now = Environment.TickCount64;
            if (!audio.Read(mic))
            {
                if (now - lastInput > InputStallMs) throw new Fault("device_unavailable");
                await Task.Delay(5, stop.Token);
                continue;
            }
            lastInput = now;
            for (int i = 0, j = 0; i < FrameBytes; i += 2, j++)
            {
                short value = BinaryPrimitives.ReadInt16LittleEndian(mic.AsSpan(i, 2));
                samples[j] = value / 32768f;
                int magnitude = Math.Abs((int)value);
                if (magnitude > levelPeak) levelPeak = magnitude;
            }
            if (now >= levelAt)
            {
                Event("audio.level", new() { ["level"] = levelPeak / 32768d });
                levelPeak = 0;
                levelAt = now + LevelMs;
            }
            vad.Accept(samples);
            stt.Accept(samples);
            if (vad.InSpeech && now >= partialAt)
            {
                partialAt = now + PartialMs;
                string text = stt.Text.Trim();
                if (text.Length > 0 && text != partial)
                {
                    partial = text;
                    Event("caption.changed", new() { ["segmentId"] = segment, ["text"] = text, ["final"] = false });
                }
            }
            if (!vad.TakeEnded()) continue;
            string result = stt.Text.Trim();
            if (result.Length == 0) continue;
            return result;
        }
    }

    private async Task Turn(string text, bool welcome = false)
    {
        audio.PauseInput(true);
        using var turnCts = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        using var watchCts = CancellationTokenSource.CreateLinkedTokenSource(stop.Token, turnCts.Token);
        var token = turnCts.Token;
        string spoken = "";
        string segment = "";
        var splitter = new SentenceSplitter();

        var interrupted = new TaskCompletionSource<Request>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await using var first = welcome ? null : new Tts.FirstConnection(token);
            string current = (welcome ? "welcome-" : "") + Guid.NewGuid().ToString("N");
            runId = current;
            segment = "assistant:" + current;
            State("thinking");

            var speech = new Speech(audio, meter, settings.Rate, () =>
            {
                if (!speaking) { speaking = true; State("speaking"); }
            }, ReportOutput);
            var speechTask = speech.Run(token, first);
            var watcher = Task.Run(async () =>
            {
                try
                {
                    await foreach (var r in interrupts.Reader.ReadAllAsync(watchCts.Token))
                    {
                        if (r.Payload.Str("responseId") != current)
                        {
                            r.Reply(error: new Fault("invalid_state"));
                            continue;
                        }
                        interrupted.TrySetResult(r);
                        turnCts.Cancel();
                        return;
                    }
                }
                catch (Exception) { }
            });

            void OnSentence(string sentence)
            {
                speech.Add(sentence);
                Event("caption.changed", new() { ["segmentId"] = segment, ["text"] = spoken, ["final"] = false });
            }

            void Append(string delta)
            {
                spoken += delta;
                foreach (var sentence in splitter.Push(delta)) OnSentence(sentence);
            }

            try
            {
                if (welcome) Append(text);
                else await conversation!.ReplyAsync(text, Append, token);
                if (splitter.Flush() is { Length: > 0 } rest) OnSentence(rest);
                speech.Complete();
                await speechTask;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Fault fault) when ((welcome || speech.Started) && fault.Message is "network_error" or "timeout")
            {
                // A failed greeting must not prevent the user from speaking.
            }
            finally
            {
                // Never let an old producer or playback task write into a later turn.
                watchCts.Cancel();
                turnCts.Cancel();
                speech.Abort();
                try { await watcher; } catch (OperationCanceledException) { }
                try { await speechTask; } catch (Exception) { }
            }
        }
        finally
        {
            audio.Clear();
            ReportOutput(meter.Reset());
            if (segment.Length > 0 && spoken.Length > 0 && (!welcome || speaking))
                Event("caption.changed", new() { ["segmentId"] = segment, ["text"] = spoken, ["final"] = true });
            if (speaking && !stop.IsCancellationRequested) await Task.Delay(100);
            speaking = false;
            State("listening");
            runId = null;
            audio.PauseInput(false);
            stt?.Reset();
            vad?.Reset();
            if (interrupted.Task.IsCompletedSuccessfully)
                interrupted.Task.Result.Reply(new() { ["state"] = "listening" });
        }
    }

    // 逐句合成 + 播放；首块 PCM 入队时进入 speaking。
    private sealed class Speech(Audio audio, PlaybackMeter meter, string rate, Action onAudio, Action<double?> onLevel)
    {
        private readonly Channel<string> sentences = Channel.CreateUnbounded<string>();
        private readonly Channel<Mp3Decoder> decoders = Channel.CreateBounded<Mp3Decoder>(2);
        private volatile bool started;

        public bool Started => started;

        public void Add(string sentence) => sentences.Writer.TryWrite(sentence);
        public void Complete() => sentences.Writer.TryComplete();

        public void Abort()
        {
            sentences.Writer.TryComplete();
            while (sentences.Reader.TryRead(out _)) { }
            decoders.Writer.TryComplete();
        }

        public async Task Run(CancellationToken token, Tts.FirstConnection? first)
        {
            var producer = Task.Run(async () =>
            {
                try
                {
                    await foreach (var sentence in sentences.Reader.ReadAllAsync(token))
                    {
                        token.ThrowIfCancellationRequested();
                        var decoder = new Mp3Decoder();
                        try { await decoders.Writer.WriteAsync(decoder, token); }
                        catch { decoder.Dispose(); throw; }
                        try { await Tts.SynthesizeAsync(sentence, rate, decoder, token, first); }
                        catch (Exception)
                        {
                            decoder.Abort();
                            throw;
                        }
                    }
                    decoders.Writer.TryComplete();
                }
                catch (Exception ex) { decoders.Writer.TryComplete(ex); }
            }, token);

            var resampler = new Resampler(Mp3Decoder.Rate, audio.OutputRate);
            var output = new short[8192];
            try
            {
                await foreach (var decoder in decoders.Reader.ReadAllAsync(token))
                {
                    using (decoder)
                    {
                        await foreach (var chunk in decoder.ReadAllAsync(token))
                        {
                            token.ThrowIfCancellationRequested();
                            int m = resampler.Convert(chunk, output);
                            if (m <= 0) continue;
                            var pcm = new byte[m * 2];
                            Buffer.BlockCopy(output, 0, pcm, 0, pcm.Length);
                            audio.Play(pcm, 0, pcm.Length);
                            meter.QueuePcm(pcm, pcm.Length);
                            if (!started) { started = true; onAudio(); }
                            onLevel(meter.Poll(audio.Remaining, Environment.TickCount64));
                        }
                    }
                }
            }
            finally
            {
                decoders.Writer.TryComplete();
                try { await producer; } catch (Exception) { }
                while (decoders.Reader.TryRead(out var leftover)) leftover.Dispose();
            }
            if (!token.IsCancellationRequested) await Drain(token);
        }

        private async Task Drain(CancellationToken token)
        {
            long idleSince = Environment.TickCount64;
            uint previous = audio.Remaining;
            while (audio.Remaining is uint remaining && remaining > 0)
            {
                token.ThrowIfCancellationRequested();
                onLevel(meter.Poll(audio.Remaining, Environment.TickCount64));
                if (remaining < previous) idleSince = Environment.TickCount64;
                previous = remaining;
                if (Environment.TickCount64 - idleSince > 30000) throw new Fault("device_unavailable");
                await Task.Delay(15, token);
            }
            onLevel(meter.Reset());
        }
    }
}
