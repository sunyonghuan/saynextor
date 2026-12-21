using System;
using System.IO;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Netor.Saynextor.Tools.Mcp;

/// <summary>Owns the enabled MCP server processes, discovered catalog and router sessions.</summary>
public sealed class McpServerManager : IDisposable
{
    private readonly List<McpServerProcess> _processes;
    private bool _disposed;

    private McpServerManager(McpToolCatalogResult catalog, IReadOnlyDictionary<string, McpServerSession> sessions,
        IReadOnlyList<McpServerManagerDiagnostic> diagnostics, List<McpServerProcess> processes)
    {
        _processes = processes;
        Catalog = catalog;
        Sessions = sessions;
        Diagnostics = diagnostics;
        Router = new McpToolRouter(catalog, sessions);
    }

    public McpToolCatalogResult Catalog { get; }
    public IReadOnlyDictionary<string, McpServerSession> Sessions { get; }
    public McpToolRouter Router { get; }
    public IReadOnlyList<McpServerManagerDiagnostic> Diagnostics { get; }

    /// <summary>Loads enabled configurations, starts each server independently, initializes it and discovers tools.</summary>
    public static async Task<McpServerManager> CreateAsync(McpConfigStore store, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        var tools = new List<(string ServerId, string OriginalToolName, string Description, JsonNode InputSchema)>();
        var sessions = new Dictionary<string, McpServerSession>(StringComparer.Ordinal);
        var diagnostics = new List<McpServerManagerDiagnostic>();
        IReadOnlyList<McpConfig> configs;
        try { configs = store.LoadAll(); }
        catch { diagnostics.Add(new("configuration_load_failed", null)); configs = Array.Empty<McpConfig>(); }
        foreach (var diagnostic in store.LastLoadDiagnostics)
            diagnostics.Add(new(diagnostic.ErrorCode, null));

        List<McpServerProcess>? processes = new();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var config in configs)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (config is null || !config.Enabled) continue;
                McpServerProcess? process = null;
                try
                {
                    process = McpServerProcess.Start(config);
                    var rpc = new McpJsonRpc(process.StandardOutput, process.StandardInput);
                    var session = new McpServerSession(rpc);
                    using (var initialized = await session.InitializeAsync("Netor.Saynextor.Tools.Mcp", "1", cancellationToken).ConfigureAwait(false)) { }
                    using var response = await session.ListToolsAsync(cancellationToken).ConfigureAwait(false);
                    if (!response.RootElement.TryGetProperty("result", out var result) ||
                        !result.TryGetProperty("tools", out var list) || list.ValueKind != JsonValueKind.Array)
                        throw new InvalidDataException();
                    foreach (var tool in list.EnumerateArray())
                    {
                        string name = tool.GetProperty("name").GetString() ?? throw new InvalidDataException();
                        string description = tool.TryGetProperty("description", out var desc) ? desc.GetString() ?? string.Empty : string.Empty;
                        var schema = tool.TryGetProperty("inputSchema", out var input) ? JsonNode.Parse(input.GetRawText()) : null;
                        if (schema is null) throw new InvalidDataException();
                        tools.Add((config.Id, name, description, schema));
                    }
                    sessions.Add(config.Id, session);
                    processes.Add(process);
                    process = null;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch
                {
                    diagnostics.Add(new("server_start_or_discovery_failed", config.Id));
                }
                finally
                {
                    if (process is not null) DisposeOnFailure(process);
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            var catalog = McpToolCatalog.Create(tools);
            foreach (var rejected in catalog.RejectedServers)
            {
                if (sessions.Remove(rejected, out var session)) { _ = session; }
                diagnostics.Add(new("duplicate_tool_name", rejected));
                // The corresponding process stays in the list for disposal with the manager.
            }
            cancellationToken.ThrowIfCancellationRequested();
            var manager = new McpServerManager(catalog, sessions, diagnostics, processes);
            processes = null; // Transfer ownership only after construction succeeds.
            return manager;
        }
        finally
        {
            if (processes is not null)
                foreach (var process in processes) DisposeOnFailure(process);
        }

        static void DisposeOnFailure(McpServerProcess process)
        {
            try { process.Dispose(); }
            catch { /* Preserve the original failure and continue cleaning up other servers. */ }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var process in _processes) process.Dispose();
        _processes.Clear();
        GC.SuppressFinalize(this);
    }
}

/// <summary>A redacted diagnostic containing only a server id, when known, and a fixed code.</summary>
public sealed record McpServerManagerDiagnostic(string ErrorCode, string? ServerId);



