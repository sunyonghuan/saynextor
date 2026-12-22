using System.Text.Json.Nodes;
using Netor.EventHub;
using Netor.EventHub.Interfaces;
using Netor.Saynextor.PluginRuntime;

namespace Netor.Saynextor.Core;

public sealed record VoiceView(long Revision, string State, string Connection, double Level, string Note, int ToolCalls = 0) : IEventArgs
{
    public string ID { get; set; } = Guid.NewGuid().ToString("N");
}

public sealed class VoiceSession(IPublisher publisher)
{
    public PluginEventBridge Events { get; } = new();
    public const string Topic = "saynextor.voice";
    private readonly object gate = new();
    private PluginPeer? peer;
    private string? session, response;
    private CancellationTokenSource? starting;
    private TaskCompletionSource? finished;
    private bool sentStart, interrupting;
    private VoiceView view = new(0, "idle", "disconnected", 0, "");
    public VoiceView Current { get { lock (gate) return view; } }

    private void Commit(string? state = null, string? connection = null, double? level = null, string? note = null)
    {
        int calls = this.tools?.InvokeCount ?? lastToolCalls;
        if (this.tools != null) lastToolCalls = calls;
        view = new(view.Revision + 1, state ?? view.State, connection ?? view.Connection,
            level ?? view.Level, note ?? view.Note, calls);
        Events.Commit(session, state, response, connection, level);
        publisher.Publish<VoiceView>(Topic, view);
    }

    private ToolScope? tools;
    private int lastToolCalls;   // survives tools = null so the idle event still carries the count
    /// <summary>Host-level owner of resident tools plugins (mcp). Set once at startup; borrowed by every scope.</summary>
    public ToolRegistry? Registry { get; set; }

    public void EnableTool(Plugin plugin, bool enabled)
    {
        lock (gate) tools?.Enable(plugin, enabled);
    }

    public async Task StartAsync(Plugin plugin, JsonObject config, Plugin[]? enabledTools = null)
    {
        ToolScope scope;
        string id;
        CancellationToken token;
        lock (gate)
        {
            if (view.State != "idle" || plugin.Role != "provider") return;
            auditAttempt++;
            Audit("start");
            session = id = Guid.NewGuid().ToString("N");
            lastToolCalls = 0;
            starting = new();
            token = starting.Token;
            scope = tools = new ToolScope(id, token, Events, message =>
            {
                lock (gate) if (session == id && !token.IsCancellationRequested) Commit(note: message);
            }, Registry);
            finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
            sentStart = interrupting = false;
            Commit("starting", note: "");
            scope.ReportCount();
            if (enabledTools != null) foreach (var tool in enabledTools) scope.Enable(tool, true);
        }
        var phase = VoiceStage.OpenProvider;
        try
        {
            var client = await Task.Run(() => PluginPeer.OpenAsync(plugin, (frame, ct) =>
            {
                bool started;
                lock (gate) started = tools == scope && sentStart;
                return scope.Request(frame, ct, started);
            }, token, notification: (source, frame) =>
            {
                lock (gate)
                {
                    if (session != id || cleaning || token.IsCancellationRequested) return;
                    Receive(source, frame);
                }
            }));
            lock (gate)
            {
                peer = client;
                client.ResultWritten += frame =>
                {
                    if (frame["name"]?.GetValue<string>() != "tool.request" || frame["payload"]?["name"]?.GetValue<string>() != "host.hangup") return;
                    lock (gate) if (peer == client && session == id && !cleaning) BeginCleanup("hangup-ack-flushed");
                };
            }
            _ = Watch(client, id);
            phase = VoiceStage.Configure;
            var check = await client.CallAsync("provider.configure", new() { ["config"] = config.DeepClone() }, token: token);
            if (check["valid"]?.GetValue<bool>() != true) throw new RpcFault("invalid_argument");
            await scope.Attach(client);
            Task<JsonObject> begin;
            lock (gate)
            {
                token.ThrowIfCancellationRequested();
                phase = VoiceStage.Start;
                sentStart = true;
                begin = client.CallAsync("session.start", new()
                {
                    ["mode"] = "voice", ["inputDeviceId"] = "default", ["outputDeviceId"] = "default",
                    ["config"] = config.DeepClone()
                }, id, 30000, token);
            }
            var result = await begin;
            if (result["state"]?.GetValue<string>() != "listening") throw new InvalidDataException();
            lock (gate)
                if (session == id && !cleaning && view.State == "starting") Commit("listening");
        }
        catch (Exception ex)
        {
            lock (gate)
            {
                if (session != id || cleaning) return;
                if (view.State != "stopping") VoiceLog.Mark(phase, ex is TimeoutException ? "timeout" : ex.Message);
                if (view.State != "stopping") Commit(note: ex switch
                {
                    RpcFault { Message: "auth_failed" } => "服务鉴权失败，请检查密钥",
                    RpcFault { Message: "device_unavailable" } => "请检查 SDL2、默认设备和权限",
                    RpcFault { Message: "network_error" } => "无法连接语音服务",
                    TimeoutException => "语音启动超时",
                    _ => "语音启动失败，请检查插件与配置"
                });
                BeginCleanup();
            }
        }
    }

    private async Task Watch(PluginPeer client, string id)
    {
        await client.Exited.ConfigureAwait(false);
        lock (gate)
        {
            if (session != id || peer != client || view.State is "stopping" or "recovering") return;
            VoiceLog.Mark(VoiceStage.ProviderExit, "internal_error");
            Commit(note: "供应商进程已退出");
            BeginCleanup();
        }
    }

    private void Receive(PluginPeer source, JsonObject frame)
    {
        lock (gate)
        {
            if ((peer != null && source != peer) || view.State is "stopping" or "recovering") return;
            var name = frame["name"]!.GetValue<string>();
            var body = frame["payload"]!.AsObject();
            var state = body["state"] is JsonValue v && v.TryGetValue<string>(out var value) ? value : null;
            if (name == "provider.connection" && !frame.ContainsKey("sessionId"))
            {
                if (state is "connected" or "connecting" or "disconnected" or "failed" or "reconnecting") Commit(connection: state);
                return;
            }
            if (!sentStart || frame["sessionId"]?.GetValue<string>() != session) return;
            switch (name)
            {
                case "session.ended":
                    Commit(note: "供应商已结束会话");
                    BeginCleanup();
                    break;
                case "caption.changed":
                    Events.Caption(session!, body);
                    break;
                case "audio.output.level":
                    if (source.ProtocolMinor >= 1 && view.State == "speaking" && body.Count == 1 &&
                        body["level"] is JsonValue sample && sample.TryGetValue<double>(out var output))
                        Events.Output(session!, output);
                    break;
                case "audio.level":
                    if (body["level"] is JsonValue number && number.TryGetValue<double>(out var level) && level is >= 0 and <= 1) Commit(level: level);
                    break;
                case "session.state":
                    // The first response can follow start.result in the very same pipe read.
                    if (state == "listening") response = null;
                    else if (state is "thinking" or "speaking")
                    {
                        if (body["responseId"] is not JsonValue rid || !rid.TryGetValue<string>(out var run) ||
                            string.IsNullOrWhiteSpace(run) ||
                            (response != null && response != run) || (view.State == "speaking" && state == "thinking")) return;
                        response = run;
                    }
                    else return;
                    Commit(state);
                    break;
            }
        }
    }

    public async Task InterruptAsync()
    {
        string id, run;
        PluginPeer client;
        lock (gate)
        {
            if (interrupting || peer == null || response == null || view.State is not ("thinking" or "speaking")) return;
            id = session!;
            run = response;
            client = peer;
            interrupting = true;
        }
        try
        {
            var result = await client.CallAsync("session.interrupt", new() { ["responseId"] = run }, id);
            if (result["state"]?.GetValue<string>() != "listening") throw new InvalidDataException();
            lock (gate)
                if (session == id && !cleaning && response == run)
                {
                    response = null;
                    Commit("listening");
                }
        }
        catch { lock (gate) if (session == id && !cleaning && response == run) Commit(note: "打断失败"); }
        finally { lock (gate) if (session == id) interrupting = false; }
    }

    public Task StopAsync()
    {
        lock (gate)
        {
            if (view.State == "idle") return Task.CompletedTask;
            var completion = finished!.Task;
            if (view.State is not ("stopping" or "recovering"))
            {
                // Before start is sent the opener owns cleanup, including a late handshake.
                if (!sentStart)
                {
                    Commit("stopping");
                    starting!.Cancel();
                }
                else BeginCleanup("host-stop");
            }
            return completion;
        }
    }

    // Opt-in diagnostics: no frame payloads, credentials, captions or remote identifiers.
    private static readonly object AuditLock = new();
    private static readonly string? AuditPath = Environment.GetEnvironmentVariable("SAYNEXTOR_TRACE_HANGUP") == "1"
        ? Path.Combine(Path.GetTempPath(), $"saynextor-hangup-{Environment.ProcessId}.log") : null;
    private int auditAttempt;
    private void Audit(string marker)
    {
        if (AuditPath is null) return;
        try
        {
            lock (AuditLock)
                File.AppendAllText(AuditPath, $"{DateTime.UtcNow:O} {auditAttempt} {marker}\n");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private bool cleaning;
    private void BeginCleanup(string source = "lifecycle")
    {
        if (cleaning) return;
        cleaning = true;
        Audit(source);
        response = null;
        Commit("stopping", level: 0);
        starting!.Cancel();
        _ = Task.Run(() => Cleanup(peer, session!, sentStart));
    }

    private async Task Cleanup(PluginPeer? client, string id, bool started)
    {
        var drain = tools!.Drain();
        bool released = !started;
        if (client != null)
        {
            if (started)
            {
                try
                {
                    Audit("stop-request");
                    var result = await client.CallAsync("session.stop", new() { ["reason"] = "hangup" }, id);
                    released = result["released"]?.GetValue<bool>() == true;
                    Audit(released ? "released" : "release-unconfirmed");
                }
                catch { released = false; Audit("stop-failed"); }
                if (!released) lock (gate) Commit("recovering");
            }
            await client.DisposeAsync();
            released |= await client.Exited;
        }
        await drain;
        lock (gate)
        {
            tools = null;
            peer = null;
            Events.Count(id, 0);
            starting!.Dispose();
            if (released) { Commit("idle", "disconnected", 0); session = null; Audit("idle"); }
            else Commit("recovering", "failed", 0, "设备释放未确认，已禁止重新开麦");
            cleaning = false;
            finished!.TrySetResult();
        }
    }
}
