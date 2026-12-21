using System;
using System.Buffers;
using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Threading;
using System.Threading.Tasks;

namespace Netor.Saynextor.Tools.Mcp;

public static class McpReloadPipe
{
    public static string GetPipeName(string providerDataRoot)
    {
        var normalizedPath = Path.GetFullPath(providerDataRoot);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalizedPath));
        return $"mcp-{Convert.ToHexString(hash)[..16].ToLowerInvariant()}";
    }

    internal const PipeOptions Options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;
    internal static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);
    private const int MaximumLineBytes = 1024 * 1024;

    internal static ReadOnlyMemory<byte> Encode<T>(T message, JsonTypeInfo<T> typeInfo)
    {
        var line = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(line))
            JsonSerializer.Serialize(writer, message, typeInfo);

        if (line.WrittenCount > MaximumLineBytes)
            throw new InvalidDataException("line_too_long");
        line.Write("\n"u8);
        return line.WrittenMemory;
    }

    internal static async Task WriteAsync(Stream pipe, ReadOnlyMemory<byte> line, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(Timeout);
        await pipe.WriteAsync(line, timeout.Token).ConfigureAwait(false);
        await pipe.FlushAsync(timeout.Token).ConfigureAwait(false);
    }

    internal static async Task<T> ReadAsync<T>(Stream pipe, JsonTypeInfo<T> typeInfo, CancellationToken token)
        where T : class
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(Timeout);
        var line = new ArrayBufferWriter<byte>(4096);
        // Allow one extra byte for LF. A connection never carries a second exchange.
        while (line.WrittenCount <= MaximumLineBytes)
        {
            var buffer = line.GetMemory(1);
            var remaining = MaximumLineBytes + 1 - line.WrittenCount;
            var read = await pipe.ReadAsync(buffer[..Math.Min(remaining, buffer.Length)], timeout.Token)
                .ConfigureAwait(false);
            if (read == 0)
                throw new EndOfStreamException();

            var lf = buffer.Span[..read].IndexOf((byte)'\n');
            line.Advance(lf < 0 ? read : lf);
            if (lf >= 0)
                return JsonSerializer.Deserialize(line.WrittenSpan, typeInfo) ?? throw new JsonException();
        }
        throw new InvalidDataException("line_too_long");
    }
}

internal sealed record McpReloadRequest(string Command, string RequestId);
public sealed record McpReloadResponse(string RequestId, bool Accepted, string Code);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    AllowDuplicateProperties = false, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true)]
[JsonSerializable(typeof(McpReloadRequest))]
[JsonSerializable(typeof(McpReloadResponse))]
internal partial class McpReloadPipeJson : JsonSerializerContext { }

public static class McpReloadPipeClient
{
    /// <summary>Requests one reload. Caller cancellation propagates; transport failures return a negative result.</summary>
    public static async Task<McpReloadResponse> ReloadAsync(string providerDataRoot,
        CancellationToken cancellationToken = default)
    {
        var id = Guid.NewGuid().ToString("N");
        if (!OperatingSystem.IsWindows())
            return new(id, false, "unsupported_capability");

        cancellationToken.ThrowIfCancellationRequested();
        var name = McpReloadPipe.GetPipeName(providerDataRoot);
        try
        {
            using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, McpReloadPipe.Options);
            await pipe.ConnectAsync((int)McpReloadPipe.Timeout.TotalMilliseconds, cancellationToken)
                .ConfigureAwait(false);
            var request = McpReloadPipe.Encode(new McpReloadRequest("reload", id),
                McpReloadPipeJson.Default.McpReloadRequest);
            await McpReloadPipe.WriteAsync(pipe, request, cancellationToken).ConfigureAwait(false);
            var response = await McpReloadPipe.ReadAsync(pipe, McpReloadPipeJson.Default.McpReloadResponse,
                cancellationToken).ConfigureAwait(false);
            return response.RequestId == id && !string.IsNullOrWhiteSpace(response.Code)
                ? response : new(id, false, "invalid_response");
        }
        catch (TimeoutException) { return new(id, false, "provider_not_running"); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new(id, false, "timeout");
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or EndOfStreamException)
        {
            return new(id, false, "invalid_response");
        }
        catch (UnauthorizedAccessException) { return new(id, false, "access_denied"); }
        catch (IOException) { return new(id, false, "pipe_error"); }
    }
}

public sealed class McpReloadPipeServer : IDisposable, IAsyncDisposable
{
    private readonly CancellationTokenSource _stop;
    private readonly Task _listener;
    private readonly Lazy<Task> _dispose;

    private McpReloadPipeServer(string name, Func<CancellationToken, Task<bool>> reloadHandler,
        CancellationToken cancellationToken)
    {
        // Bind before returning so startup errors reach the caller and clients can connect immediately.
        var pipe = CreatePipe(name);
        _stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _listener = ListenAsync(name, pipe, reloadHandler, _stop.Token);
        _dispose = new Lazy<Task>(StopAsync);
    }

    /// <summary>Starts a serial listener. The token controls its lifetime and is passed to the handler.</summary>
    public static Task<McpReloadPipeServer> StartAsync(string providerDataRoot,
        Func<CancellationToken, Task<bool>> reloadHandler, CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("unsupported_capability");
        ArgumentNullException.ThrowIfNull(reloadHandler);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new McpReloadPipeServer(McpReloadPipe.GetPipeName(providerDataRoot),
            reloadHandler, cancellationToken));
    }

    private static NamedPipeServerStream CreatePipe(string name) =>
        new(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, McpReloadPipe.Options);

    private static async Task ListenAsync(string name, NamedPipeServerStream pipe,
        Func<CancellationToken, Task<bool>> reloadHandler, CancellationToken token)
    {
        while (true)
        {
            using (pipe)
            {
                try
                {
                    await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
                    var response = await HandleAsync(pipe, reloadHandler, token).ConfigureAwait(false);
                    await McpReloadPipe.WriteAsync(pipe, response, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                catch (Exception ex) when (ex is IOException or OperationCanceledException
                    or UnauthorizedAccessException or InvalidOperationException)
                {
                    // A disconnected or stalled peer only loses its own exchange.
                }
            }
            if (token.IsCancellationRequested) return;
            pipe = CreatePipe(name);
        }
    }

    private static async Task<ReadOnlyMemory<byte>> HandleAsync(Stream pipe,
        Func<CancellationToken, Task<bool>> reloadHandler, CancellationToken token)
    {
        static ReadOnlyMemory<byte> Reply(string id, bool accepted, string code) =>
            McpReloadPipe.Encode(new McpReloadResponse(id, accepted, code), McpReloadPipeJson.Default.McpReloadResponse);

        try
        {
            var request = await McpReloadPipe.ReadAsync(pipe, McpReloadPipeJson.Default.McpReloadRequest, token)
                .ConfigureAwait(false);
            var id = request.RequestId;
            if (string.IsNullOrWhiteSpace(id)) return Reply("", false, "invalid_request");
            if (request.Command != "reload") return Reply(id, false, "unsupported_command");

            // Ensure the longest possible reply fits before triggering a reload.
            var rejected = Reply(id, false, "reload_rejected");
            token.ThrowIfCancellationRequested();
            bool accepted;
            try
            {
                // Shutdown need not wait for a pending callback that ignores cancellation.
                accepted = await reloadHandler(token).WaitAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception) { return Reply(id, false, "reload_failed"); }
            return accepted ? Reply(id, true, "ok") : rejected;
        }
        catch (JsonException) { return Reply("", false, "invalid_request"); }
        catch (InvalidDataException) { return Reply("", false, "line_too_long"); }
    }

    public void Dispose() => _dispose.Value.GetAwaiter().GetResult();
    public ValueTask DisposeAsync() => new(_dispose.Value);

    private async Task StopAsync()
    {
        try
        {
            try { await _stop.CancelAsync().ConfigureAwait(false); }
            finally { await _listener.ConfigureAwait(false); }
        }
        finally { _stop.Dispose(); }
    }
}
