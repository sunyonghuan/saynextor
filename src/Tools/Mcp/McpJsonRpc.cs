using System.Text;
using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Netor.Saynextor.Tools.Mcp;

public sealed class McpJsonRpc
{
    private const int MaximumLineLength = 1024 * 1024;

    private readonly Stream _input;
    private readonly Stream _output;
    private readonly SemaphoreSlim _requestLock = new(1, 1);
    private long _nextId;

    public McpJsonRpc(Stream input, Stream output)
    {
        _input = input ?? throw new ArgumentNullException(nameof(input));
        _output = output ?? throw new ArgumentNullException(nameof(output));
    }

    public async Task<JsonDocument> SendAsync(string method, JsonObject parameters, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(method);
        ArgumentNullException.ThrowIfNull(parameters);

        await _requestLock.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var id = checked(++_nextId);
            var request = new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id,
                ["method"] = method,
                ["params"] = parameters.DeepClone()
            };
            var bytes = Encoding.UTF8.GetBytes(request.ToJsonString());
            if (bytes.Length + 1 > MaximumLineLength)
                throw new InvalidDataException("JSON-RPC request exceeds the maximum line length.");

            await _output.WriteAsync(bytes, token).ConfigureAwait(false);
            await _output.WriteAsync(new byte[] { (byte)'\n' }, token).ConfigureAwait(false);
            await _output.FlushAsync(token).ConfigureAwait(false);

            var responseLine = await ReadLineAsync(token).ConfigureAwait(false);
            JsonDocument response;
            try
            {
                response = JsonDocument.Parse(responseLine);
            }
            catch (JsonException exception)
            {
                throw new InvalidDataException("The JSON-RPC response is not valid JSON.", exception);
            }

            if (!response.RootElement.TryGetProperty("id", out var responseId) ||
                responseId.ValueKind != JsonValueKind.Number ||
                !responseId.TryGetInt64(out var responseIdValue) || responseIdValue != id)
            {
                response.Dispose();
                throw new InvalidDataException("The JSON-RPC response id does not match the request.");
            }

            return response;
        }
        finally
        {
            _requestLock.Release();
        }
    }

    public async Task SendNotificationAsync(string method, JsonObject parameters, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(method);
        ArgumentNullException.ThrowIfNull(parameters);

        await _requestLock.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var notification = new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["method"] = method,
                ["params"] = parameters.DeepClone()
            };
            var bytes = Encoding.UTF8.GetBytes(notification.ToJsonString());
            if (bytes.Length + 1 > MaximumLineLength)
                throw new InvalidDataException("JSON-RPC notification exceeds the maximum line length.");

            await _output.WriteAsync(bytes, token).ConfigureAwait(false);
            await _output.WriteAsync(new byte[] { (byte)'\n' }, token).ConfigureAwait(false);
            await _output.FlushAsync(token).ConfigureAwait(false);
        }
        finally
        {
            _requestLock.Release();
        }
    }
    private async Task<byte[]> ReadLineAsync(CancellationToken token)
    {
        using var line = new MemoryStream();
        var buffer = new byte[1];
        while (true)
        {
            var read = await _input.ReadAsync(buffer.AsMemory(0, 1), token).ConfigureAwait(false);
            if (read == 0)
                throw new InvalidDataException("Unexpected end of stream while reading a JSON-RPC response.");
            if (buffer[0] == (byte)'\n')
                return line.ToArray();
            if (line.Length >= MaximumLineLength)
                throw new InvalidDataException("JSON-RPC response exceeds the maximum line length.");
            line.WriteByte(buffer[0]);
        }
    }
}