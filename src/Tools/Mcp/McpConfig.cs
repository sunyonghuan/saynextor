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
    public List<string> Arguments { get; init; } = [];
    public string? WorkingDirectory { get; init; }
    public Dictionary<string, string> Environment { get; init; } = new(StringComparer.Ordinal);
}
