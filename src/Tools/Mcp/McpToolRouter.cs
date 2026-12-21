using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Netor.Saynextor.Tools.Mcp;

/// <summary>
/// Routes a public MCP tool name to the registered server session and original MCP name.
/// </summary>
public sealed class McpToolRouter
{
    private readonly IReadOnlyDictionary<string, McpToolMapping> _mappings;
    private readonly IReadOnlyDictionary<string, McpServerSession> _sessions;
    private readonly object _admissionLock = new();
    private bool _accepting = true;
    private int _inFlight;
    private TaskCompletionSource? _drained;

    /// <summary>
    /// Creates a router for one catalog generation and its registered server sessions.
    /// </summary>
    public McpToolRouter(
        McpToolCatalogResult catalog,
        IReadOnlyDictionary<string, McpServerSession> sessions)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(sessions);
        ArgumentNullException.ThrowIfNull(catalog.Mappings);
        ArgumentNullException.ThrowIfNull(catalog.RejectedServers);

        var mappings = new Dictionary<string, McpToolMapping>(StringComparer.Ordinal);
        foreach (var entry in catalog.Mappings)
        {
            if (string.IsNullOrWhiteSpace(entry.Key) || entry.Value is null ||
                string.IsNullOrWhiteSpace(entry.Value.ServerId) ||
                string.IsNullOrWhiteSpace(entry.Value.OriginalToolName) ||
                catalog.RejectedServers.Contains(entry.Value.ServerId))
                continue;

            mappings.Add(entry.Key, entry.Value);
        }

        var registeredSessions = new Dictionary<string, McpServerSession>(StringComparer.Ordinal);
        foreach (var entry in sessions)
        {
            if (!string.IsNullOrWhiteSpace(entry.Key) && entry.Value is not null)
                registeredSessions[entry.Key] = entry.Value;
        }

        _mappings = new ReadOnlyDictionary<string, McpToolMapping>(mappings);
        _sessions = new ReadOnlyDictionary<string, McpServerSession>(registeredSessions);
    }

    /// <summary>Gets the public-name to server/original-name mapping for this router generation.</summary>
    public IReadOnlyDictionary<string, McpToolMapping> Mappings => _mappings;

    /// <summary>Permanently rejects new calls without interrupting admitted calls.</summary>
    public void StopAccepting()
    {
        lock (_admissionLock)
            _accepting = false;
    }

    /// <summary>
    /// Waits for the in-flight count to reach zero. Call StopAccepting first to keep
    /// the generation idle. Cancellation only stops this caller's wait.
    /// </summary>
    public Task DrainAsync(CancellationToken cancellationToken = default)
    {
        Task drained;
        lock (_admissionLock)
        {
            if (_inFlight == 0)
                return Task.CompletedTask;

            _drained ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            drained = _drained.Task;
        }

        return drained.WaitAsync(cancellationToken);
    }

    /// <summary>
    /// Invokes a registered public tool. The arguments are passed to the MCP session
    /// without mutation; the returned JSON document is the session result unchanged.
    /// </summary>
    public Task<System.Text.Json.JsonDocument> InvokeAsync(
        string publicToolName,
        JsonObject arguments,
        CancellationToken cancellationToken = default)
    {
        lock (_admissionLock)
        {
            if (!_accepting)
                throw new InvalidOperationException("This MCP router generation is no longer accepting tool calls.");

            _inFlight++;
        }

        // Keep validation and session dispatch synchronous until the task owns the release.
        try
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(publicToolName);
            ArgumentNullException.ThrowIfNull(arguments);

            if (!_mappings.TryGetValue(publicToolName, out var mapping))
                throw new KeyNotFoundException($"MCP tool '{publicToolName}' is not registered.");

            if (!_sessions.TryGetValue(mapping.ServerId, out var session))
                throw new InvalidOperationException(
                    $"MCP server '{mapping.ServerId}' is not registered or is unavailable.");

            return AwaitAndReleaseAsync(session.CallToolAsync(mapping.OriginalToolName, arguments, cancellationToken));
        }
        catch
        {
            Release();
            throw;
        }
    }

    private async Task<System.Text.Json.JsonDocument> AwaitAndReleaseAsync(Task<System.Text.Json.JsonDocument> call)
    {
        try
        {
            return await call.ConfigureAwait(false);
        }
        finally
        {
            Release();
        }
    }

    private void Release()
    {
        lock (_admissionLock)
        {
            if (--_inFlight == 0)
            {
                _drained?.TrySetResult();
                _drained = null;
            }
        }
    }
}
