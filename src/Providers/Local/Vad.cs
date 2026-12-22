using SherpaOnnx;

namespace Netor.Saynextor.Providers.Local;

// silero-vad v5：句首/句尾判定。窗口固定 512 样本（16 kHz）。
// 端点由本类的静音计数判定，不依赖 detector 的内部缓冲语义。
internal sealed class Vad : IDisposable
{
    public const int Rate = 16000;
    public const int Window = 512;
    private const int SilenceWindows = 19;   // 19 × 32 ms ≈ 608 ms
    private const int SpeechWindows = 8;     // 8 × 32 ms ≈ 256 ms

    private readonly float[] window = new float[Window];
    private int filled, silence, voiced;
    private bool inSpeech;
    private readonly VoiceActivityDetector detector;

    public Vad(string model)
    {
        if (!File.Exists(model) || new FileInfo(model).Length == 0) throw new Fault("audio_backend_unavailable");
        var config = new VadModelConfig
        {
            SileroVad = new SileroVadModelConfig
            {
                Model = model,
                Threshold = 0.5f,
                MinSilenceDuration = 0.6f,
                MinSpeechDuration = 0.25f,
                WindowSize = Window,
                MaxSpeechDuration = 20f
            },
            SampleRate = Rate,
            NumThreads = 1,
            Provider = "cpu"
        };
        detector = new VoiceActivityDetector(config, 60f);
    }

    public bool InSpeech => inSpeech;
    public bool Ended { get; private set; }

    // 推入 16 kHz 样本；返回本次是否刚好形成一整窗。
    public bool Accept(ReadOnlySpan<float> samples)
    {
        bool windowed = false;
        int index = 0;
        while (index < samples.Length)
        {
            int take = Math.Min(Window - filled, samples.Length - index);
            samples.Slice(index, take).CopyTo(window.AsSpan(filled));
            filled += take;
            index += take;
            if (filled < Window) continue;
            detector.AcceptWaveform(window);
            filled = 0;
            windowed = true;
            Evaluate();
        }
        return windowed;
    }

    private void Evaluate()
    {
        bool speech = detector.IsSpeechDetected();
        if (speech)
        {
            voiced++;
            silence = 0;
            if (!inSpeech && voiced >= SpeechWindows || inSpeech) inSpeech = true;
        }
        else
        {
            voiced = 0;
            if (!inSpeech) return;
            silence++;
            if (silence >= SilenceWindows)
            {
                inSpeech = false;
                silence = 0;
                Ended = true;
            }
        }
    }

    public bool TakeEnded()
    {
        bool value = Ended;
        Ended = false;
        return value;
    }

    public void Reset()
    {
        filled = silence = voiced = 0;
        inSpeech = false;
        Ended = false;
        detector.Reset();
    }

    public void Dispose() => detector.Dispose();
}
