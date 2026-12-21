using System;
using System.IO;

namespace Netor.Saynextor.Tools.Mcp;

/// <summary>
/// Resolves the host-side data root shared by the MCP worker and its CLI.
/// Order: explicit SAYNEXTOR_DATA_ROOT, then the host folder detected from the
/// standard layout &lt;host&gt;/plugins/&lt;id&gt;/&lt;rid&gt;/mcp.tools[.exe], then the plugin folder.
/// Keeping configuration under the host folder means plugin package updates do not erase it.
/// </summary>
public static class McpPaths
{
    public const string DataRootVariable = "SAYNEXTOR_DATA_ROOT";

    public static string ResolveDataRoot()
    {
        var configured = Environment.GetEnvironmentVariable(DataRootVariable);
        if (!string.IsNullOrWhiteSpace(configured) && Path.IsPathFullyQualified(configured))
            return Path.GetFullPath(configured);

        var detected = DetectHostRoot();
        return detected ?? AppContext.BaseDirectory;
    }

    private static string? DetectHostRoot()
    {
        try
        {
            var exeDirectory = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            var plugin = exeDirectory.Parent;      // plugins/<id>
            var plugins = plugin?.Parent;          // plugins
            var host = plugins?.Parent;            // <host>
            if (plugin is null || plugins is null || host is null) return null;
            if (!string.Equals(plugins.Name, "plugins", StringComparison.OrdinalIgnoreCase)) return null;
            if (!File.Exists(Path.Combine(plugin.FullName, "plugin.json"))) return null;
            return host.FullName;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}
