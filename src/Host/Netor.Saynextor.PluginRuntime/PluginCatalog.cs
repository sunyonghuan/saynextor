using System.Runtime.InteropServices;
using System.Text.Json;

namespace Netor.Saynextor.PluginRuntime;

public sealed record Plugin(string Role, string Id, string Version, string EntryPath,
    string Description = "", string DisplayName = "")
{
    public string Name => string.IsNullOrWhiteSpace(DisplayName) ? Id : DisplayName;
}

public sealed class PluginCatalog
{
    private readonly List<Plugin> _plugins = [];
    private readonly List<string> _issues = [];
    public IReadOnlyList<string> Issues => _issues;
    public string Rid { get; } = RuntimeInformation.RuntimeIdentifier;
    public string[] Roots { get; }
    public IEnumerable<Plugin> For(string role) => _plugins.Where(p => p.Role == role);

    // Keep validated providers and live animations bound to their original entries.
    // Diagnostics reflect the latest disk scan, including quarantined packages.
    public PluginCatalog RescanTools()
    {
        var next = new PluginCatalog(Roots);
        next._plugins.RemoveAll(p => p.Role != "tools");
        next._plugins.AddRange(_plugins.Where(p => p.Role != "tools"));
        return next;
    }

    public PluginCatalog(params string[] roots)
    {
        Roots = roots;
        List<Plugin> candidates = [];
        foreach (var root in roots.Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal))
        {
            try
            {
                if (!Directory.Exists(root)) continue;
                CheckLink(root);
                foreach (var package in Directory.EnumerateDirectories(root))
                {
                    try { candidates.Add(Read(package)); }
                    catch (InvalidDataException e) { _issues.Add($"{Path.GetFileName(package)}：{e.Message}"); }
                    catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException
                        or ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
                    {
                        _issues.Add($"{Path.GetFileName(package)}：清单无效或入口不可读");
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                _issues.Add($"无法扫描：{root}");
            }
        }

        foreach (var group in candidates.OrderBy(p => p.Id, StringComparer.Ordinal).GroupBy(p => (p.Role, p.Id)))
        {
            if (group.Count() == 1) _plugins.Add(group.First());
            else _issues.Add($"{group.Key.Role}/{group.Key.Id} 重复，已全部隔离");
        }
    }

    private static void CheckLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("不接受链接入口或目录");
    }

    private Plugin Read(string package)
    {
        CheckLink(package);
        var manifest = Path.Combine(package, "plugin.json");
        CheckLink(manifest);
        using var stream = File.OpenRead(manifest);
        if (stream.Length > 1024 * 1024) throw new InvalidDataException("清单超过 1 MiB");
        using var doc = JsonDocument.Parse(stream, new JsonDocumentOptions { AllowDuplicateProperties = false });
        var json = doc.RootElement;
        var id = json.GetProperty("id").GetString();
        var role = json.GetProperty("role").GetString();
        var version = json.GetProperty("version").GetString();
        if (string.IsNullOrEmpty(id) || id == "host" || !char.IsAsciiLetterLower(id[0]) ||
            id.Any(c => !char.IsAsciiLetterLower(c) && !char.IsAsciiDigit(c) && c != '-') ||
            role is not ("provider" or "animation" or "tools") || string.IsNullOrWhiteSpace(version) ||
            !json.GetProperty("protocolMajor").TryGetInt32(out var major) || major != 1)
            throw new InvalidDataException("身份、版本或协议不符");

        string? entry = null;
        foreach (var pair in json.GetProperty("entrypoints").EnumerateObject())
        {
            var relative = pair.Value.GetString();
            if (string.IsNullOrWhiteSpace(pair.Name) || string.IsNullOrWhiteSpace(relative) ||
                relative.Contains(':') || relative.Contains('\\') || relative.Any(char.IsControl) ||
                relative.Split('/').Any(part => part is "" or "." or ".." || part.EndsWith(' ') || part.EndsWith('.')))
                throw new InvalidDataException("入口必须是包内相对路径");
            if (pair.Name == Rid) entry = relative;
        }
        if (entry is null) throw new InvalidDataException($"缺少 {Rid} 入口");
        var path = package;
        foreach (var part in entry.Split('/'))
        {
            path = Path.Combine(path, part);
            CheckLink(path);
        }
        if (!File.Exists(path) || (OperatingSystem.IsWindows()
            ? !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            : (File.GetUnixFileMode(path) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) == 0))
            throw new InvalidDataException("入口不是可执行文件");
        string? description = null, displayName = null;
        if (json.TryGetProperty("description", out var descProp))
        {
            if (descProp.ValueKind != JsonValueKind.String || descProp.GetString() is not { Length: <= 1000 } d || string.IsNullOrWhiteSpace(d))
                throw new InvalidDataException("清单 description 无效");
            description = d.Trim();
        }
        if (json.TryGetProperty("displayName", out var nameProp))
        {
            if (nameProp.ValueKind != JsonValueKind.String || nameProp.GetString() is not { Length: <= 60 } n || string.IsNullOrWhiteSpace(n))
                throw new InvalidDataException("清单 displayName 无效");
            displayName = n.Trim();
        }
        return new Plugin(role, id, version, path, description ?? "", displayName ?? "");
    }
}
