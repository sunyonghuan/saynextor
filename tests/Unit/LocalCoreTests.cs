using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Netor.Saynextor.Providers.Local;
using Netor.Saynextor.Providers.Local.Online;

internal static class LocalCoreTests
{
    public static void Run()
    {
        Settings();
        Splitter();
        AudioFormat();
        DecodeTone().GetAwaiter().GetResult();
        Resampler();
        Meter();
        Models();
        Token();
        Console.WriteLine("8 local core groups passed");
    }

    // Synthetic 1 kHz, 240 ms, MPEG-2 mono at 48 kbps without Xing (12 frames including padding).
    private static async Task DecodeTone()
    {
        var data = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "tone-24k.mp3"));
        using var decoder = new Mp3Decoder();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var samples = new List<short>();
        foreach (var part in data.Chunk(97))
        {
            decoder.Feed(part);
            await Task.Yield();
        }
        decoder.Finish();
        await foreach (var chunk in decoder.ReadAllAsync(timeout.Token)) samples.AddRange(chunk);
        Check(samples.Count == 12 * 576, $"decoded sample count {samples.Count}");
        // Ignore encoder delay and padding. Measure energy in the expected frequency bin.
        double sin = 0, cos = 0, energy = 0;
        const int length = 3600;
        for (int i = 0; i < length; i++)
        {
            double v = samples[1800 + i], phase = 2 * Math.PI * i / 24;
            sin += v * Math.Sin(phase);
            cos += v * Math.Cos(phase);
            energy += v * v;
        }
        Check(Math.Sqrt(energy / length) is > 2200 and < 3300, "decoded tone amplitude");
        Check(2 * (sin * sin + cos * cos) / (length * energy) > 0.99, "decoded tone purity");
    }

    private static void AudioFormat()
    {
        Check(Audio.MatchesPcm(Mp3Decoder.Rate, 24000, 0x8010, 1), "24 kHz mono S16LE output");
        Check(Audio.MatchesPcm(16000, 16000, 0x8010, 1), "16 kHz mono S16LE input");
        Check(!Audio.MatchesPcm(24000, 24000, 0x8120, 1), "reject Float32 for PCM16 queue");
        Check(!Audio.MatchesPcm(24000, 48000, 0x8010, 1), "reject changed sample rate");
        Check(!Audio.MatchesPcm(24000, 24000, 0x8010, 2), "reject stereo");
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception("FAILED: " + message);
    }

    private static JsonObject Config(params (string Key, string Value)[] pairs)
    {
        var o = new JsonObject();
        foreach (var (key, value) in pairs) o[key] = value;
        return o;
    }

    private static void Settings()
    {
        // 空配置：协议默认 deepseek，地址/模型/sttModel/语速按默认，指令回落到共享默认。
        var defaults = Netor.Saynextor.Providers.Local.Settings.Parse(new JsonObject());
        Check(defaults.Protocol == "deepseek", "default protocol");
        Check(defaults.BaseUrl == "https://api.deepseek.com", "default base url");
        Check(defaults.Model == "deepseek-chat", "default model");
        Check(defaults.SttModel == Netor.Saynextor.Providers.Local.Settings.DefaultSttModel, "default stt model");
        Check(defaults.TtsRate == 0, "default tts rate");
        Check(defaults.Instructions == Netor.Saynextor.Providers.Local.Settings.FallbackInstructions, "fallback instructions");
        Check(defaults.WelcomeText == "", "default welcome");
        Check(defaults.WorkerProtocol == "DeepSeek", "deepseek maps to Worker protocol");
        Check(defaults.Rate == "+0%", "default rate text");

        var openai = Netor.Saynextor.Providers.Local.Settings.Parse(Config(("llmProtocol", "openai")));
        Check(openai.BaseUrl == "https://api.openai.com/v1", "openai default base url");
        Check(openai.WorkerProtocol == "OpenAI", "openai maps to Worker protocol");

        var custom = Netor.Saynextor.Providers.Local.Settings.Parse(Config(
            ("llmProtocol", "openai"), ("llmBaseUrl", "http://127.0.0.1:11434/v1"), ("llmModel", "qwen3"),
            ("sttModel", "other-model"), ("ttsRate", "20"), ("instructions", "rule"), ("welcomeText", "hi")));
        Check(custom.BaseUrl == "http://127.0.0.1:11434/v1" && custom.Model == "qwen3", "custom url/model");
        Check(custom.SttModel == "other-model", "custom stt model");
        Check(custom.TtsRate == 20 && custom.Rate == "+20%", "positive rate");
        Check(custom.Instructions == "rule" && custom.WelcomeText == "hi", "custom instructions/welcome");
        var slow = Netor.Saynextor.Providers.Local.Settings.Parse(Config(("ttsRate", "-35")));
        Check(slow.Rate == "-35%", "negative rate");
        var blank = Netor.Saynextor.Providers.Local.Settings.Parse(Config(("instructions", "   ")));
        Check(blank.Instructions == Netor.Saynextor.Providers.Local.Settings.FallbackInstructions, "blank instructions fallback");
    }

    private static void Splitter()
    {
        var splitter = new SentenceSplitter();
        Check(splitter.Push("你好").Count == 0, "no terminator yet");
        var list = splitter.Push("，世界。今天天气");
        Check(list.Count == 1 && list[0] == "你好，世界。", "first sentence");
        list = splitter.Push("不错！Really?yes;line\nnext");
        Check(list.SequenceEqual(new[] { "今天天气不错！", "Really?", "yes;", "line" }), "multiple terminators");
        Check(splitter.Flush() == "next", "flush rest");
        Check(splitter.Flush() == "", "flush empty");
        var empty = new SentenceSplitter();
        Check(empty.Push("。").Count == 0, "punctuation only dropped");
        Check(empty.Flush() == "", "nothing to flush");
    }

    private static void Resampler()
    {
        var input = new short[4800];
        for (int i = 0; i < input.Length; i++) input[i] = (short)(Math.Sin(i * 0.05) * 8000);

        // 24k -> 48k 输出样本数翻倍。
        var up = new Resampler(24000, 48000);
        var output = new short[20000];
        int n = up.Convert(input, output);
        Check(Math.Abs(n - 9600) <= 2, $"upsample count {n}");
        Check(output[0] == input[0], "first sample kept");

        // 同采样率直通。
        var same = new Resampler(24000, 24000);
        var passthrough = new short[100];
        int m = same.Convert(input.AsSpan(0, 100), passthrough);
        Check(m == 100 && passthrough.SequenceEqual(input.Take(100)), "passthrough");

        // 整段与分块转换的样本总数必须一致（分块不丢样本）。
        var whole = new Resampler(24000, 44100);
        var big = new short[input.Length * 2];
        int w = whole.Convert(input, big);
        var chunked = new Resampler(24000, 44100);
        var collected = new List<short>();
        var small = new short[4096];
        for (int offset = 0; offset < input.Length; offset += 576)
        {
            int len = Math.Min(576, input.Length - offset);
            int got = chunked.Convert(input.AsSpan(offset, len), small);
            for (int i = 0; i < got; i++) collected.Add(small[i]);
        }
        Check(Math.Abs(w - collected.Count) <= 4, $"chunked count {collected.Count} vs {w}");
        Check(w > 0 && Math.Abs(w - 8820) <= 8, $"44.1k total {w}");
        Check(collected.Zip(collected.Skip(1)).All(p => Math.Abs(p.First - p.Second) < 6000), "no jumps");

        // 输出缓冲不够时剩余样本留在内部缓冲，后续空输入调用继续输出，总数不丢。
        var narrow = new Resampler(24000, 48000);
        var tiny = new short[10];
        var feed = new short[100];
        for (int i = 0; i < feed.Length; i++) feed[i] = (short)(i * 10);
        int total = 0;
        short[] pending = feed;
        while (total < 400)
        {
            int got = narrow.Convert(pending, tiny);
            pending = [];
            if (got == 0) break;
            total += got;
        }
        Check(Math.Abs(total - 200) <= 2, $"narrow buffer kept samples {total}");
    }

    private static void Meter()
    {
        var meter = new PlaybackMeter();
        var pcm = new byte[8];
        BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(0, 2), 16384);
        BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(2, 2), -32768);
        BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(4, 2), 100);
        BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(6, 2), -200);
        meter.QueuePcm(pcm, pcm.Length);
        // 尚未消费：不产生电平。
        Check(meter.Poll(8, 0) == null, "nothing consumed yet");
        // 消费前 4 字节：峰值 1.0。
        double? first = meter.Poll(4, 0);
        Check(first == 1.0, $"peak 1.0 got {first}");
        // 50ms 节流：同窗口内不重复上报。
        Check(meter.Poll(2, 30) == null, "throttled within 50ms");
        // 下一窗口消费剩余， draining 归零。
        double? second = meter.Poll(0, 60);
        Check(second == 0, $"drained resets to 0 got {second}");
        Check(meter.Poll(0, 200) == null, "second reset is silent");
        // 非法 remaining 必须拒绝。
        bool threw = false;
        try { meter.Poll(64, 0); } catch (InvalidDataException) { threw = true; }
        Check(threw, "remaining > pending rejected");
        // 重置时无输出则保持静默。
        var idle = new PlaybackMeter();
        Check(idle.Reset() == null, "idle reset silent");
        // 非整块排队时复制字节，长度必须一致。
        var partial = new PlaybackMeter();
        partial.QueuePcm([1, 2, 3, 4], 2);
        Check(partial.Poll(2, 0) == null, "consumed nothing yet");
    }

    private static string Sha(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    private static void Models()
    {
        var root = Directory.CreateTempSubdirectory("local-models-");
        try
        {
            void Write(string directory, string name, byte[] content, string? sha = null, long? size = null)
            {
                Directory.CreateDirectory(directory);
                File.WriteAllBytes(Path.Combine(directory, name), content);
                var manifest = new JsonObject
                {
                    ["files"] = new JsonArray(new JsonObject
                    {
                        ["path"] = name,
                        ["size"] = size ?? content.Length,
                        ["sha256"] = sha ?? Sha(content)
                    })
                };
                File.WriteAllText(Path.Combine(directory, "manifest.json"), manifest.ToJsonString());
            }

            string ok = Path.Combine(root.FullName, "ok");
            byte[] data = [1, 2, 3, 4];
            Write(ok, "w.onnx", data);
            Netor.Saynextor.Providers.Local.Models.VerifyDirectory(ok, true);
            Netor.Saynextor.Providers.Local.Models.VerifyDirectory(ok, false);

            string badHash = Path.Combine(root.FullName, "badhash");
            Write(badHash, "w.onnx", data, sha: new string('0', 64));
            Fault(badHash, true);

            string badSize = Path.Combine(root.FullName, "badsize");
            Write(badSize, "w.onnx", data, size: 9);
            Fault(badSize, false);

            string missing = Path.Combine(root.FullName, "missing");
            Write(missing, "w.onnx", data);
            File.Delete(Path.Combine(missing, "w.onnx"));
            Fault(missing, false);

            string traversal = Path.Combine(root.FullName, "traversal");
            Directory.CreateDirectory(traversal);
            File.WriteAllBytes(Path.Combine(root.FullName, "escape.onnx"), data);
            var evil = new JsonObject
            {
                ["files"] = new JsonArray(new JsonObject
                {
                    ["path"] = "../escape.onnx", ["size"] = data.Length, ["sha256"] = Sha(data)
                })
            };
            File.WriteAllText(Path.Combine(traversal, "manifest.json"), evil.ToJsonString());
            Fault(traversal, false);

            string noManifest = Path.Combine(root.FullName, "nomanifest");
            Directory.CreateDirectory(noManifest);
            Fault(noManifest, false);

            Console.WriteLine("model manifest checks passed");
        }
        finally { root.Delete(true); }

        static void Fault(string directory, bool hash)
        {
            try { Netor.Saynextor.Providers.Local.Models.VerifyDirectory(directory, hash); }
            catch (Fault f) when (f.Message == "audio_backend_unavailable") { return; }
            throw new Exception("bad model directory accepted: " + directory);
        }
    }

    private static void Token()
    {
        Check(EdgeTokenCheck.Verify(), "DRM token vectors");
        Console.WriteLine("token vectors passed");
    }
}
