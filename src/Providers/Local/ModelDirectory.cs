using System.Net;
using System.Net.Http.Headers;

namespace Netor.Saynextor.Providers.Local;

// provider.models.list：模型目录（Provider模型目录契约，RPC 1.1 可选扩展）。
// 只读快照：GET {llmBaseUrl}/models，Bearer 取配置密钥；不做推理、不写配置、不缓存。
internal sealed class ModelDirectory : IDisposable
{
    private const int PageSize = 150;
    private readonly HttpClient http;
    private int busy;

    public ModelDirectory()
    {
        http = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All })
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
    }

    public async Task<JsonObject> ListAsync(JsonObject payload, Request request)
    {
        if (Interlocked.Exchange(ref busy, 1) == 1) throw new Fault("busy");
        try
        {
            string? filter = null;
            if (payload.ContainsKey("filter"))
            {
                filter = payload.Str("filter");
                if (filter == null || filter.Length > 256) throw new Fault("invalid_argument", "filter");
            }
            int offset = 0;
            if (payload.ContainsKey("cursor"))
            {
                string? cursor = payload.Str("cursor");
                if (cursor is not { Length: > 0 and <= 4096 } || !cursor.StartsWith("o:", StringComparison.Ordinal) ||
                    !int.TryParse(cursor.AsSpan(2), out offset) || offset < 0)
                    throw new Fault("invalid_argument", "cursor");
            }
            var settings = Settings.Parse(payload["config"] as JsonObject ?? new JsonObject());
            var ids = await Fetch(settings, request);
            var matched = filter == null
                ? ids
                : ids.Where(id => id.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();
            var items = new JsonArray();
            int index = offset;
            for (; index < matched.Count && items.Count < PageSize; index++)
                items.Add((JsonNode)new JsonObject { ["id"] = matched[index], ["name"] = matched[index] });
            return new JsonObject
            {
                ["items"] = items,
                ["nextCursor"] = index < matched.Count ? $"o:{index}" : null,
                ["source"] = "remote",
                ["updatedAt"] = DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ",
                    System.Globalization.CultureInfo.InvariantCulture)
            };
        }
        finally
        {
            Interlocked.Exchange(ref busy, 0);
        }
    }

    private async Task<List<string>> Fetch(Settings settings, Request request)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(request.Deadline.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Get, settings.BaseUrl.TrimEnd('/') + "/models");
            message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            if (settings.ApiKey.Length > 0)
                message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey);
            using var response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new Fault("auth_failed");
            if (!response.IsSuccessStatusCode) throw new Fault("network_error");
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
                throw new Fault("protocol_error");
            var ids = new List<string>();
            foreach (var entry in data.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("id", out var id) ||
                    id.ValueKind != JsonValueKind.String) continue;
                string? text = id.GetString();
                if (text is not { Length: > 0 and <= 256 } || text.Any(char.IsControl) ||
                    text.Any(char.IsWhiteSpace) || (settings.ApiKey.Length > 0 && text.Contains(settings.ApiKey)))
                    continue;
                if (!ids.Contains(text)) ids.Add(text);
            }
            return ids;
        }
        catch (OperationCanceledException) when (request.Deadline.IsCancellationRequested) { throw request.Expired; }
        catch (OperationCanceledException) { throw new Fault("timeout"); }
        catch (HttpRequestException) { throw new Fault("network_error"); }
        catch (JsonException) { throw new Fault("protocol_error"); }
    }

    public void Dispose() => http.Dispose();
}
