using SherpaOnnx;

namespace Netor.Saynextor.Providers.Local;

// 流式 zipformer 转导器：480 ms 中英带标点 int8，端点由 VAD 判定，识别器侧关闭端点。
internal sealed class Stt : IDisposable
{
    private const int Rate = 16000;
    // 480 ms 流式模型按 2 线程即可跟上实时节拍；跟随 ProcessorCount 会在空闲聆听时占满整机。
    private const int Threads = 2;
    private readonly OnlineRecognizer recognizer;
    private OnlineStream stream;

    public Stt(string directory)
    {
        string Model(string name)
        {
            var path = Path.Combine(directory, name);
            if (!File.Exists(path) || new FileInfo(path).Length == 0) throw new Fault("audio_backend_unavailable");
            return path;
        }
        var config = new OnlineRecognizerConfig
        {
            FeatConfig = new FeatureConfig { SampleRate = Rate, FeatureDim = 80 },
            ModelConfig = new OnlineModelConfig
            {
                Transducer = new OnlineTransducerModelConfig
                {
                    Encoder = Model("encoder.int8.onnx"),
                    Decoder = Model("decoder.onnx"),
                    Joiner = Model("joiner.int8.onnx")
                },
                Tokens = Model("tokens.txt"),
                NumThreads = Threads,
                Provider = "cpu"
            },
            DecodingMethod = "greedy_search",
            MaxActivePaths = 4,
            EnableEndpoint = 0
        };
        recognizer = new OnlineRecognizer(config);
        stream = recognizer.CreateStream();
    }

    public void Accept(ReadOnlySpan<float> samples)
    {
        stream.AcceptWaveform(Rate, samples.ToArray());
        while (recognizer.IsReady(stream)) recognizer.Decode(stream);
    }

    public string Text => recognizer.GetResult(stream).Text;

    public void Reset()
    {
        stream.Dispose();
        stream = recognizer.CreateStream();
    }

    public void Dispose()
    {
        stream.Dispose();
        recognizer.Dispose();
    }
}
