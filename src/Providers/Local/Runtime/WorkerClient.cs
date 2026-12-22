using System.Buffers.Binary;
using System.Diagnostics;

namespace Netor.Saynextor.Providers.Local.Runtime;

// Worker IPC V3. One process per voice session and one active invocation at a time.
// Only the background pump reads stdout: interrupting a turn never abandons a partial frame.
internal sealed class WorkerClient : IAsyncDisposable
{
    private const int MaxFrame = 16 * 1024 * 1024;
    private readonly Process process;
    private readonly CancellationTokenSource lifetime = new();
    private readonly Channel<JsonObject> frames = Channel.CreateBounded<JsonObject>(64);
    private readonly Task reader, diagnostics;

    public static string Locate(Settings settings)
    {
        string file = "madorin-provider-" + settings.Protocol + (OperatingSystem.IsWindows() ? ".exe" : "");
        string root = AppContext.BaseDirectory;
        string path = Path.Combine(root, "workers", file);
        if (File.Exists(path)) return path;
        // Existing deployments can be upgraded in place without moving the worker binaries.
        path = Path.Combine(root, "madorin-cli", "bin", file);
        return File.Exists(path) ? path : throw new Fault("unsupported_capability");
    }

    private WorkerClient(string executable, string slug)
    {
        var info = new ProcessStartInfo(executable)
        {
            WorkingDirectory = Path.GetDirectoryName(executable)!,
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            ArgumentList = { "--slug", slug }
        };
        info.Environment["DOTNET_EnableDiagnostics"] = "0";
        process = Process.Start(info) ?? throw new Fault("internal_error");
        diagnostics = process.StandardError.BaseStream.CopyToAsync(Stream.Null, lifetime.Token);
        reader = PumpAsync(lifetime.Token);
    }

    public static async Task<WorkerClient> OpenAsync(Settings settings, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var worker = new WorkerClient(Locate(settings), settings.Protocol);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            await worker.SendAsync(new()
            {
                ["type"] = "hello", ["ipcVersion"] = 3, ["protocol"] = settings.WorkerProtocol,
                ["slug"] = settings.Protocol, ["runtimeVersion"] = "0.1.148"
            }, timeout.Token);
            var reply = await worker.ReceiveAsync(timeout.Token);
            if (reply.Str("type") != "hello.ok" || reply["ipcVersion"]?.GetValue<int>() != 3 ||
                reply.Str("slug") != settings.Protocol || reply.Str("protocol") != settings.WorkerProtocol)
                throw new Fault("protocol_error");
            return worker;
        }
        catch (Exception ex)
        {
            await worker.DisposeAsync();
            if (ex is OperationCanceledException && !token.IsCancellationRequested) throw new Fault("timeout");
            throw;
        }
    }

    private async Task PumpAsync(CancellationToken token)
    {
        var output = process.StandardOutput.BaseStream;
        byte[] prefix = new byte[4];
        try
        {
            while (true)
            {
                await output.ReadExactlyAsync(prefix, token);
                int length = BinaryPrimitives.ReadInt32BigEndian(prefix);
                if (length is < 1 or > MaxFrame) throw new InvalidDataException();
                byte[] payload = new byte[length];
                await output.ReadExactlyAsync(payload, token);
                await frames.Writer.WriteAsync(Parse(payload), token);
            }
        }
        catch (Exception ex)
        {
            frames.Writer.TryComplete(new Fault(ex is IOException or OperationCanceledException ? "network_error" : "protocol_error"));
        }
    }

    private async Task<JsonObject> ReceiveAsync(CancellationToken token)
    {
        try { return await frames.Reader.ReadAsync(token); }
        catch (ChannelClosedException ex) { throw ex.InnerException as Fault ?? new Fault("network_error"); }
    }

    private async Task SendAsync(JsonObject frame, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        byte[] body = Encoding.UTF8.GetBytes(frame.ToJsonString());
        if (body.Length > MaxFrame) throw new Fault("frame_too_large");
        byte[] prefix = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(prefix, body.Length);
        // Never cancel half a frame and then append a cancel frame to it.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        using var kill = timeout.Token.Register(Kill);
        try
        {
            var input = process.StandardInput.BaseStream;
            await input.WriteAsync(prefix, timeout.Token);
            await input.WriteAsync(body, timeout.Token);
            await input.FlushAsync(timeout.Token);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or InvalidOperationException)
        {
            Kill();
            throw new Fault(timeout.IsCancellationRequested ? "timeout" : "network_error");
        }
    }

    public async Task InvokeAsync(Settings settings, JsonObject request, int historyCount,
        Action<JsonObject> onEvent, CancellationToken token)
    {
        string id = request.Need("invocationId"), generation = Guid.NewGuid().ToString("N");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        var ct = timeout.Token;
        await SendAsync(new()
        {
            ["type"] = "invoke", ["invocationId"] = id, ["generation"] = generation,
            ["connection"] = new JsonObject
            {
                ["providerId"] = request.Need("providerId"), ["protocol"] = settings.WorkerProtocol,
                ["baseUrl"] = settings.BaseUrl, ["apiKey"] = settings.ApiKey
            },
            ["request"] = request, ["maximumBufferedBlobBytes"] = 1048576, ["historyMessageCount"] = historyCount
        }, ct);
        bool terminal = false;
        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var frame = await ReceiveAsync(ct);
                string? kind = frame.Str("type");
                if (kind == "error" && frame.Str("invocationId") == null) throw new Fault("network_error");
                if (frame.Str("invocationId") != id) continue;
                if (kind == "error" && frame.Str("generation") is null) throw Failure(frame);
                if (frame.Str("generation") != generation) continue;
                if (kind == "error") throw Failure(frame);
                if (kind != "event" || frame["event"] is not JsonObject e || e.Str("invocationId") != id)
                    throw new Fault("protocol_error");
                switch (e.Str("type"))
                {
                    case "invocation_failed": terminal = true; throw Failure(e["error"] as JsonObject);
                    case "invocation_completed": terminal = true; return;
                    default: onEvent(e); break;
                }
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new Fault("timeout"); }
        finally
        {
            if (!terminal)
            {
                try { await SendAsync(new() { ["type"] = "cancel", ["invocationId"] = id, ["generation"] = generation }, CancellationToken.None); }
                catch (Fault) { /* Preserve the original failure. */ }
            }
        }
    }

    private static Fault Failure(JsonObject? error) => error?.Str("code") switch
    {
        "AuthenticationFailed" or "ProviderAuthenticationFailed" => new Fault("auth_failed"),
        "ProviderTimeout" or "Timeout" => new Fault("timeout"),
        "ProviderRateLimited" => new Fault("busy"),
        "ModelNotFound" or "ProviderModelNotFound" => new Fault("invalid_argument", "model"),
        "ProtocolMismatch" => new Fault("protocol_error"),
        _ => new Fault("network_error")
    };

    private void Kill()
    {
        try { if (!process.HasExited) process.Kill(true); } catch (Exception) { }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (!process.HasExited)
            {
                try
                {
                    await SendAsync(new() { ["type"] = "shutdown" }, CancellationToken.None);
                    await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2));
                }
                catch (Exception)
                {
                    Kill();
                    await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2));
                }
            }
        }
        finally
        {
            lifetime.Cancel();
            process.Dispose();
            try { await Task.WhenAll(reader, diagnostics).WaitAsync(TimeSpan.FromSeconds(1)); } catch (Exception) { }
            lifetime.Dispose();
        }
    }
}
