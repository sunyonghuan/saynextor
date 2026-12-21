using System;
using System.Collections.Generic;

namespace Netor.Saynextor.Tools.Mcp;

public sealed class McpConfig
{
    public int Version { get; init; } = 1;
    public string Id { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public bool Enabled { get; init; } = true;
    public string Transport { get; init; } = "stdio";
    public string Command { get; init; } = string.Empty;

    /// <summary>Endpoint URL for the http transport. Empty for stdio.</summary>
    public string? Url { get; init; }

    /// <summary>Bearer token for the http transport. Never logged or echoed in diagnostics.</summary>
    public string? Authorization { get; init; }
    public List<string> Arguments { get; init; } = [];
    public string? WorkingDirectory { get; init; }
    public Dictionary<string, string> Environment { get; init; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Source-generated deserialization overwrites omitted members with null, which would
    /// break validation and process startup. Re-apply the collection defaults after reading
    /// so existing configuration files do not have to spell out every property.
    /// </summary>
    public McpConfig Normalize() => new()
    {
        Version = Version,
        Id = Id,
        DisplayName = DisplayName,
        Enabled = Enabled,
        Transport = Transport,
        Command = Command,
        Url = Url,
        Authorization = Authorization,
        Arguments = Arguments ?? [],
        WorkingDirectory = WorkingDirectory,
        Environment = Environment ?? new(StringComparer.Ordinal)
    };
}
