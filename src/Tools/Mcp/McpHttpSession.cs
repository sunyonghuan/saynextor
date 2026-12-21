using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Netor.Saynextor.Tools.Mcp;

/// <summary>
/// Streamable HTTP transport for one MCP endpoint. Handles the optional session id,
/// JSON or SSE responses, and per-request JSON-RPC id matching. The bearer token is
/// only ever sent in the Authorization header and never appears in diagnostics.
/// </summary>
public sealed class McpHttpSession : IMcpToolSession, IDisposable
{
    private const string ProtocolVersion = "2024-11-05";
    private const int MaximumResponseBytes = 8 * 1024 * 1024;

    private readonly HttpClient _client;
    private readonly Uri _endpoint;
    private readonly SemaphoreSlim _requestLock = new(1, 1);
    private string? _sessionId;
    private long _nextId;
    private bool _disposed;

    private McpHttpSession(HttpClient client, Uri endpoint)
    {
        _client = client;
        _endpoint = endpoint;
    }

    /// <summary>
    /// Connects and initializes the endpoint. Returns null when the endpoint cannot be
    /// reached or does not speak MCP, so the caller can keep a previous server instance.
    /// </summary>
    public static async Task<McpHttpSession?> ConnectAsync(McpConfig config, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (!Uri.TryCreate(config.Url, UriKind.Absolute, out var endpoint))
            return null;

        var handler = new HttpClientHandler { AllowAutoRedirect = false };
        var client = new HttpClient(handler, disposeHandler: true) { Timeout = TimeSpan.FromSeconds(120) };
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        client.DefaultRequestHeaders.Accept.ParseAdd("text/event-stream");
        if (!string.IsNullOrWhiteSpace(config.Authorization))
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", config.Authorization);

        var session = new McpHttpSession(client, endpoint);
        try
        {
            using var initialized = await session.SendAsync("initialize", new JsonObject
            {
                ["protocolVersion"] = ProtocolVersion,
                ["capabilities"] = new JsonObject(),
                ["clientInfo"] = new JsonObject { ["name"] = "Netor.Saynextor.Tools.Mcp", ["version"] = "1" }
            }, cancellationToken).ConfigureAwait(false);

            await session.NotifyAsync("notifications/initialized", new JsonObject(), cancellationToken).ConfigureAwait(false);
            return session;
        }
        catch
        {
            session.Dispose();
            return null;
        }
    }

    public async Task<JsonDocument> ListToolsAsync(CancellationToken cancellationToken = default) =>
        await SendAsync("tools/list", new JsonObject(), cancellationToken).ConfigureAwait(false);

    public async Task<JsonDocument> CallToolAsync(string toolName, JsonObject arguments, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(toolName);
        ArgumentNullException.ThrowIfNull(arguments);
        return await SendAsync("tools/call", new JsonObject
        {
            ["name"] = toolName,
            ["arguments"] = arguments.DeepClone()
        }, cancellationToken).ConfigureAwait(false);
    }

    private Task<JsonDocument> SendAsync(string method, JsonObject parameters, CancellationToken token) =>
        SendCoreAsync(method, parameters, expectsResponse: true, token);

    private Task NotifyAsync(string method, JsonObject parameters, CancellationToken token) =>
        SendCoreAsync(method, parameters, expectsResponse: false, token);

    private async Task<JsonDocument> SendCoreAsync(string method, JsonObject parameters, bool expectsResponse, CancellationToken token)
    {
        await _requestLock.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var id = expectsResponse ? checked(++_nextId) : 0;
            var request = new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["method"] = method,
                ["params"] = parameters.DeepClone()
            };
            if (expectsResponse) request["id"] = id;

            using var content = new StringContent(request.ToJsonString(), Encoding.UTF8, "application/json");
            using var message = new HttpRequestMessage(HttpMethod.Post, _endpoint) { Content = content };
            var sessionId = _sessionId;
            if (sessionId is not null) message.Headers.TryAddWithoutValidation("mcp-session-id", sessionId);

            using var response = await _client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            string? newSession = null;
            if (response.Headers.TryGetValues("mcp-session-id", out var values))
                newSession = values.FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(newSession)) _sessionId = newSession;

            if (!response.IsSuccessStatusCode)
                throw new InvalidDataException($"MCP endpoint returned HTTP {(int)response.StatusCode} for '{method}'.");

            if (!expectsResponse) return EmptyDocument();

            var mediaType = response.Content.Headers.ContentType?.MediaType ?? string.Empty;
            var body = await ReadBoundedAsync(response.Content, token).ConfigureAwait(false);
            var payload = ExtractJson(body, mediaType);
            return ParseAndMatch(payload, id);
        }
        finally
        {
            _requestLock.Release();
        }
    }

    private static async Task<string> ReadBoundedAsync(HttpContent content, CancellationToken token)
    {
        await using var stream = await content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, token).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > MaximumResponseBytes) throw new InvalidDataException("MCP response is too large.");
            buffer.Write(chunk, 0, read);
        }
        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    /// <summary>Accepts either a plain JSON body or an SSE stream carrying data lines.</summary>
    private static string ExtractJson(string body, string mediaType)
    {
        if (body.Length == 0) throw new InvalidDataException("MCP endpoint returned an empty body.");
        if (!mediaType.Contains("event-stream", StringComparison.OrdinalIgnoreCase) && !body.Contains("data:", StringComparison.Ordinal))
            return body;

        foreach (var line in body.Split('\n'))
        {
            var trimmed = line.Trim();
            if (!trimmed.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) continue;
            var payload = trimmed[5..].Trim();
            if (payload.Length > 0) return payload;
        }
        throw new InvalidDataException("MCP endpoint returned an SSE stream without a data payload.");
    }

    private static JsonDocument ParseAndMatch(string payload, long requestId)
    {
        JsonDocument document;
        try { document = JsonDocument.Parse(payload); }
        catch (JsonException exception) { throw new InvalidDataException("The MCP response is not valid JSON.", exception); }

        if (!document.RootElement.TryGetProperty("id", out var responseId) ||
            responseId.ValueKind != JsonValueKind.Number ||
            !responseId.TryGetInt64(out var value) || value != requestId)
        {
            document.Dispose();
            throw new InvalidDataException("The MCP response id does not match the request.");
        }
        return document;
    }

    private static JsonDocument EmptyDocument()
    {
        using var empty = JsonDocument.Parse("{}");
        return JsonDocument.Parse(empty.RootElement.GetRawText());
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _client.Dispose();
        _requestLock.Dispose();
    }
}
