using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Netor.Saynextor.PluginRuntime;

public sealed class RpcFault(string code) : Exception(code) { }

public sealed partial class PluginPeer : IAsyncDisposable
{
    private const int Limit = 1 << 20;
    private const long Max = 9007199254740991;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly Process process;
    private readonly CancellationTokenSource lifetime = new();
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<bool> ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object gate = new();
    private readonly Dictionary<string, Pending> pending = new();
    private readonly Dictionary<string, CancellationTokenSource> incoming = new();
    private readonly Dictionary<string, long> sequences = new();
    private long received, sent;
    private int closing;
    private long shutdownDeadline;
    public Plugin Manifest { get; }
    public string InstanceId { get; } = Guid.NewGuid().ToString("N");
    public Task<bool> Exited => ended.Task;
    public event Action<PluginPeer, JsonObject>? Notification;
    public Func<JsonObject, CancellationToken, Task<JsonObject>>? Handler { get; init; }
    private readonly JsonArray capabilities = new();

    private PluginPeer(Plugin plugin, Process child)
    {
        Manifest = plugin;
        process = child;
    }

    public static async Task<PluginPeer> OpenAsync(Plugin plugin,
        Func<JsonObject, CancellationToken, Task<JsonObject>>? handler = null, CancellationToken token = default,
        IPluginSubscriptions? subscriptions = null, CancellationToken enabled = default,
        Action<PluginPeer, JsonObject>? notification = null)
    {
        token.ThrowIfCancellationRequested();
        var path = Path.GetFullPath(plugin.EntryPath);
        var child = Process.Start(new ProcessStartInfo(path)
        {
            WorkingDirectory = Path.GetDirectoryName(path)!, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = Utf8, StandardOutputEncoding = Utf8, StandardErrorEncoding = Utf8
        }) ?? throw new RpcFault("plugin_exited");
        var peer = new PluginPeer(plugin, child) { Handler = handler };
        peer.subscriptions = subscriptions;
        peer.enabled = enabled;
        peer.Notification += notification;
        _ = Task.Run(peer.Supervise);
        try
        {
            await peer.ready.Task.WaitAsync(TimeSpan.FromSeconds(5), token).ConfigureAwait(false);
            return peer;
        }
        catch
        {
            peer.lifetime.Cancel();
            if (!await peer.Exited.ConfigureAwait(false) && plugin.Role == "animation") throw new RpcFault("exit_unconfirmed");
            throw;
        }
    }

    private async Task Supervise()
    {
        bool exited = false;
        try
        {
            var ct = lifetime.Token;
            var tasks = new[] { Task.Run(Read), Task.Run(Write), Task.Run(Pulse),
                Task.Run(() => process.StandardError.BaseStream.CopyToAsync(Stream.Null, ct)) };
            foreach (var t in tasks)
                _ = t.ContinueWith(f => { _ = f.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
            var finished = await Task.WhenAny(tasks[0], tasks[1], tasks[2], process.WaitForExitAsync(ct), Task.Delay(Timeout.Infinite, ct));
            // A malformed or incompatible hello is not a transient child exit.
            if (Manifest.Role == "animation" && finished == tasks[0] && finished.IsFaulted &&
                finished.Exception?.GetBaseException() is InvalidDataException or InvalidOperationException
                    or System.Text.Json.JsonException or FormatException)
                ready.TrySetException(new InvalidDataException("Invalid animation handshake"));
        }
        finally
        {
            lifetime.Cancel();
            subscriptions?.Remove(this);
            ready.TrySetException(new RpcFault("plugin_exited"));
            lock (gate)
                foreach (var r in pending.Values) r.Done.TrySetException(new RpcFault("plugin_exited"));
            try
            {
                // EOF can precede native process exit. Reuse the shutdown budget,
                // never start a second grace period after a timeout.
                long left = Volatile.Read(ref shutdownDeadline) - Environment.TickCount64;
                if (left > 0 && !process.HasExited)
                {
                    using var grace = new CancellationTokenSource((int)Math.Min(3000L, left));
                    try { await process.WaitForExitAsync(grace.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { }
                }
                if (!process.HasExited) process.Kill(true);
            }
            catch { try { process.Kill(); } catch { } }
            try { exited = process.WaitForExit(2500); } catch { }
            ended.TrySetResult(exited);
            process.Dispose();
        }
    }

    private async Task Pulse()
    {
        await ready.Task.WaitAsync(lifetime.Token);
        int missed = 0;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
        while (await timer.WaitForNextTickAsync(lifetime.Token))
        {
            if (Volatile.Read(ref closing) != 0) continue;
            try
            {
                if ((await CallAsync("plugin.ping", new(), timeout: 3000)).Count != 0) return;
                missed = 0;
            }
            catch (TimeoutException) when (++missed < 2) { }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref closing, 1) == 0 && !lifetime.IsCancellationRequested)
        {
            subscriptions?.Remove(this);
            Volatile.Write(ref shutdownDeadline, Environment.TickCount64 + 3000);
            using var deadline = new CancellationTokenSource(3000);
            try
            {
                await CallAsync("plugin.shutdown", new() { ["reason"] = "shutdown" }, timeout: 3000,
                    token: deadline.Token).ConfigureAwait(false);
                await Exited.WaitAsync(deadline.Token).ConfigureAwait(false);
            }
            catch { lifetime.Cancel(); }
        }
        await Exited.ConfigureAwait(false);
    }

    private Task Read() => JsonLines.Read(process.StandardOutput.BaseStream,
        frame => { Route(frame); return true; }, lifetime.Token);

    public bool NeedsSnapshot => Manifest.Role == "animation" && ProtocolMinor >= 1 &&
        capabilities.Any(n => n?.GetValue<string>() == "events.initialSnapshot");
    public bool HasModelsList => ProtocolMinor >= 1 &&
        capabilities.Any(n => n?.GetValue<string>() == "models.list");

    private bool Advertises(string name) => capabilities.Any(n => n?.GetValue<string>() == name);

    // 余额契约：hello 必须同时声明 balance.query 和唯一模式标记，双模式或缺一即不支持。
    // 能力不是授权：这里只决定是否回显交集，describe 的 balance 白名单另行精确校验。
    public bool HasBalanceQuery => ProtocolMinor >= 1 && Advertises("balance.query") &&
        (Advertises("balance.oauth") ^ Advertises("balance.apiKey"));
    public bool BalanceOAuth => HasBalanceQuery && Advertises("balance.oauth");

    // The hello reply echoes only the capabilities this host actually implements.
    private JsonArray AckCapabilities()
    {
        var ack = new JsonArray();
        if (NeedsSnapshot) ack.Add((JsonNode)JsonValue.Create("events.initialSnapshot"));
        if (HasModelsList) ack.Add((JsonNode)JsonValue.Create("models.list"));
        if (HasBalanceQuery)
        {
            ack.Add((JsonNode)JsonValue.Create("balance.query"));
            ack.Add((JsonNode)JsonValue.Create(BalanceOAuth ? "balance.oauth" : "balance.apiKey"));
        }
        return ack;
    }

    // 余额专用白名单：精确匹配契约三行之一，不是整个 configSchema 的授权。
    // 返回 null 表示不支持（未声明、矛盾、未知或超范围），调用方据此禁用入口，不试发。
    public string? ReadBalanceMode(JsonObject description)
    {
        if (!HasBalanceQuery || description["balance"] is not JsonObject balance) return null;
        if (balance.Count != 3) return null;
        // 类型不符按不支持处理，不抛异常：来源不符或快照不合法均整包拒收。
        if (balance["credentialMode"] is not JsonValue cv || !cv.TryGetValue<string>(out var credential) ||
            balance["endpointMode"] is not JsonValue ev || !ev.TryGetValue<string>(out var endpoint))
            return null;
        if (balance["configFields"] is not JsonArray fields) return null;
        var names = new List<string>();
        foreach (var f in fields)
        {
            if (f is not JsonValue fv || !fv.TryGetValue<string>(out var name) ||
                name.Length == 0 || names.Contains(name)) return null;
            names.Add(name);
        }
        bool oauth = BalanceOAuth;
        if (oauth)
        {
            return credential == "oauth" && endpoint == "fixed" && names.Count == 0 ? "oauth" : null;
        }
        if (credential != "apiKey") return null;
        if (endpoint == "fixed" && names.Count == 1 && names[0] == "apiKey") return "apiKey";
        if (endpoint == "custom" && names.Count == 2 && names[0] == "apiKey" && names[1] == "endpoint")
            return "apiKeyCustom";
        return null;
    }
    public int ProtocolMinor { get; private set; }
    private int advertisedMinor;

    public void CheckIdentity(JsonObject body, bool hello)
    {
        // 插件都是本机组件，版本号只作信息展示，不参与身份校验；兼容性由 protocolMajor/protocolMinor 约束。
        if (body["id"]?.GetValue<string>() != Manifest.Id ||
            body["protocolMajor"]?.GetValue<int>() != 1 || body["protocolMinor"]?.GetValue<int>() is not int minor || minor < 0 || (!hello && minor != advertisedMinor) ||
            body["capabilities"] is not JsonArray caps || caps.Any(c => string.IsNullOrEmpty(c?.GetValue<string>())) ||
            (hello ? body["role"]?.GetValue<string>() != Manifest.Role : !JsonNode.DeepEquals(caps, capabilities)))
            throw new InvalidDataException();
        if (hello) (advertisedMinor, ProtocolMinor) = (minor, Math.Min(1, minor));
        if (hello) foreach (var cap in caps) capabilities.Add(cap!.DeepClone());
    }
}
