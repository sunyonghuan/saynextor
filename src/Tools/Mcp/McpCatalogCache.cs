using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Netor.Saynextor.Tools.Mcp;

/// <summary>
/// A local copy of the last discovered tool catalog, keyed by server id. It only speeds up
/// startup: the worker publishes it immediately and then refreshes from the real MCP servers.
/// It never stores credentials (those live in data/mcp/&lt;id&gt;.json) and a corrupt or missing
/// file is treated as "no cache". Stored under data/mcp-cache/, never under data/mcp/.
/// </summary>
public static class McpCatalogCache
{
    public const string FileName = "catalog-cache.json";
    private static readonly object gate = new();

    public sealed record Entry(long Revision, IReadOnlyList<McpToolCatalogItem> Items);

    public sealed class ServerDto { public long Revision { get; set; } public List<ItemDto>? Items { get; set; } }
    public sealed class ItemDto { public string? Name { get; set; } public string? Description { get; set; } public JsonNode? InputSchema { get; set; } }

    // Keep the cache outside data/mcp: McpConfigStore and McpConfigWatcher treat every *.json there
    // as a server configuration, so a cache file in that folder would surface as invalid_json.
    public static string PathFor(string dataRoot) => Path.Combine(dataRoot, "data", "mcp-cache", FileName);

    /// <summary>Reads one server's cached catalog. Null when absent, unreadable or structurally invalid.</summary>
    public static Entry? Load(string dataRoot, string serverId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serverId);
        try
        {
            lock (gate)
            {
                string path = PathFor(dataRoot);
                if (!File.Exists(path)) return null;
                var dto = JsonSerializer.Deserialize(File.ReadAllText(path, Encoding.UTF8), McpConfigJson.Default.DictionaryStringServerDto);
                if (dto is null || !dto.TryGetValue(serverId, out var server) || server is null || server.Revision < 1) return null;
                var items = new List<McpToolCatalogItem>();
                foreach (var item in server.Items ?? [])
                {
                    if (item?.Name is not { Length: > 0 } name || item.Description is null || item.InputSchema is not JsonObject schema) continue;
                    if (!McpToolCatalog.IsPublishableLocalName(name)) continue;
                    items.Add(new McpToolCatalogItem(name, item.Description, schema.DeepClone()));
                }
                return new Entry(server.Revision, items.AsReadOnly());
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Persists one server's catalog. Failures are silent: a cache write must never block a session.</summary>
    public static void Save(string dataRoot, string serverId, long revision, IReadOnlyList<McpToolCatalogItem> items)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serverId);
        if (revision < 1) throw new ArgumentOutOfRangeException(nameof(revision));
        ArgumentNullException.ThrowIfNull(items);
        try
        {
            lock (gate)
            {
                string path = PathFor(dataRoot);
                var all = new Dictionary<string, ServerDto>(StringComparer.Ordinal);
                if (File.Exists(path))
                {
                    try { all = JsonSerializer.Deserialize(File.ReadAllText(path, Encoding.UTF8), McpConfigJson.Default.DictionaryStringServerDto) ?? all; }
                    catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException) { }
                }
                all[serverId] = new ServerDto
                {
                    Revision = revision,
                    Items = items.Select(i => new ItemDto { Name = i.Name, Description = i.Description, InputSchema = i.InputSchema.DeepClone() }).ToList()
                };
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, JsonSerializer.Serialize(all, McpConfigJson.Default.DictionaryStringServerDto), new UTF8Encoding(false));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException or InvalidOperationException)
        {
            // Best effort only.
        }
    }

    /// <summary>Removes one server from the cache. Used when a server is deleted or disabled.</summary>
    public static void Remove(string dataRoot, string serverId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serverId);
        try
        {
            lock (gate)
            {
                string path = PathFor(dataRoot);
                if (!File.Exists(path)) return;
                var all = JsonSerializer.Deserialize(File.ReadAllText(path, Encoding.UTF8), McpConfigJson.Default.DictionaryStringServerDto);
                if (all is null || !all.Remove(serverId)) return;
                File.WriteAllText(path, JsonSerializer.Serialize(all, McpConfigJson.Default.DictionaryStringServerDto), new UTF8Encoding(false));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException or InvalidOperationException)
        {
            // Best effort only.
        }
    }
}
