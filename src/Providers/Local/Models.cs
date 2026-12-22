using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace Netor.Saynextor.Providers.Local;

// models/ 下模型目录的清单校验：manifest.json 记录版本、是否 int8 与逐文件大小、sha256。
// doctor 校验全部文件哈希；会话启动按大小校验，同一进程内已完整校验过的目录直接跳过哈希。
internal static class Models
{
    private static readonly ConcurrentDictionary<string, bool> hashed = new(StringComparer.Ordinal);

    public static string SttDirectory(string name) => Path.Combine(AppContext.BaseDirectory, "models", "stt", name);

    public static string VadFile() => Path.Combine(AppContext.BaseDirectory, "models", "vad", "silero_vad.onnx");

    public static void VerifyStt(string name, bool hash)
    {
        if (string.IsNullOrEmpty(name)) throw new Fault("audio_backend_unavailable");
        VerifyDirectory(SttDirectory(name), hash);
    }

    public static void VerifyVad(bool hash) => VerifyDirectory(Path.Combine(AppContext.BaseDirectory, "models", "vad"), hash);

    // 目录内 manifest.json 必须列出每个文件的大小与 sha256；hash 为 false 时只核对存在与大小。
    internal static void VerifyDirectory(string directory, bool hash)
    {
        bool full = hash && !hashed.ContainsKey(directory);
        JsonObject manifest;
        try
        {
            manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(directory, "manifest.json")))!.AsObject();
        }
        catch (Exception)
        {
            throw new Fault("audio_backend_unavailable");
        }
        if (manifest["files"] is not JsonArray files || files.Count == 0) throw new Fault("audio_backend_unavailable");
        foreach (var item in files)
        {
            if (item is not JsonObject entry) throw new Fault("audio_backend_unavailable");
            string? name = entry.Str("path");
            // 清单只允许本目录下的单层文件名，拒绝路径分隔符与上级目录。
            if (string.IsNullOrEmpty(name) || name is "." or ".." || name.IndexOfAny(['/', '\\', ':']) >= 0)
                throw new Fault("audio_backend_unavailable");
            var info = new FileInfo(Path.Combine(directory, name));
            if (!info.Exists || info.Length != entry["size"]!.GetValue<long>()) throw new Fault("audio_backend_unavailable");
            if (!full) continue;
            string expected = entry.Str("sha256") ?? "";
            using var stream = info.OpenRead();
            string actual = Convert.ToHexStringLower(SHA256.HashData(stream));
            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                throw new Fault("audio_backend_unavailable");
        }
        if (full) hashed[directory] = true;
    }
}
