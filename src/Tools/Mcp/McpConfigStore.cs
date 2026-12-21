using System.Text.Json;

namespace Netor.Saynextor.Tools.Mcp;

/// <summary>Persists MCP configurations as one JSON file per server.</summary>
public sealed record McpConfigLoadDiagnostic(string ErrorCode, string FileName);

public sealed class McpConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = McpConfigJson.Default.Options;
    private readonly string _root;
    public IReadOnlyList<McpConfigLoadDiagnostic> LastLoadDiagnostics { get; private set; } = Array.Empty<McpConfigLoadDiagnostic>();

    public McpConfigStore(string providerDataRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerDataRoot);
        _root = Path.GetFullPath(Path.Combine(providerDataRoot, "data", "mcp"));
        EnsureSafeDirectory(_root, create: true);
    }

    public IReadOnlyList<McpConfig> LoadAll()
    {
        EnsureSafeDirectory(_root, create: true);
        var configs = new List<McpConfig>();
        var diagnostics = new List<McpConfigLoadDiagnostic>();
        foreach (var path in Directory.EnumerateFiles(_root, "*.json", SearchOption.TopDirectoryOnly))
        {
            try
            {
                EnsureNotReparsePoint(path);
                var raw = JsonSerializer.Deserialize(File.ReadAllText(path), McpConfigJson.Default.McpConfig);
                var config = raw?.Normalize();
                string fileName = Path.GetFileName(path);
                if (config is null)
                {
                    diagnostics.Add(new McpConfigLoadDiagnostic("invalid_schema", fileName));
                    continue;
                }
                if (!string.Equals(config.Id + ".json", fileName, StringComparison.Ordinal))
                {
                    diagnostics.Add(new McpConfigLoadDiagnostic("identity_mismatch", fileName));
                    continue;
                }
                if (McpConfigValidator.Validate(config).Count != 0)
                {
                    diagnostics.Add(new McpConfigLoadDiagnostic("invalid_schema", fileName));
                    continue;
                }
                configs.Add(config);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException)
            {
                string errorCode = ex switch
                {
                    JsonException => "invalid_json",
                    UnauthorizedAccessException => "access_denied",
                    ArgumentException => "invalid_path",
                    NotSupportedException => "unsupported_format",
                    _ => "io_error"
                };
                diagnostics.Add(new McpConfigLoadDiagnostic(errorCode, Path.GetFileName(path)));
            }
        }
        LastLoadDiagnostics = diagnostics;
        return configs;
    }

    public void Write(McpConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (McpConfigValidator.Validate(config).Count != 0) throw new ArgumentException("Invalid MCP configuration.", nameof(config));
        EnsureSafeDirectory(_root, create: true);
        string path = GetConfigPath(config.Id);
        string temp = Path.Combine(_root, "." + config.Id + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(config, McpConfigJson.Default.McpConfig), new System.Text.UTF8Encoding(false));
            EnsureNotReparsePoint(temp);
            if (File.Exists(path))
            {
                EnsureNotReparsePoint(path);
                File.Move(temp, path, overwrite: true);
            }
            else File.Move(temp, path);
        }
        finally { try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    public bool Delete(string id)
    {
        string path = GetConfigPath(id);
        EnsureSafeDirectory(_root, create: false);
        if (!File.Exists(path)) return false;
        EnsureNotReparsePoint(path);
        File.Delete(path);
        return true;
    }

    /// <summary>
    /// Moves configuration files written by older versions (inside the plugin folder)
    /// to the host data root. Files that already exist at the destination are never overwritten.
    /// </summary>
    public static void MigrateLegacy(string legacyDirectory, string dataRoot)
    {
        if (string.IsNullOrWhiteSpace(legacyDirectory) || string.IsNullOrWhiteSpace(dataRoot)) return;
        try
        {
            var from = Path.GetFullPath(legacyDirectory);
            var to = Path.GetFullPath(Path.Combine(dataRoot, "data", "mcp"));
            if (string.Equals(from, to, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                return;
            if (!Directory.Exists(from)) return;
            EnsureNotReparsePoint(from);
            EnsureSafeDirectory(to, create: true);
            foreach (var path in Directory.EnumerateFiles(from, "*.json", SearchOption.TopDirectoryOnly))
            {
                string name = Path.GetFileName(path);
                if (name.StartsWith('.')) continue;
                string destination = Path.Combine(to, name);
                if (File.Exists(destination)) continue;
                try
                {
                    EnsureNotReparsePoint(path);
                    File.Move(path, destination);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
    }

    private string GetConfigPath(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || McpConfigValidator.Validate(new McpConfig { Id = id, DisplayName = "x", Command = "x" }).Any(e => e.StartsWith("Id ", StringComparison.Ordinal)))
            throw new ArgumentException("Invalid MCP configuration id.", nameof(id));
        return Path.Combine(_root, id + ".json");
    }

    private static void EnsureSafeDirectory(string path, bool create)
    {
        if (create) Directory.CreateDirectory(path);
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full)!;
        var current = root;
        foreach (var part in full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            if (Directory.Exists(current)) EnsureNotReparsePoint(current);
        }
    }

    private static void EnsureNotReparsePoint(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("MCP configuration storage must not contain reparse points.");
    }
}