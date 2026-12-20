namespace Netor.Seenextor.Core;

public static class WakeList
{
    public static string[] Parse(string text)
    {
        var words = text.Split(new char[] {';', '；', '\r', '\n', '、' }, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (words.Length is < 1 or > WakeKeywordComposer.MaxWords || words.Any(w => w.Length > 48))
            throw new InvalidDataException("请填写 1 到 8 个唤醒词，单词最多 48 个字符");
        return words;
    }

    public static string[] Compile(string directory, string[] words)
    {
        var tokens = KeywordTokenSet.Parse(File.ReadAllBytes(Path.Combine(directory, "tokens.txt")));
        Dictionary<string, string[]>? english = null;
        var result = WakeKeywordComposer.Compose(words, tokens, word =>
            (english ??= EnglishPhoneLexicon.Load(Path.Combine(directory, "en.phone"))).GetValueOrDefault(word));
        if (result.Skipped.Count != 0 || result.Lines.Count == 0)
            throw new InvalidDataException("无法识别，请检查读音或长度：" + string.Join("、", result.Skipped.Select(s => s.Word)));
        return result.Lines.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }
}