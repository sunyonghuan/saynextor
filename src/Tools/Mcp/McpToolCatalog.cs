using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Netor.Saynextor.Tools.Mcp;

/// <summary>Builds the public catalog and routing map for discovered MCP tools.</summary>
public static class McpToolCatalog
{
    private static readonly Regex ValidIdentifier = new(
        @"\A[A-Za-z][A-Za-z0-9_]*\z",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>
    /// Creates catalog entries and public-name mappings. Invalid identifiers are omitted;
    /// if a server reports a duplicate original name, that server's entire group is omitted.
    /// </summary>
    public static McpToolCatalogResult Create(
        IEnumerable<(string ServerId, string OriginalToolName, string Description, JsonNode InputSchema)> tools)
    {
        ArgumentNullException.ThrowIfNull(tools);

        var records = tools.ToArray();
        var rejectedServers = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in records.GroupBy(x => x.ServerId, StringComparer.Ordinal))
        {
            if (group.GroupBy(x => x.OriginalToolName, StringComparer.Ordinal).Any(names => names.Count() > 1))
                rejectedServers.Add(group.Key);
        }

        var items = new List<McpToolCatalogItem>();
        var mappings = new Dictionary<string, McpToolMapping>(StringComparer.Ordinal);
        foreach (var tool in records)
        {
            if (tool.ServerId is null || tool.OriginalToolName is null || tool.Description is null ||
                tool.InputSchema is null || !ValidIdentifier.IsMatch(tool.ServerId) ||
                !ValidIdentifier.IsMatch(tool.OriginalToolName) || rejectedServers.Contains(tool.ServerId))
                continue;

            var publicName = $"mcp.{tool.ServerId}.{tool.OriginalToolName}";
            items.Add(new McpToolCatalogItem(publicName, tool.Description, tool.InputSchema.DeepClone()));
            mappings.Add(publicName, new McpToolMapping(tool.ServerId, tool.OriginalToolName));
        }

        return new McpToolCatalogResult(items, mappings, rejectedServers);
    }
}

public sealed record McpToolCatalogItem(string Name, string Description, JsonNode InputSchema);

public sealed record McpToolMapping(string ServerId, string OriginalToolName);

public sealed record McpToolCatalogResult(
    IReadOnlyList<McpToolCatalogItem> Items,
    IReadOnlyDictionary<string, McpToolMapping> Mappings,
    IReadOnlySet<string> RejectedServers);
