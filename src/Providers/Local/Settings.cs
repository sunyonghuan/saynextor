using System.Text;

namespace Netor.Saynextor.Providers.Local;

// session.start 与 provider.configure 共用的配置快照。字段名同 configSchema 名。
internal sealed record Settings(
    string Protocol,
    string BaseUrl,
    string ApiKey,
    string Model,
    string SttModel,
    int TtsRate,
    string Instructions,
    string WelcomeText)
{
    public const string DefaultSttModel =
        "sherpa-onnx-x-asr-480ms-streaming-zipformer-transducer-zh-en-punct-int8-2026-06-05";

    // 宿主共享提示词为空时，保证 Runtime 的 Agent.SystemPrompt 非空。
    public const string FallbackInstructions =
        "你叫小未来，是 Saynextor 桌面语音助理。回答要适合朗读：口语、简短，每次两三句；不要 Markdown、列表符号、代码块、表情符号。";

    public static Settings Parse(JsonObject config)
    {
        string protocol = config.Str("llmProtocol") is { Length: > 0 } p ? p : "deepseek";
        string baseUrl = config.Str("llmBaseUrl") is { Length: > 0 } url ? url
            : protocol == "openai" ? "https://api.openai.com/v1" : "https://api.deepseek.com";
        string apiKey = config.Str("apiKey") ?? "";
        string model = config.Str("llmModel") is { Length: > 0 } m ? m : "deepseek-chat";
        string sttModel = config.Str("sttModel") is { Length: > 0 } s ? s : DefaultSttModel;
        int ttsRate = config.Str("ttsRate") is { Length: > 0 } r && int.TryParse(r, out var parsed) ? parsed : 0;
        string instructions = config.Str("instructions") is { Length: > 0 } i && !string.IsNullOrWhiteSpace(i)
            ? i : FallbackInstructions;
        string welcome = config.Str("welcomeText") ?? "";
        return new Settings(protocol, baseUrl, apiKey, model, sttModel, ttsRate, instructions, welcome);
    }

    public string RuntimeProtocol => Protocol == "openai" ? "OpenAI" : "DeepSeek";
    public string Rate => TtsRate == 0 ? "+0%" : TtsRate > 0 ? $"+{TtsRate}%" : $"{TtsRate}%";
}

// 按 。！？；与换行切句，标点跟随前句；只有标点或空白的片段丢弃，不送 TTS。
internal sealed class SentenceSplitter
{
    private const string Breaks = "。！？；!?;\n";
    private readonly StringBuilder pending = new();

    public List<string> Push(string delta)
    {
        var sentences = new List<string>();
        foreach (char ch in delta)
        {
            pending.Append(ch);
            if (Breaks.IndexOf(ch) < 0) continue;
            string sentence = Take();
            if (Speaks(sentence)) sentences.Add(sentence);
        }
        return sentences;
    }

    public string Flush()
    {
        string rest = Take();
        return Speaks(rest) ? rest : "";
    }

    private string Take()
    {
        string sentence = pending.ToString().Trim();
        pending.Clear();
        return sentence;
    }

    private static bool Speaks(string sentence)
    {
        foreach (char ch in sentence)
            if (char.IsLetterOrDigit(ch)) return true;
        return false;
    }
}
