using System.Buffers.Binary;
using Netor.Saynextor.Providers.Local.Runtime;

namespace Netor.Saynextor.Providers.Local;

// 单个语音会话：半双工采集 → VAD → 流式 STT → Runtime Run → 晓晓 TTS → SDL2 播放。
internal sealed class Live(Request start, Action<string, string?, JsonObject> publish)
{
    private const int FrameBytes = 640;          // 20 ms @16 kHz S16LE
    private const int FrameSamples = FrameBytes / 2;
    private const long InputStallMs = 3000;
    private const long PartialMs = 150;
    private const long LevelMs = 60;
    private const int WarmTimeoutSeconds = 15;

    private readonly Settings settings = Settings.Parse(start.Payload["config"]!.AsObject());
    private readonly CancellationTokenSource stop = new();
    private readonly Channel<Request> interrupts = Channel.CreateBounded<Request>(8);
    private readonly Audio audio = new();
    private readonly PlaybackMeter meter = new();
    private Stt? stt;
    private Vad? vad;
    private Task<LlmRuntime>? warm;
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
            string exe = LlmRuntime.Locate() ?? throw new Fault("unsupported_capability");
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
            warm = Task.Run(() => LlmRuntime.StartAsync(exe, settings, stop.Token));
            active = true;
            start.Reply(new() { ["state"] = "listening" });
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
        if (warm != null)
        {
            try
            {
                var rt = await warm.WaitAsync(TimeSpan.FromSeconds(6));
                await rt.DisposeAsync();
            }
            catch (Exception) { }
        }
        try { stt?.Dispose(); } catch { }
        try { vad?.Dispose(); } catch { }
        stt = null; vad = null; warm = null;
        released = true;
    }

    private async Task Listen()
    {
        byte[] mic = new byte[FrameBytes];
        float[] samples = new float[FrameSamples];
        while (true)
        {
            stop.Token.ThrowIfCancellationRequested();
            string? final = await Capture(mic, samples);
            if (closed) return;
            if (final == null) continue;
            Event("caption.changed", new() { ["segmentId"] = "user:input", ["text"] = final, ["final"] = true });
            await Turn(final);
            if (closed) return;
        }
    }

    // 采集到端点为止；返回最终文本，空则返回 null。
    private async Task<string?> Capture(byte[] mic, float[] samples)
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
                    Event("caption.changed", new() { ["segmentId"] = "user:input", ["text"] = text, ["final"] = false });
                }
            }
            if (!vad.TakeEnded()) continue;
            string result = stt.Text.Trim();
            if (result.Length == 0) continue;
            return result;
        }
    }

    private async Task Turn(string text)
    {
        audio.PauseInput(true);
        using var turnCts = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        using var watchCts = CancellationTokenSource.CreateLinkedTokenSource(stop.Token, turnCts.Token);
        var token = turnCts.Token;
        string spoken = "";
        string segment = "";
        string? run = null;
        var splitter = new SentenceSplitter();
        Speech? speech = null;
        var interrupted = new TaskCompletionSource<Request>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            LlmRuntime rt;
            try { rt = await warm!.WaitAsync(TimeSpan.FromSeconds(WarmTimeoutSeconds), token); }
            catch (TimeoutException) { throw new Fault("timeout"); }
            catch (OperationCanceledException) { throw; }
            catch (Exception) { throw new Fault("internal_error"); }

            string current = run = await rt.StartTurnAsync(text, token);
            runId = current;
            segment = "assistant:" + current;
            State("thinking");

            speech = new Speech(audio, meter, settings.Rate, () =>
            {
                if (!speaking) { speaking = true; State("speaking"); }
            }, ReportOutput);
            var speechTask = speech.Run(token);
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
                        _ = rt.CancelAsync(current, CancellationToken.None);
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

            try
            {
                await rt.ReadAsync(current, delta =>
                {
                    spoken += delta;
                    foreach (var sentence in splitter.Push(delta)) OnSentence(sentence);
                }, token);
                if (splitter.Flush() is { Length: > 0 } rest) OnSentence(rest);
                speech.Complete();
                await speechTask;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                // 打断或停止：丢弃待播与残余采集，直接收尾。
                speech.Abort();
                try { await speechTask; } catch (Exception) { }
            }
            catch (Fault fault) when (speech.Started && fault.Message is "network_error" or "timeout")
            {
                // 已开始播报后合成失败：不重试，丢弃本轮剩余播报，收尾字幕并回 listening。
                speech.Abort();
                try { await speechTask; } catch (Exception) { }
            }
            watchCts.Cancel();
            try { await watcher; } catch (Exception) { }
        }
        catch (Fault fault) when (fault.Message is not "cancelled")
        {
            throw;
        }
        finally
        {
            audio.Clear();
            ReportOutput(meter.Reset());
            if (segment.Length > 0 && spoken.Length > 0)
                Event("caption.changed", new() { ["segmentId"] = segment, ["text"] = spoken, ["final"] = true });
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

        public async Task Run(CancellationToken token)
        {
            var producer = Task.Run(async () =>
            {
                try
                {
                    await foreach (var sentence in sentences.Reader.ReadAllAsync(token))
                    {
                        token.ThrowIfCancellationRequested();
                        var decoder = new Mp3Decoder();
                        await decoders.Writer.WriteAsync(decoder, token);
                        try { await Tts.SynthesizeAsync(sentence, rate, decoder, token); }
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
                try { await producer; } catch (Exception) { }
            }
            if (!token.IsCancellationRequested) await Drain(token);
        }

        private async Task Drain(CancellationToken token)
        {
            long idleSince = Environment.TickCount64;
            while (audio.Remaining > 0)
            {
                token.ThrowIfCancellationRequested();
                onLevel(meter.Poll(audio.Remaining, Environment.TickCount64));
                if (Environment.TickCount64 - idleSince > 30000) break;
                await Task.Delay(15, token);
            }
            onLevel(meter.Reset());
        }
    }
}
