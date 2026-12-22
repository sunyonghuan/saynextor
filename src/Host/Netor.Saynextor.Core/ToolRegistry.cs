using System.Text.Json.Nodes;
using Netor.Saynextor.PluginRuntime;

namespace Netor.Saynextor.Core;

/// <summary>
/// Host-level, always-on owner of tools plugins that must be ready before a voice session starts
/// (today: mcp, whose discovery depends on an external server). The registry keeps the plugin process
/// and its latest catalog; each <see cref="ToolScope"/> borrows the snapshot instead of spawning the
/// plugin per session, so the very first session.tools the Host sends already carries every MCP tool.
/// </summary>
public sealed class ToolRegistry : IDisposable
{
    private sealed class Resident(Plugin plugin, CancellationToken lifetime)
    {
        internal readonly Plugin Plugin = plugin;
        internal readonly CancellationTokenSource Stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        internal PluginPeer? Peer;
        internal long Revision;
        internal Dictionary<string, JsonObject> Items = new();
    }

    private readonly object gate = new();
    private readonly Dictionary<string, Resident> residents = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource lifetime = new();
    private readonly Action<string>? note;

    /// <summary>Raised outside any lock with the plugin id whose catalog changed or went away.</summary>
    public event Action<string>? Changed;

    public ToolRegistry(Action<string>? note = null) => this.note = note;

    /// <summary>Plugins that are kept resident from host startup instead of started per session.</summary>
    public static bool IsResident(string pluginId) => pluginId == "mcp";

    public void Start(Plugin plugin)
    {
        if (!IsResident(plugin.Id) || plugin.Role != "tools") return;
        lock (gate)
        {
            if (residents.ContainsKey(plugin.Id) || lifetime.IsCancellationRequested) return;
            var r = new Resident(plugin, lifetime.Token);
            residents.Add(plugin.Id, r);
            _ = Task.Run(() => Run(r));
        }
    }

    public void Stop(string pluginId)
    {
        Resident? r;
        lock (gate) residents.Remove(pluginId, out r);
        if (r is not null) _ = r.Stop.CancelAsync();
        Changed?.Invoke(pluginId);
    }

    public bool IsReady(string pluginId)
    {
        lock (gate) return residents.TryGetValue(pluginId, out var r) && r.Peer is not null && r.Revision > 0;
    }

    public int Count(string pluginId)
    {
        lock (gate) return residents.TryGetValue(pluginId, out var r) ? r.Items.Count : 0;
    }

    /// <summary>Called by ToolScope under its own gate. Returns copies; never the live dictionary.</summary>
    internal (PluginPeer? Peer, long Revision, Dictionary<string, JsonObject> Items) Snapshot(string pluginId)
    {
        lock (gate)
        {
            if (!residents.TryGetValue(pluginId, out var r)) return (null, 0, new(StringComparer.Ordinal));
            return (r.Peer, r.Revision, new Dictionary<string, JsonObject>(r.Items, StringComparer.Ordinal));
        }
    }

    private async Task Run(Resident s)
    {
        try
        {
            PluginPeer peer;
            try { peer = await Open(s).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException && !s.Stop.IsCancellationRequested)
            {
                await Task.Delay(1000, s.Stop.Token).ConfigureAwait(false);
                peer = await Open(s).ConfigureAwait(false);
            }
            await using (peer.ConfigureAwait(false))
            {
                // A first catalog may have arrived during Open, before IsReady could be true.
                bool notify;
                lock (gate)
                {
                    if (!ReferenceEquals(residents.GetValueOrDefault(s.Plugin.Id), s)) return;
                    s.Peer = peer;
                    notify = s.Revision > 0;
                }
                if (notify) Changed?.Invoke(s.Plugin.Id);
                await peer.Exited.WaitAsync(s.Stop.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception) { }
        finally
        {
            bool failed;
            lock (gate)
            {
                failed = ReferenceEquals(residents.GetValueOrDefault(s.Plugin.Id), s) && !lifetime.IsCancellationRequested;
                if (failed) residents.Remove(s.Plugin.Id);
            }
            if (failed) note?.Invoke("工具插件不可用：" + s.Plugin.Id);
            Changed?.Invoke(s.Plugin.Id);
        }
    }

    private Task<PluginPeer> Open(Resident s) =>
        PluginPeer.OpenAsync(s.Plugin, (f, ct) => Catalog(s, f, ct), s.Stop.Token, enabled: s.Stop.Token);

    private Task<JsonObject> Catalog(Resident s, JsonObject frame, CancellationToken ct)
    {
        if (frame["name"]?.GetValue<string>() != "tools.catalog") throw new RpcFault("unsupported_method");
        var p = frame["payload"]!.AsObject();
        if (frame.ContainsKey("sessionId") || p["revision"] is not JsonValue v || !v.TryGetValue<long>(out long rev) ||
            rev is < 1 or > 9007199254740991 || p["items"] is not JsonArray items) throw new RpcFault("invalid_argument");
        var batch = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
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
        }
        Changed?.Invoke(s.Plugin.Id);
        return Task.FromResult(new JsonObject { ["revision"] = rev });
    }

    private static string Text(JsonObject o, string key) =>
        o[key] is JsonValue v && v.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text)
            ? text : throw new RpcFault("invalid_argument");

    public void Dispose()
    {
        List<Resident> all;
        lock (gate) { all = residents.Values.ToList(); residents.Clear(); }
        _ = lifetime.CancelAsync();
        foreach (var r in all) _ = r.Stop.CancelAsync();
    }
}
