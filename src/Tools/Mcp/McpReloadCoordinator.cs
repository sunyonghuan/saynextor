using System.Collections.Frozen;
using System.Text.Json.Nodes;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Netor.Saynextor.Tools.Mcp;

/// <summary>Stages per-server changes and publishes one complete catalog before switching routing.</summary>
public sealed class McpReloadCoordinator : IAsyncDisposable
{
    /// <summary>
    /// An independently owned server. The router must serve only this catalog; dispose releases
    /// only this server's resources, never a manager shared with another ID.
    /// </summary>
    public sealed class ServerHandle(McpToolCatalogResult catalog, McpToolRouter router, Action dispose)
    {
        public McpToolCatalogResult Catalog { get; } = catalog ?? throw new ArgumentNullException(nameof(catalog));
        public McpToolRouter Router { get; } = router ?? throw new ArgumentNullException(nameof(router));
        /// <summary>True for a handle built from the startup cache: it advertises tools but cannot route yet.</summary>
        public bool FromCache { get; internal init; }
        internal Task? Retirement { get; set; }
        internal Action Dispose { get; } = dispose ?? throw new ArgumentNullException(nameof(dispose));
    }

    /// <summary>Last ACK: the exact published catalog and handles admitted at commit, not live admission.</summary>
    public sealed record Generation(long Revision, McpToolCatalogResult Catalog,
        IReadOnlyDictionary<string, ServerHandle> Servers);

    private readonly McpConfigStore _store;
    private readonly Func<McpConfig, CancellationToken, Task<ServerHandle>> _prepareServer;
    private readonly Func<long, McpToolCatalogResult, CancellationToken, Task<bool>> _publishCatalog;
    private readonly Action<McpServerManagerDiagnostic> _reportDiagnostic;
    private readonly Action<Generation>? _onCommitted;
    // Startup cache (data/mcp/catalog-cache.json). A server without a live handle is first published
    // from its cached catalog so the Host sees the tools at once; the real connection is then made in
    // the background. Once live, a handle is never replaced by a cached one.
    private readonly string? _cacheRoot;
    private int _refreshing;
    private readonly object _loadGate = new();
    private readonly SemaphoreSlim _applyGate = new(1, 1);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Lazy<Task> _dispose;

    // An ID keeps its lifetime across edits and invalid files, but not across removal/disable.
    // Even a delete followed by re-add while an ACK is pending must not revive the old router.
    private sealed record DesiredServer(McpConfig? Config, object Lifetime);
    private Dictionary<string, DesiredServer>? _desired;
    private Dictionary<string, DesiredServer> _running = new(StringComparer.Ordinal);
    private bool _stopping;
    private sealed record State(Generation Ack, IReadOnlyDictionary<string, ServerHandle> Admitted);
    private State _state = new(new Generation(0, McpToolCatalog.Create([]), FrozenDictionary<string, ServerHandle>.Empty),
        FrozenDictionary<string, ServerHandle>.Empty);
    private long _revision;

    /// <summary>
    /// prepareServer borrows a read-only config and transfers a fresh handle on success; it cleans
    /// up partial starts on failure. publishCatalog returns true only for this revision's ACK, not
    /// for a successful write. onCommitted observes the atomic swap and cannot veto it.
    /// </summary>
    public McpReloadCoordinator(McpConfigStore store,
        Func<McpConfig, CancellationToken, Task<ServerHandle>> prepareServer,
        Func<long, McpToolCatalogResult, CancellationToken, Task<bool>> publishCatalog,
        Action<McpServerManagerDiagnostic> reportDiagnostic, Action<Generation>? onCommitted = null,
        string? cacheRoot = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _prepareServer = prepareServer ?? throw new ArgumentNullException(nameof(prepareServer));
        _publishCatalog = publishCatalog ?? throw new ArgumentNullException(nameof(publishCatalog));
        _reportDiagnostic = reportDiagnostic ?? throw new ArgumentNullException(nameof(reportDiagnostic));
        _onCommitted = onCommitted;
        _cacheRoot = string.IsNullOrWhiteSpace(cacheRoot) ? null : cacheRoot;
        _dispose = new Lazy<Task>(ShutdownAsync);
    }

    public Generation Active => Volatile.Read(ref _state).Ack;

    /// <summary>Live admission snapshot. Revocation also closes routers held by earlier readers.</summary>
    public IReadOnlyDictionary<string, ServerHandle> ActiveServers => Volatile.Read(ref _state).Admitted;

    /// <summary>Cache edits silently. Only removal/disable closes admission immediately.</summary>
    public Task ReloadConfigAsync(CancellationToken cancellationToken = default)
    {
        lock (_loadGate)
        {
            ObjectDisposedException.ThrowIf(_stopping, this);
            cancellationToken.ThrowIfCancellationRequested();
            var desired = new Dictionary<string, DesiredServer>(StringComparer.Ordinal);
            try
            {
                foreach (var config in _store.LoadAll())
                    if (config.Enabled) desired.Add(config.Id, Entry(config.Id, config));

                // A present but unreadable file is not a deletion. Never start from invalid data.
                foreach (var diagnostic in _store.LastLoadDiagnostics)
                {
                    var id = Path.GetFileNameWithoutExtension(diagnostic.FileName);
                    desired.TryAdd(id, Entry(id, null));
                }
            }
            catch (Exception)
            {
                // An incomplete directory scan must not replace the last desired snapshot.
                // An incomplete directory scan must not replace the last desired snapshot.
                return Task.CompletedTask;
            }

            cancellationToken.ThrowIfCancellationRequested();
            _desired = desired;
            Dictionary<string, ServerHandle>? remaining = null;
            foreach (var (id, server) in _state.Admitted)
            {
                if (desired.ContainsKey(id)) continue;
                remaining ??= new Dictionary<string, ServerHandle>(_state.Admitted, StringComparer.Ordinal);
                remaining.Remove(id);
                Retire(id, server);
            }
            if (remaining is not null)
                Volatile.Write(ref _state, _state with { Admitted = remaining.ToFrozenDictionary(StringComparer.Ordinal) });
            if (_cacheRoot is not null)
                foreach (var id in _state.Admitted.Keys)
                    if (!desired.ContainsKey(id)) McpCatalogCache.Remove(_cacheRoot, id);
        }
        return Task.CompletedTask;
    }

    private DesiredServer Entry(string id, McpConfig? config) =>
        new(config, _desired?.GetValueOrDefault(id)?.Lifetime ?? new object());

    // Called under _loadGate. A normal edit during Apply belongs to the next snapshot.
    private bool StillEnabled(string id, DesiredServer entry) =>
        _desired?.GetValueOrDefault(id)?.Lifetime == entry.Lifetime;

    /// <summary>Apply one snapshot. True means the complete catalog was acknowledged.</summary>
    public async Task<bool> ApplyAsync(CancellationToken cancellationToken = default)
    {
        CancellationTokenSource linked;
        Task admission;
        lock (_loadGate)
        {
            ObjectDisposedException.ThrowIf(_stopping, this);
            linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
            admission = _applyGate.WaitAsync(linked.Token);
        }

        using (linked)
        {
            await admission.ConfigureAwait(false);
            try
            {
                Dictionary<string, DesiredServer>? desired;
                lock (_loadGate) desired = _desired;
                linked.Token.ThrowIfCancellationRequested();
                return desired is not null && await ApplySnapshotAsync(desired, Active, linked.Token).ConfigureAwait(false);
            }
            finally { _applyGate.Release(); }
        }
    }

    private async Task<bool> ApplySnapshotAsync(Dictionary<string, DesiredServer> desired,
        Generation previous, CancellationToken token)
    {
        var servers = new Dictionary<string, ServerHandle>(StringComparer.Ordinal);
        var configs = new Dictionary<string, DesiredServer>(StringComparer.Ordinal);
        var prepared = new Dictionary<string, ServerHandle>(StringComparer.Ordinal);
        var cleanup = new List<Task>();
        bool committed = false;
        try
        {
            foreach (var (id, entry) in desired.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                lock (_loadGate)
                    if (!StillEnabled(id, entry)) continue;

                // Keep the actual running config on fallback, so a later Apply retries the edit.
                var running = _running.GetValueOrDefault(id);
                var admitted = ActiveServers.GetValueOrDefault(id);
                bool reusable = admitted is not null && !admitted.FromCache && running?.Lifetime == entry.Lifetime &&
                    (entry.Config is null || running.Config is not null && SameConfig(running.Config, entry.Config));
                // Startup cache: advertise the last known catalog immediately, before any network I/O.
                // The background refresh (ScheduleRefresh) then connects for real and swaps the handle.
                if (admitted is null && entry.Config is not null && TryFromCache(id) is { } seeded)
                {
                    prepared.Add(id, seeded);
                    servers.Add(id, seeded);
                    configs.Add(id, entry);
                    continue;
                }
                if (entry.Config is { } config && !reusable)
                {
                    try
                    {
                        var candidate = await _prepareServer(config, token).ConfigureAwait(false)
                            ?? throw new InvalidDataException();
                        prepared.Add(id, candidate); // Own it before validation or cancellation.
                        token.ThrowIfCancellationRequested();
                        ValidateCandidate(id, candidate);
                        Persist(id, candidate.Catalog);
                        servers.Add(id, candidate);
                        configs.Add(id, entry);
                        continue;
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                    catch (Exception)
                    {
                        token.ThrowIfCancellationRequested();
                        Report("server_start_or_discovery_failed", id);
                        if (prepared.Remove(id, out var failed))
                            await Retire(id, failed).ConfigureAwait(false);
                        // Keep the previous (cached) handle if it is still admitted, so a transient
                        // connection failure does not make the tools vanish; ScheduleRefresh retries.
                        if (admitted is not null) { servers.Add(id, admitted); configs.Add(id, running!); }
                    }
                }
                if (reusable)
                {
                    servers.Add(id, admitted!);
                    configs.Add(id, running!);
                }
            }

            // Called under _loadGate. Only subtract revoked lifetimes: edits and re-adds
            // belong to the next Apply, never to a corrective publication.
            bool PruneRevoked()
            {
                int before = servers.Count;
                foreach (var (id, entry) in configs.ToArray())
                {
                    if (!_stopping && StillEnabled(id, entry)) continue;
                    Retire(id, servers[id]);
                    servers.Remove(id);
                    configs.Remove(id);
                }
                return servers.Count != before;
            }

            bool first = true;
            while (true)
            {
                lock (_loadGate) PruneRevoked();
                token.ThrowIfCancellationRequested();
                if (first && committed is false && Active.Revision > 0 && SameCatalog(Active.Catalog, MergeCatalog(servers)) &&
                    servers.Values.All(h => !h.FromCache))
                {
                    // Only live handles replaced cached ones and the advertised catalog is unchanged:
                    // the Host already has this exact list, so no new revision is needed.
                    lock (_loadGate)
                    {
                        // Recheck admission after comparing snapshots: disable can race discovery.
                        if (!PruneRevoked())
                        {
                            foreach (var (id, server) in previous.Servers)
                                if (servers.GetValueOrDefault(id) != server) server.Router.StopAccepting();
                            _running = new Dictionary<string, DesiredServer>(configs, StringComparer.Ordinal);
                            var same = new Generation(Active.Revision, Active.Catalog, servers.ToFrozenDictionary(StringComparer.Ordinal));
                            Volatile.Write(ref _state, new State(same, same.Servers));
                            // Transfer ownership even without a new ACK. Finally retires only superseded handles.
                            committed = true;
                            return true;
                        }
                    }
                }
                first = false;
                long revision = checked(++_revision);
                var catalog = MergeCatalog(servers);
                token.ThrowIfCancellationRequested();
                if (!await _publishCatalog(revision, catalog, token).ConfigureAwait(false))
                {
                    token.ThrowIfCancellationRequested();
                    Report("catalog_publish_failed");
                    return false;
                }

                // ACK is irreversible. Keep the exact payload, but admit only surviving
                // lifetimes. Each pending correction removes at least one more server.
                Generation next;
                bool pending;
                lock (_loadGate)
                {
                    pending = PruneRevoked() && !_stopping;
                    next = new Generation(revision, catalog, servers.ToFrozenDictionary(StringComparer.Ordinal));
                    if (!committed)
                        foreach (var (id, server) in previous.Servers)
                            if (servers.GetValueOrDefault(id) != server) server.Router.StopAccepting();
                    _running = new Dictionary<string, DesiredServer>(configs, StringComparer.Ordinal);
                    Volatile.Write(ref _state, new State(next, next.Servers));
                    committed = true;
                }
                try { _onCommitted?.Invoke(next); }
                catch (Exception) { Report("catalog_observer_failed"); }
                if (!pending)
                {
                    ScheduleRefresh(servers.Values.Any(h => h.FromCache));
                    return true;
                }

                // After ACK the correction belongs to the coordinator, not the caller.
                token = _shutdown.Token;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            token.ThrowIfCancellationRequested();
            Report("catalog_publish_failed");
            return false;
        }
        finally
        {
            // Never cancel a drain. Rollback owns only fresh handles; commit additionally owns
            // superseded handles. A retained fallback must not be stopped by either path.
            foreach (var (id, server) in prepared)
                if (!committed || servers.GetValueOrDefault(id) != server)
                    cleanup.Add(Retire(id, server));
            if (committed)
                foreach (var (id, server) in previous.Servers)
                    if (servers.GetValueOrDefault(id) != server)
                        cleanup.Add(Retire(id, server));
            await Task.WhenAll(cleanup).ConfigureAwait(false);
        }
    }

    /// <summary>Builds a sessionless handle from the startup cache, or null when there is no usable entry.</summary>
    private ServerHandle? TryFromCache(string id)
    {
        if (_cacheRoot is null || McpCatalogCache.Load(_cacheRoot, id) is not { Items.Count: > 0 } cached) return null;
        var mappings = new Dictionary<string, McpToolMapping>(StringComparer.Ordinal);
        foreach (var item in cached.Items)
            if (McpToolCatalog.DecodePublicLocal(item.Name) is var (serverId, tool) && serverId == id)
                mappings[item.Name] = new McpToolMapping(serverId, tool);
        if (mappings.Count != cached.Items.Count) return null;
        var catalog = new McpToolCatalogResult(cached.Items, mappings.ToFrozenDictionary(StringComparer.Ordinal), FrozenSet<string>.Empty);
        return new ServerHandle(catalog, new McpToolRouter(catalog, FrozenDictionary<string, IMcpToolSession>.Empty), () => { }) { FromCache = true };
    }

    /// <summary>Persists a freshly discovered catalog so the next start can publish it without connecting.</summary>
    private void Persist(string id, McpToolCatalogResult catalog)
    {
        // The revision in the cache is informational only: each worker start renumbers from 1.
        if (_cacheRoot is null) return;
        McpCatalogCache.Save(_cacheRoot, id, 1, catalog.Items);
    }

    // A cached handle advertises tools but cannot route. Retry the live connection in the background
    // (at most one retry loop at a time) until a real handle replaces it or the server goes away.
    private void ScheduleRefresh(bool needed)
    {
        if (!needed || _cacheRoot is null || _stopping) return;
        if (Interlocked.Exchange(ref _refreshing, 1) != 0) return;
        _ = Task.Run(async () =>
        {
            try
            {
                var token = _shutdown.Token;
                int delay = 500;
                while (!_stopping && ActiveServers.Values.Any(h => h.FromCache))
                {
                    await Task.Delay(delay, token).ConfigureAwait(false);
                    await ApplyAsync(token).ConfigureAwait(false);
                    delay = Math.Min(30000, delay * 2);
                }
            }
            catch (Exception) { /* The next config change or reload retries. */ }
            finally { Interlocked.Exchange(ref _refreshing, 0); }
        });
    }

    private static bool SameCatalog(McpToolCatalogResult left, McpToolCatalogResult right)
    {
        if (left.Items.Count != right.Items.Count) return false;
        var a = left.Items.OrderBy(i => i.Name, StringComparer.Ordinal).ToArray();
        var b = right.Items.OrderBy(i => i.Name, StringComparer.Ordinal).ToArray();
        return a.Zip(b).All(pair => pair.First.Name == pair.Second.Name && pair.First.Description == pair.Second.Description &&
            JsonNode.DeepEquals(pair.First.InputSchema, pair.Second.InputSchema));
    }

    private static bool SameConfig(McpConfig left, McpConfig right) =>
        left.Version == right.Version && left.Id == right.Id && left.Enabled == right.Enabled &&
        left.DisplayName == right.DisplayName && left.Transport == right.Transport &&
        left.Command == right.Command && left.WorkingDirectory == right.WorkingDirectory &&
        left.Url == right.Url && left.Authorization == right.Authorization &&
        left.Arguments.SequenceEqual(right.Arguments, StringComparer.Ordinal) &&
        left.Environment.Count == right.Environment.Count &&
        left.Environment.All(pair => right.Environment.TryGetValue(pair.Key, out var value) && value == pair.Value);

    private static void ValidateCandidate(string id, ServerHandle server)
    {
        var catalog = server.Catalog;
        if (catalog.RejectedServers.Count != 0 || catalog.Items.Count != catalog.Mappings.Count ||
            catalog.Mappings.Count != server.Router.Mappings.Count)
            throw new InvalidDataException();

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in catalog.Items)
        {
            if (!names.Add(item.Name) || item.InputSchema is null || item.Description is null ||
                !catalog.Mappings.TryGetValue(item.Name, out var mapping) || mapping.ServerId != id ||
                            item.Name != McpToolCatalog.EncodePublicLocal(id, mapping.OriginalToolName) ||
                server.Router.Mappings.GetValueOrDefault(item.Name) != mapping)
                throw new InvalidDataException();
        }
    }

    private static McpToolCatalogResult MergeCatalog(Dictionary<string, ServerHandle> servers)
    {
        var items = new List<McpToolCatalogItem>();
        var mappings = new Dictionary<string, McpToolMapping>(StringComparer.Ordinal);
        foreach (var server in servers.Values)
        {
            foreach (var item in server.Catalog.Items)
            {
                items.Add(item with { InputSchema = item.InputSchema.DeepClone() });
                mappings.Add(item.Name, server.Catalog.Mappings[item.Name]);
            }
        }
        return new McpToolCatalogResult(items.AsReadOnly(), mappings.ToFrozenDictionary(StringComparer.Ordinal),
            FrozenSet<string>.Empty);
    }

    // Revocation, rollback, replacement and shutdown can all encounter the same handle.
    // Stop synchronously; never run user disposal code on the scan thread or under the lock.
    private Task Retire(string id, ServerHandle server)
    {
        lock (_loadGate)
        {
            server.Router.StopAccepting();
            return server.Retirement ??= Task.Run(async () =>
            {
                try
                {
                    await server.Router.DrainAsync().ConfigureAwait(false);
                    server.Dispose();
                }
                catch (Exception) { Report("server_dispose_failed", id); }
            });
        }
    }

    private void Report(string code, string? id = null)
    {
        try { _reportDiagnostic(new McpServerManagerDiagnostic(code, id)); }
        catch (Exception) { /* Diagnostics cannot change ownership or prevent cleanup. */ }
    }

    public ValueTask DisposeAsync() => new(_dispose.Value);

    private async Task ShutdownAsync()
    {
        lock (_loadGate)
        {
            _stopping = true;
            foreach (var server in _state.Admitted.Values) server.Router.StopAccepting();
            Volatile.Write(ref _state, _state with { Admitted = FrozenDictionary<string, ServerHandle>.Empty });
        }
        try { await _shutdown.CancelAsync().ConfigureAwait(false); }
        catch (AggregateException) { Report("reload_cancel_failed"); }

        await _applyGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await Task.WhenAll(Active.Servers.Select(pair => Retire(pair.Key, pair.Value))).ConfigureAwait(false);
            _desired = null;
            _running.Clear();
        }
        finally
        {
            _applyGate.Dispose();
            _shutdown.Dispose();
        }
    }
}
