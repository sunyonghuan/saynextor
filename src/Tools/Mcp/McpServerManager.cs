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

    private McpServerManager(McpToolCatalogResult catalog, IReadOnlyDictionary<string, IMcpToolSession> sessions,
        IReadOnlyList<McpServerManagerDiagnostic> diagnostics, List<McpServerProcess> processes)
    {
        _processes = processes;
        Catalog = catalog;
        Sessions = sessions;
        Diagnostics = diagnostics;
        Router = new McpToolRouter(catalog, sessions);
    }

    public McpToolCatalogResult Catalog { get; }
    public IReadOnlyDictionary<string, IMcpToolSession> Sessions { get; }
    public McpToolRouter Router { get; }
    public IReadOnlyList<McpServerManagerDiagnostic> Diagnostics { get; }

    /// <summary>Loads enabled configurations, starts each server independently, initializes it and discovers tools.</summary>
    public static async Task<McpServerManager> CreateAsync(McpConfigStore store, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        var tools = new List<(string ServerId, string OriginalToolName, string Description, JsonNode InputSchema)>();
        var sessions = new Dictionary<string, IMcpToolSession>(StringComparer.Ordinal);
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
                    tools.AddRange(ReadTools(response, config.Id, config.DisplayName));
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

    /// <summary>
    /// Prepares one enabled MCP server independently: starts the process, initializes the session,
    /// discovers its tools and returns a handle that owns only this server. On failure or
    /// cancellation the candidate process is released before this method throws, so no child
    /// process leaks. Ownership transfers only after the handle is fully constructed.
    /// </summary>
    public static async Task<McpReloadCoordinator.ServerHandle> PrepareServerAsync(
        McpConfig config, CancellationToken cancellationToken = default, Action<McpToolCatalogResult>? onDiscovered = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (!config.Enabled) throw new ArgumentException("The MCP server configuration must be enabled.", nameof(config));

        return string.Equals(config.Transport, "http", StringComparison.Ordinal)
            ? await PrepareHttpAsync(config, cancellationToken, onDiscovered).ConfigureAwait(false)
            : await PrepareStdioAsync(config, cancellationToken, onDiscovered).ConfigureAwait(false);
    }

    private static async Task<McpReloadCoordinator.ServerHandle> PrepareHttpAsync(
        McpConfig config, CancellationToken cancellationToken, Action<McpToolCatalogResult>? onDiscovered)
    {
        var session = await McpHttpSession.ConnectAsync(config, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidDataException("The MCP endpoint did not complete the initialize handshake.");
        try
        {
            using var response = await session.ListToolsAsync(cancellationToken).ConfigureAwait(false);
            var catalog = McpToolCatalog.Create(ReadTools(response, config.Id, config.DisplayName));
            if (catalog.RejectedServers.Contains(config.Id))
                throw new InvalidDataException("duplicate_tool_name");
            cancellationToken.ThrowIfCancellationRequested();

            onDiscovered?.Invoke(catalog);
            var sessions = new Dictionary<string, IMcpToolSession>(StringComparer.Ordinal) { [config.Id] = session };
            return new McpReloadCoordinator.ServerHandle(catalog, new McpToolRouter(catalog, sessions), session.Dispose);
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    private static async Task<McpReloadCoordinator.ServerHandle> PrepareStdioAsync(
        McpConfig config, CancellationToken cancellationToken, Action<McpToolCatalogResult>? onDiscovered)
    {
        McpServerProcess? process = null;
        var transferred = false;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            process = McpServerProcess.Start(config);
            var rpc = new McpJsonRpc(process.StandardOutput, process.StandardInput);
            var session = new McpServerSession(rpc);
            using (await session.InitializeAsync("Netor.Saynextor.Tools.Mcp", "1", cancellationToken).ConfigureAwait(false)) { }
            using var response = await session.ListToolsAsync(cancellationToken).ConfigureAwait(false);
            var catalog = McpToolCatalog.Create(ReadTools(response, config.Id, config.DisplayName));
            if (catalog.RejectedServers.Contains(config.Id))
                throw new InvalidDataException("duplicate_tool_name");
            cancellationToken.ThrowIfCancellationRequested();

            onDiscovered?.Invoke(catalog);
            var sessions = new Dictionary<string, IMcpToolSession>(StringComparer.Ordinal) { [config.Id] = session };
            var handle = new McpReloadCoordinator.ServerHandle(catalog, new McpToolRouter(catalog, sessions),
                CreateIdempotentDisposer(process));
            transferred = true;
            return handle;
        }
        finally
        {
            if (!transferred && process is not null) DisposeSafely(process);
        }
    }

    private static List<(string ServerId, string OriginalToolName, string Description, JsonNode InputSchema)> ReadTools(
        JsonDocument response, string serverId, string? displayName = null)
    {
        if (!response.RootElement.TryGetProperty("result", out var result) ||
            !result.TryGetProperty("tools", out var list) || list.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException();
        var tools = new List<(string ServerId, string OriginalToolName, string Description, JsonNode InputSchema)>();
        foreach (var tool in list.EnumerateArray())
        {
            string name = tool.GetProperty("name").GetString() ?? throw new InvalidDataException();
            string description = tool.TryGetProperty("description", out var desc) ? desc.GetString() ?? string.Empty : string.Empty;
            // The upstream model only sees name/description. Without an origin marker it cannot tell
            // these are MCP tools (it calls them "containers"), so users asking for "MCP" get "none".
            description = McpToolCatalog.WithOrigin(description, serverId, displayName);
            JsonNode? schema = tool.TryGetProperty("inputSchema", out var input) ? JsonNode.Parse(input.GetRawText()) : null;
            // The Host accepts a restricted schema subset, so real MCP servers need
            // normalization. An underivable contract omits the tool instead of lying about it.
            schema = McpSchemaNormalizer.Normalize(schema);
            if (schema is null) continue;
            tools.Add((serverId, name, description, schema));
        }
        return tools;
    }

    private static Action CreateIdempotentDisposer(McpServerProcess process)
    {
        int disposed = 0;
        return () =>
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0) DisposeSafely(process);
        };
    }

    private static void DisposeSafely(McpServerProcess process)
    {
        try { process.Dispose(); }
        catch { /* Preserve the original failure and continue cleaning up other servers. */ }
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



