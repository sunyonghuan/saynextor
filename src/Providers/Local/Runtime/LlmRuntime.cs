using System.Text.Json;
using Madorin.AI.Runtime.Client;
using Madorin.AI.Runtime.Contracts;
using Madorin.AI.Runtime.Contracts.Serialization;
using Madorin.AI.Runtime.Entities;

namespace Netor.Saynextor.Providers.Local.Runtime;

// 一个语音会话独占一个 madorin-cli（Madorin AI Runtime）实例，负责起 Run、读事件、取消与关闭。
internal sealed class LlmRuntime : IAsyncDisposable
{
    // 随包 madorin-cli 的锁定版本；doctor 以此核对，见设计 §5.3。
    public const string CliVersion = "0.1.148";
    private const string ProviderId = "local-llm";
    private const string AgentId = "local-voice";

    private readonly Settings settings;
    private readonly RuntimeClient client;
    private readonly object gate = new();
    private readonly Dictionary<string, RunState> runs = new();
    private readonly CancellationTokenSource lifetime;
    private readonly Task pump;
    private string? sessionId;
    private long lastGsn;

    private sealed class RunState
    {
        public readonly Channel<string> Deltas = Channel.CreateUnbounded<string>();
        public readonly TaskCompletionSource<Fault?> Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private LlmRuntime(Settings settings, RuntimeClient client, CancellationToken token)
    {
        this.settings = settings;
        this.client = client;
        lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        pump = Task.Run(Pump);
    }

    // 随包 CLI 的入口；不存在的 RID 不提供 LLM。
    public static string? Locate()
    {
        string dir = Path.Combine(AppContext.BaseDirectory, "madorin-cli", "bin");
        string name = OperatingSystem.IsWindows() ? "madorin-cli.exe" : "madorin-cli";
        string path = Path.Combine(dir, name);
        return File.Exists(path) ? path : null;
    }

    public static async Task<LlmRuntime> StartAsync(string executable, Settings settings, CancellationToken token)
    {
        string instance = Guid.NewGuid().ToString("N");
        string root = Path.Combine(AppContext.BaseDirectory, "data", "llm");
        string workspace = Path.Combine(root, "workspace");
        string data = Path.Combine(root, "data");
        string logs = Path.Combine(root, "logs");
        Directory.CreateDirectory(workspace);
        Directory.CreateDirectory(data);
        Directory.CreateDirectory(logs);
        var options = new RuntimeClientOptions(
            PipeName: "local-voice-" + instance[..8],
            HostInstanceId: Guid.NewGuid().ToString("N"),
            ConnectTimeout: TimeSpan.FromSeconds(15))
        {
            RuntimeExecutablePath = executable,
            WorkspaceDirectory = workspace,
            DataDirectory = data,
            LogDirectory = logs,
            RuntimeInstanceId = instance,
            StartPolicy = RuntimeStartPolicy.AlwaysStart,
            StartupTimeout = TimeSpan.FromSeconds(15),
            OwnedProcessClosePolicy = OwnedProcessClosePolicy.Shutdown,
            EnableBackgroundHeartbeat = true
        };
        RuntimeClient client;
        try
        {
            client = await RuntimeClient.CreateAsync(options, token);
        }
        catch (RuntimeClientAuthenticationException) { throw new Fault("auth_failed"); }
        catch (OperationCanceledException) { throw; }
        catch (RuntimeClientStartupException) { throw new Fault("internal_error"); }
        catch (RuntimeClientConnectionException) { throw new Fault("network_error"); }
        catch (Exception) { throw new Fault("internal_error"); }
        return new LlmRuntime(settings, client, token);
    }

    private HostProviderConfig Provider()
    {
        string key = string.IsNullOrEmpty(settings.ApiKey) ? "-" : settings.ApiKey;
        return new HostProviderConfig(ProviderId, settings.RuntimeProtocol, settings.BaseUrl, key);
    }

    private NextTurnSelection Selection()
    {
        var agent = new AgentRef(AgentId, "1.0", settings.Instructions, ProviderId, settings.Model, []);
        var options = new ExpertModeOptions(agent);
        return new NextTurnSelection(1, RuntimeMode.Expert, new DefaultSelection(ProviderId, settings.Model),
            options, settings.Instructions, "0");
    }

    // 起一轮 Run；返回 runId。增量通过 ReadAsync 读取。
    public async Task<string> StartTurnAsync(string text, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string key = Guid.NewGuid().ToString("N");
        string? existing;
        lock (gate) existing = sessionId;
        string runId;
        try
        {
            runId = existing == null
                ? await client.StartNewSessionRunAsync(new NewSessionRunRequest(key, key, RuntimeMode.Expert,
                    Selection(), [new TextContentBlock(text)], ProviderConfigs: [Provider()]), token)
                : await client.StartExistingSessionRunAsync(new ExistingSessionRunRequest(existing, key,
                    InputOverride: [new TextContentBlock(text)], ProviderConfigs: [Provider()]), token);
        }
        catch (OperationCanceledException) { throw; }
        catch (RuntimeClientConnectionException) { throw new Fault("network_error"); }
        catch (InvalidOperationException) { throw new Fault("network_error"); }
        catch (InvalidDataException) { throw new Fault("network_error"); }
        catch (RuntimeClientException) { throw new Fault("network_error"); }
        lock (gate) runs[runId] = new RunState();
        return runId;
    }

    // 顺序返回增量文本，直到本轮结束；失败以 Fault 表达。
    public async Task<string?> ReadAsync(string runId, Action<string> onDelta, CancellationToken token)
    {
        RunState state;
        lock (gate) state = runs[runId];
        try
        {
            while (true)
            {
                while (state.Deltas.Reader.TryRead(out var delta))
                {
                    token.ThrowIfCancellationRequested();
                    onDelta(delta);
                }
                var wait = state.Deltas.Reader.WaitToReadAsync(token).AsTask();
                var done = state.Done.Task;
                var first = await Task.WhenAny(wait, done);
                if (first == done && !state.Deltas.Reader.TryPeek(out _))
                {
                    while (state.Deltas.Reader.TryRead(out var tail)) onDelta(tail);
                    var fault = await done;
                    if (fault != null) throw fault;
                    return runId;
                }
            }
        }
        catch (OperationCanceledException) { throw; }
        finally
        {
            lock (gate) runs.Remove(runId);
        }
    }

    public async Task CancelAsync(string runId, CancellationToken token)
    {
        try { await client.CancelRunAsync(runId, token); }
        catch (Exception) { /* 取消失败不阻塞收尾 */ }
    }

    private async Task Pump()
    {
        var token = lifetime.Token;
        try
        {
            await foreach (var envelope in client.ReadEventsAsync(lastGsn, token))
            {
                if (envelope.Gsn != 0 && envelope.Gsn <= lastGsn) continue;
                lastGsn = envelope.Gsn;
                Dispatch(envelope);
                if (envelope.Gsn != 0) await client.AcknowledgeEventsAsync(envelope.Gsn, token);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            // 事件通道终止：本轮及后续等待都以 network_error 收尾。
            lock (gate)
            {
                foreach (var run in runs.Values) run.Done.TrySetResult(new Fault("network_error"));
            }
        }
    }

    private void Dispatch(RuntimeEventEnvelope envelope)
    {
        switch (envelope.MessageType)
        {
            case MessageTypes.RunAccepted:
                {
                    var accepted = JsonSerializer.Deserialize(envelope.Payload, RuntimeJsonContext.Default.RunAcceptedEvent);
                    if (accepted != null && !string.IsNullOrEmpty(accepted.SessionId))
                    {
                        lock (gate) sessionId = accepted.SessionId;
                    }
                    return;
                }
            case MessageTypes.TextDelta:
                {
                    var delta = JsonSerializer.Deserialize(envelope.Payload, RuntimeJsonContext.Default.TextDeltaEvent);
                    if (delta?.Delta is not { Length: > 0 } text) return;
                    lock (gate)
                    {
                        if (runs.TryGetValue(envelope.RunId, out var run)) run.Deltas.Writer.TryWrite(text);
                    }
                    return;
                }
            case MessageTypes.RunCompleted:
                lock (gate)
                    if (runs.TryGetValue(envelope.RunId, out var done)) done.Done.TrySetResult(null);
                return;
            case MessageTypes.RunCancelled:
                lock (gate)
                    if (runs.TryGetValue(envelope.RunId, out var cancelled)) cancelled.Done.TrySetResult(new Fault("cancelled"));
                return;
            case MessageTypes.RunFailed:
                {
                    var failed = JsonSerializer.Deserialize(envelope.Payload, RuntimeJsonContext.Default.RunFailedEvent);
                    lock (gate)
                        if (runs.TryGetValue(envelope.RunId, out var run)) run.Done.TrySetResult(Classify(failed?.Error));
                    return;
                }
            case MessageTypes.CredentialsRefreshRequested:
                {
                    var refresh = JsonSerializer.Deserialize(envelope.Payload,
                        RuntimeJsonContext.Default.CredentialsRefreshRequestedEvent);
                    string runId = refresh?.RunId ?? envelope.RunId;
                    lock (gate)
                        if (runs.TryGetValue(runId, out var run)) run.Done.TrySetResult(new Fault("auth_failed"));
                    return;
                }
        }
    }

    private static Fault Classify(RuntimeError? error) => error?.Code switch
    {
        RuntimeErrorCodes.AuthenticationFailed => new Fault("auth_failed"),
        RuntimeErrorCodes.RunTimedOut or RuntimeErrorCodes.ProviderTimeout => new Fault("timeout"),
        _ => new Fault("network_error")
    };

    public async ValueTask DisposeAsync()
    {
        lifetime.Cancel();
        // 结束时要让 Runtime 优雅退出：没发 runtime.shutdown 时，Client 的 Dispose 会等满
        // OwnedProcessShutdownTimeout（默认约 5 秒）再强杀子进程，session.stop 就会被拖慢。
        try { await client.ShutdownAsync(); }
        catch (Exception) { }
        try { await client.DisposeAsync(); }
        catch (Exception) { }
        try { await pump; }
        catch (Exception) { }
        lifetime.Dispose();
    }
}
