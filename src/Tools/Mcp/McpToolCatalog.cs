using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Netor.Saynextor.Tools.Mcp;

/// <summary>Builds the public catalog and routing map for discovered MCP tools.</summary>
public static class McpToolCatalog
{
    private static readonly Regex ValidToolName = new(
        @"\A[A-Za-z][A-Za-z0-9_]*\z",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    // A server id comes from configuration and may contain hyphens; an MCP tool name may not.
    private static readonly Regex ValidServerId = new(
        @"\A[a-z][a-z0-9-]*\z",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>
    /// Prefixes a tool description with its MCP origin so the voice model can identify it. The model
    /// only sees name + description; without this it describes MCP tools as "containers" and answers
    /// "no MCP tools" when asked. Idempotent: an already-marked description is returned unchanged.
    /// </summary>
    public static string WithOrigin(string description, string serverId, string? displayName)
    {
        string label = string.IsNullOrWhiteSpace(displayName) ? serverId : displayName.Trim();
        string marker = $"[MCP {label}] ";
        if (description.StartsWith("[MCP ", StringComparison.Ordinal)) return description;
        return marker + description;
    }

    /// <summary>True when the Host would accept this local name: ASCII letter, then letters/digits/underscore.</summary>
    public static bool IsPublishableLocalName(string name) =>
        !string.IsNullOrEmpty(name) && ValidToolName.IsMatch(name);

    /// <summary>
    /// Encodes the local name the Host will see. The Host accepts only
    /// [A-Za-z][A-Za-z0-9_]* for a plugin tool name, so a dotted form such as
    /// "server.tool" can never be published. The length prefix keeps the pair
    /// reversible even though both parts may contain underscores.
    /// </summary>
    public static string EncodePublicLocal(string serverId, string toolName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serverId);
        ArgumentException.ThrowIfNullOrWhiteSpace(toolName);
        var body = serverId.Replace('-', '_');
        return $"mcp_{body.Length}_{body}_{toolName}";
    }

    /// <summary>Decodes a local name produced by <see cref="EncodePublicLocal"/>.</summary>
    public static (string ServerId, string ToolName) DecodePublicLocal(string local)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(local);
        const string prefix = "mcp_";
        if (!local.StartsWith(prefix, StringComparison.Ordinal)) throw new FormatException("Not an MCP local name.");
        var rest = local.AsSpan(prefix.Length);
        int separator = rest.IndexOf('_');
        if (separator <= 0 || !int.TryParse(rest[..separator], out int length) || length < 1)
            throw new FormatException("Invalid length prefix.");
        int bodyStart = separator + 1;
        if (bodyStart + length >= rest.Length || rest[bodyStart + length] != '_')
            throw new FormatException("Invalid server id body.");
        var body = rest.Slice(bodyStart, length);
        var tool = rest[(bodyStart + length + 1)..];
        if (tool.IsEmpty) throw new FormatException("Missing tool name.");
        return (body.ToString().Replace('_', '-'), tool.ToString());
    }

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
                tool.InputSchema is null || !ValidServerId.IsMatch(tool.ServerId) ||
                !ValidToolName.IsMatch(tool.OriginalToolName) || rejectedServers.Contains(tool.ServerId))
                continue;

            var publicName = EncodePublicLocal(tool.ServerId, tool.OriginalToolName);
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
