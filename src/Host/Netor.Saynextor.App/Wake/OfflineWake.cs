using Netor.Saynextor.Core;
using SherpaOnnx;

namespace Netor.Saynextor.App;

internal static class OfflineWake
{
    public static readonly string DirectoryPath = Path.Combine(AppContext.BaseDirectory, "models", "kws-model");

    static KeywordSpotter Load(string[] words)
    {
        string Model(string name)
        {
            var path = Path.Combine(DirectoryPath, name);
            if (new FileInfo(path).Length == 0) throw new IOException();
            return path;
        }
        var lines = WakeList.Compile(DirectoryPath, words);
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(file, lines);
            var config = new KeywordSpotterConfig
            {
                MaxActivePaths = 4, NumTrailingBlanks = 1, KeywordsScore = 1,
                KeywordsThreshold = .12f, KeywordsFile = file
            };
            var model = config.ModelConfig;
            var t = model.Transducer;
            t.Encoder = Model("encoder-epoch-13-avg-2-chunk-16-left-64.int8.onnx");
            t.Decoder = Model("decoder-epoch-13-avg-2-chunk-16-left-64.onnx");
            t.Joiner = Model("joiner-epoch-13-avg-2-chunk-16-left-64.int8.onnx");
            model.Transducer = t;
            model.Tokens = Model("tokens.txt");
            model.Provider = "cpu";
            model.NumThreads = 2;
            config.ModelConfig = model;
            return new KeywordSpotter(config);
        }
        finally { try { File.Delete(file); } catch (IOException) { } }
    }

    // One worker owns all native objects. Completion includes closing the input.
    public static string? Listen(string[] words, bool test, Action<int> progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var spotter = Load(words);
        using var stream = spotter.CreateStream();
        using var mic = new WakeInput();
        token.ThrowIfCancellationRequested();
        mic.Open();
        var samples = new float[512];
        long start = Environment.TickCount64, last = start;
        int previous = -1;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            long now = Environment.TickCount64;
            int left = test ? 8 - (int)((now - start) / 1000) : 0;
            if (test && left <= 0) return null;
            if (left != previous) progress(previous = left);
            if (now - last > 2000) throw new IOException();
            if (!mic.Read(samples)) { token.WaitHandle.WaitOne(10); continue; }
            last = now;
            stream.AcceptWaveform(16000, samples);
            while (spotter.IsReady(stream))
            {
                token.ThrowIfCancellationRequested();
                spotter.Decode(stream);
                string? hit = spotter.GetResult(stream).Keyword;
                if (!string.IsNullOrWhiteSpace(hit)) return hit[(hit.LastIndexOf('@') + 1)..].Trim();
            }
        }
    }
}
