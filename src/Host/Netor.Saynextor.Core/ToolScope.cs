using System.Text.Json.Nodes;
using Netor.Saynextor.PluginRuntime;

namespace Netor.Saynextor.Core;

// One scope per provider pipe/session. No RPC awaits under gate.
internal sealed class ToolScope(string session, CancellationToken lifetime, PluginEventBridge events, Action<string> note,
    ToolRegistry? registry = null)
{
    private sealed class Source(Plugin plugin, CancellationToken token)
    {
        internal readonly Plugin Plugin = plugin;
        internal CancellationTokenSource Stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        internal PluginPeer? Peer;
        internal long Revision;
        internal Dictionary<string, JsonObject> Items = new();
        /// <summary>Borrowed from the host-level registry: the process outlives this scope.</summary>
        internal bool Resident;
    }

    private sealed record Call(string Name, JsonObject Args, Task<JsonObject> Result);
    private readonly object gate = new();
    private readonly Dictionary<string, Source> sources = new();
    private readonly Dictionary<string, Call> calls = new();
    private readonly List<Task> workers = new();
    private readonly HashSet<string> disabled = new();
    private Dictionary<string, JsonObject> confirmed = new();
    private PluginPeer? provider;
    private long revision = 1;
    private int invokes;
    public int InvokeCount { get { lock (gate) return invokes; } }
    private bool syncing;
    private bool dirty; // a catalog change arrived while a sync was in flight
    private Action<string>? registryChanged; // wired on first resident Enable
    // Registry subscription is wired lazily on first Enable of a resident (C# primary constructors
    // cannot carry instance initialisers that reference other instance members).
    private readonly JsonObject hangup = JsonNode.Parse("""
        {"name":"host.hangup","description":"仅在用户明确要求结束当前通话时挂断。","inputSchema":{"type":"object","properties":{},"additionalProperties":false}}
        """)!.AsObject();

    public void Enable(Plugin plugin, bool enabled)
    {
        lock (gate)
        {
            if (plugin.Role != "tools" || plugin.Id == "host" || lifetime.IsCancellationRequested) return;
            registry?.Start(plugin); // a resident that was stopped earlier is restarted on re-enable
            if (!enabled)
            {
                disabled.Add(plugin.Id);
                if (sources.Remove(plugin.Id, out var old))
                {
                    if (!old.Resident)
                    {
                        _ = old.Stop.CancelAsync();
                        if (old.Peer != null) events.Remove(old.Peer);
                    }
                    if (old.Peer != null) Changed();
                }
                return;
            }
            if (sources.ContainsKey(plugin.Id)) return;
            disabled.Remove(plugin.Id);
            if (registry is not null && ToolRegistry.IsResident(plugin.Id))
            {
                if (registryChanged is null)
                {
                    registryChanged = id => Task.Run(() => OnRegistryChanged(id));
                    registry.Changed += registryChanged;
                }
                // Resident: borrow the registry's live catalog and peer. No process is started here,
                // so the first snapshot after Attach already contains this plugin's tools.
                var (peer, rev, items) = registry.Snapshot(plugin.Id);
                var borrowed = new Source(plugin, lifetime)
                {
                    Resident = true, Peer = peer, Revision = rev, Items = items
                };
                sources.Add(plugin.Id, borrowed);
                if (peer != null) Changed();
                return;
            }
            ToolsLog($"Enable spawn {plugin.Id} registry={(registry is null ? "null" : "set")}");
            var source = new Source(plugin, lifetime);
            sources.Add(plugin.Id, source);
            workers.Add(Task.Run(() => Run(source)));
        }
    }

    // Registry callback (outside gate). Refresh the borrowed snapshot; a peer loss drops the source.
    private void OnRegistryChanged(string pluginId)
    {
        bool changed = false, lost = false;
        lock (gate)
        {
            if (!sources.TryGetValue(pluginId, out var s) || !s.Resident) return;
            if (lifetime.IsCancellationRequested) return;
            var (peer, rev, items) = registry!.Snapshot(pluginId);
            if (peer is null) { sources.Remove(pluginId); lost = true; }
            else
            {
                s.Peer = peer; s.Revision = rev; s.Items = items;
                changed = true;
            }
        }
        if (changed || lost) Changed();
    }

    private const int OpenRetryDelayMs = 1000;
    private async Task Run(Source s)
    {
        try
        {
            // A tools plugin that is still starting (e.g. mcp reading its catalog cache) may miss the
            // 5s handshake once. One retry keeps a slow start from disabling the plugin for the session.
            PluginPeer peer;
            try { peer = await Open(s); }
            catch (Exception ex) when (ex is not OperationCanceledException && !s.Stop.IsCancellationRequested)
            {
                await Task.Delay(OpenRetryDelayMs, s.Stop.Token);
                peer = await Open(s);
            }
            await using (peer.ConfigureAwait(false))
            {
                lock (gate)
                {
                    s.Stop.Token.ThrowIfCancellationRequested();
                    s.Peer = peer;
                    if (s.Revision != 0) Changed();
                }
                await peer.Exited.WaitAsync(s.Stop.Token);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception) { /* A failed tool must not close the voice session. */ }
        finally
        {
            bool failed;
            lock (gate)
            {
                failed = sources.GetValueOrDefault(s.Plugin.Id) == s && !lifetime.IsCancellationRequested;
                if (failed)
                {
                    sources.Remove(s.Plugin.Id);
                    Changed();
                }
            }
            if (failed) { ToolsLog($"Run failed {s.Plugin.Id}"); note("工具插件不可用：" + s.Plugin.Id); }
        }
    }

    private Task<PluginPeer> Open(Source s) =>
        PluginPeer.OpenAsync(s.Plugin, (f, ct) => Catalog(s, f, ct),
            s.Stop.Token, subscriptions: events, enabled: s.Stop.Token);

    public Task Drain()
    {
        lock (gate)
        {
            if (registryChanged is not null) registry?.Changed -= registryChanged;
            return Task.WhenAll(workers);
        }
    }

    private static string Text(JsonObject o, string key) =>
        o[key] is JsonValue v && v.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text)
            ? text : throw new RpcFault("invalid_argument");

    private Task<JsonObject> Catalog(Source s, JsonObject frame, CancellationToken ct)
    {
        if (Text(frame, "name") != "tools.catalog") throw new RpcFault("unsupported_method");
        var p = frame["payload"]!.AsObject();
        if (frame.ContainsKey("sessionId") || p["revision"] is not JsonValue v || !v.TryGetValue<long>(out long rev) ||
            rev is < 1 or > 9007199254740991 || p["items"] is not JsonArray items) throw new RpcFault("invalid_argument");
        Dictionary<string, JsonObject> batch = new();
        foreach (var node in items)
        {
            if (node is not JsonObject item || item["inputSchema"] is not JsonObject schema || !ToolSchema.Valid(schema))
                throw new RpcFault("invalid_argument");
            string local = Text(item, "name"), name = s.Plugin.Id + "." + local;
            if (!char.IsAsciiLetter(local[0]) || local.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_') ||
                !batch.TryAdd(name, new() { ["name"] = name, ["description"] = Text(item, "description"), ["inputSchema"] = schema.DeepClone() }))
                throw new RpcFault("invalid_argument");
        }
        lock (gate)
        {
            ct.ThrowIfCancellationRequested();
            if (s.Stop.IsCancellationRequested) throw new RpcFault("tool_disabled");
            if (rev <= s.Revision) throw new RpcFault("conflict");
            s.Revision = rev;
            s.Items = batch;
            if (s.Peer != null) Changed();
        }
        return Task.FromResult(new JsonObject { ["revision"] = rev });
    }

    public void ReportCount()
    {
        lock (gate)
            if (!lifetime.IsCancellationRequested)
                events.Count(session, 1 + sources.Values.Where(s => s.Peer != null).Sum(s => s.Items.Count));
    }

    private void Changed()
    {
        revision++;
        ReportCount();
        Schedule();
    }

    // Called under gate. A change that lands while a sync is in flight must not be dropped:
    // the running Sync picks it up (dirty) and re-sends the newest snapshot before exiting.
    private void Schedule()
    {
        if (provider == null || lifetime.IsCancellationRequested) return;
        if (syncing) { dirty = true; return; }
        syncing = true;
        workers.Add(Task.Run(() => Sync(provider)));
    }

    public Task Attach(PluginPeer peer)
    {
        lock (gate)
        {
            provider = peer;
            syncing = true;
        }
        return Sync(peer);
    }

    // Provider（MOSS/Aliyun）在启动窗口内把 session.tools 排进会话主循环，等会话建立（Connect/Attach/Voice/Instructions/Tools/Device）
    // 后才回 ACK，耗时可达数秒；等待预算必须覆盖整个启动阶段（与 session.start 的 30 秒一致），否则启动期间到达的目录会被误判失败。
    // 失败时按 750ms 退避重发同一目录（最多 2 次），连续失败才提示“下次通话生效”。
    private const int AckBudgetMs = 30000;
    private const int MaxSyncRetries = 2;
    private const int RetryDelayMs = 750;
    private const string UnsyncedNote = "工具目录未同步，部分工具可能需下次通话生效";

    private async Task Sync(PluginPeer peer)
    {
        int failures = 0;
        while (true)
        {
            long rev;
            Dictionary<string, JsonObject> snapshot = new() { ["host.hangup"] = hangup };
            lock (gate)
            {
                rev = revision;
                foreach (var s in sources.Values.Where(s => s.Peer != null))
                    foreach (var item in s.Items) snapshot.Add(item.Key, item.Value);
            }
            ToolsLog($"session.tools sending rev={rev} items={snapshot.Count} plugins=[{string.Join(",", snapshot.Keys.Select(k => k.Split('.')[0]).Distinct())}]");
            Exception? error = null;
            try
            {
                var items = new JsonArray();
                foreach (var key in snapshot.Keys.Order(StringComparer.Ordinal)) items.Add(snapshot[key].DeepClone());
                var ack = await peer.CallAsync("session.tools", new() { ["revision"] = rev, ["items"] = items },
                    timeout: AckBudgetMs, token: lifetime);
                if (ack["revision"]?.GetValue<long>() != rev) throw new InvalidDataException();
                lock (gate) confirmed = snapshot;
                ToolsLog($"session.tools acked rev={rev} items={snapshot.Count}");
            }
            catch (Exception ex) { error = ex; }

            bool backoff = false, giveUp = false;
            lock (gate)
            {
                if (lifetime.IsCancellationRequested) { syncing = false; return; }
                if (revision != rev || dirty) { dirty = false; failures = 0; continue; } // 确认前目录又变了：按最新快照立即重发，旧确认不回滚
                else if (error is null) { syncing = false; return; }
                else if (error is RpcFault { Message: "unsupported_capability" }) { syncing = false; giveUp = true; }
                else if (failures > 0 && error is RpcFault { Message: "conflict" }) { confirmed = snapshot; syncing = false; return; } // 重试时冲突：首次已被采纳，只是回执迟到
                else if (++failures > MaxSyncRetries) { syncing = false; giveUp = true; }
                else backoff = true;
            }
            if (giveUp) { note(UnsyncedNote); ToolsLog($"session.tools giving up rev={rev} error={error?.Message}"); return; }
            if (backoff)
            {
                try { await Task.Delay(RetryDelayMs, lifetime); }
                catch (OperationCanceledException) { lock (gate) { dirty = false; syncing = false; } return; }
            }
        }
    }

    private void ToolsLog(string line)
    {
        try
        {
            var dir = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "data", "diagnostics"));
            using var mutex = new Mutex(false, "Local\\SaynextorToolsLog");
            try { if (!mutex.WaitOne(50)) return; } catch (AbandonedMutexException) { }
            try { File.AppendAllText(Path.Combine(dir.FullName, "tools.log"), $"{DateTime.UtcNow:O} host {line}\n"); }
            finally { mutex.ReleaseMutex(); }
        }
        catch (Exception) { }
    }

    public Task<JsonObject> Request(JsonObject frame, CancellationToken ct, bool started)
    {
        long until = Environment.TickCount64 + frame["timeoutMs"]!.GetValue<int>();
        if (Text(frame, "name") != "tool.request") throw new RpcFault("unsupported_method");
        if (!started || frame["sessionId"]?.GetValue<string>() != session) throw new RpcFault("stale_session");
        var p = frame["payload"]!.AsObject();
        string id = Text(p, "callId"), name = Text(p, "name");
        if (p["arguments"] is not JsonObject args) throw new RpcFault("invalid_argument");
        lock (gate)
        {
            if (calls.TryGetValue(id, out var old))
            {
                if (old.Name != name || !JsonNode.DeepEquals(old.Args, args)) throw new RpcFault("conflict");
                if (name == "host.hangup") return old.Result;
            }
            if (lifetime.IsCancellationRequested) throw new RpcFault("stale_session");
            ct.ThrowIfCancellationRequested();
            string owner = name.Split('.')[0];
            if (disabled.Contains(owner)) throw new RpcFault("tool_disabled");
            if (old != null) return old.Result;
            if (calls.Count >= 4096) throw new RpcFault("busy");
            if (!confirmed.TryGetValue(name, out var item)) throw new RpcFault("tool_not_found");
            Task<JsonObject> result;
            if (name == "host.hangup")
            {
                if (args.Count != 0) throw new RpcFault("invalid_argument");
                result = Task.FromResult(new JsonObject { ["callId"] = id, ["value"] = new JsonObject { ["accepted"] = true } });
            }
            else
            {
                if (!sources.TryGetValue(owner, out var source) || source.Items.GetValueOrDefault(name) != item || source.Peer == null)
                    throw new RpcFault("tool_not_found");
                if (!ToolSchema.Accepts(item["inputSchema"]!.AsObject(), args)) throw new RpcFault("invalid_argument");
                result = Invoke(source, id, name[(owner.Length + 1)..], args, until, ct);
                invokes++;
            }
            calls.Add(id, new(name, args, result));
            return result;
        }
    }

    private async Task<JsonObject> Invoke(Source source, string id, string local, JsonObject args, long until, CancellationToken ct)
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct, source.Resident ? default : source.Stop.Token);
        try
        {
            var body = new JsonObject { ["name"] = local, ["callId"] = id, ["arguments"] = args.DeepClone() };
            var left = until - Environment.TickCount64 - 5;
            if (left < 1) throw new RpcFault("timeout");
            var reply = await source.Peer!.CallAsync("tool.invoke", body, session, (int)left, cancel.Token);
            if (Text(reply, "callId") != id || !reply.ContainsKey("value")) throw new RpcFault("protocol_error");
            return new() { ["callId"] = id, ["value"] = reply["value"]?.DeepClone() };
        }
        catch (TimeoutException) { throw new RpcFault("timeout"); }
        finally
        {
            if (!source.Resident && source.Stop.IsCancellationRequested) throw new RpcFault(lifetime.IsCancellationRequested ? "stale_session" : "tool_disabled");
        }
    }
}
