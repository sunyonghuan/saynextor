using System.Text;
using System.Text.Json.Nodes;

namespace Netor.Seenextor.Tools.Notes;

// Sandbox for text notes. Files live under one root directory; every path is
// normalised and verified to stay inside it. No absolute paths, no "..".
internal sealed class NoteStore(string root)
{
    public string Root { get; } = Path.GetFullPath(root);

    private static string Segment(string name)
    {
        // Allow "a/b/c.txt": slash-separated, each segment a safe file name.
        if (string.IsNullOrWhiteSpace(name) || name.Length > 200 || name.StartsWith('/') ||
            name.Contains('\\') || name.Contains(':') || name.Any(char.IsControl))
            throw new Fault("invalid_argument");
        var parts = name.Split('/');
        if (parts.Any(p => p.Length == 0 || p == "." || p == ".." || p.EndsWith(' ') || p.EndsWith('.'))) throw new Fault("invalid_argument");
        return string.Join(Path.DirectorySeparatorChar, parts);
    }

    public string Resolve(string name)
    {
        string full = Path.GetFullPath(Path.Combine(Root, Segment(name)));
        // Ordinal on Windows is case-insensitive by default for GetFullPath; compare both ways.
        string prefix = Root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(prefix, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new Fault("invalid_argument");
        return full;
    }

    public void Write(string name, string text, bool append)
    {
        string path = Resolve(name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // Write atomically: temp file then move, so a crash never leaves a torn note.
        string tmp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            if (append && File.Exists(path)) text = File.ReadAllText(path) + text;
            File.WriteAllText(tmp, text, new UTF8Encoding(false));
            File.Move(tmp, path, true);
        }
        finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
    }

    public (string Text, bool Truncated) Read(string name, int limit)
    {
        string path = Resolve(name);
        if (!File.Exists(path)) throw new Fault("tool_not_found");
        var info = new FileInfo(path);
        // Read at most the requested window plus one char to detect truncation.
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var sb = new StringBuilder(Math.Min((int)Math.Min(info.Length, 64 * 1024), limit));
        char[] buffer = new char[4096];
        int total = 0;
        while (total < limit)
        {
            int n = reader.Read(buffer, 0, Math.Min(buffer.Length, limit + 1 - total));
            if (n == 0) break;
            int take = Math.Min(n, limit - total);
            sb.Append(buffer, 0, take);
            total += take;
            if (take < n) return (sb.ToString(), true);
        }
        return (sb.ToString(), reader.Peek() >= 0);
    }

    public bool Delete(string name)
    {
        string path = Resolve(name);
        if (!File.Exists(path)) return false;
        File.Delete(path);
        // Prune empty parent directories up to (not including) root.
        try
        {
            for (var dir = Path.GetDirectoryName(path); dir != null && dir.Length > Root.Length; dir = Path.GetDirectoryName(dir))
            {
                if (Directory.EnumerateFileSystemEntries(dir).Any()) break;
                Directory.Delete(dir);
            }
        }
        catch { /* best effort */ }
        return true;
    }

    public JsonArray List(string prefix)
    {
        string rel = string.IsNullOrEmpty(prefix) ? "" : Segment(prefix);
        string start = Path.Combine(Root, rel);
        if (!Directory.Exists(start)) return [];
        var result = new JsonArray();
        foreach (var file in Directory.EnumerateFiles(start, "*", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 8 }))
        {
            string name = Path.GetRelativePath(Root, file).Replace(Path.DirectorySeparatorChar, '/');
            var info = new FileInfo(file);
            result.Add((JsonNode)new JsonObject
            {
                ["name"] = name, ["bytes"] = info.Length, ["modifiedAt"] = info.LastWriteTimeUtc.ToString("o")
            });
        }
        return result;
    }
}