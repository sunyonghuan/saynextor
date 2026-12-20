using System.Net;
using System.Net.Http.Headers;

namespace Netor.Seenextor.Providers.Moss;

internal sealed partial class Program
{
    private static readonly HttpClient DirectoryClient = new(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = false
    }) { MaxResponseContentBufferSize = Limit };

    private static async Task ListVoices(Request request, JsonObject config)
    {
        var token = request.Deadline.Token;
        try
        {
            string key = config.Need("apiKey");
            string? Option(string name) => request.Payload.ContainsKey(name) ? request.Payload.Need(name) : null;
            var filter = Option("filter");
            var url = "https://api.mosi.cn/v1/audio/voices?limit=150";
            if (Option("cursor") is string cursor)
            {
                if (cursor.Length > 4096 || cursor == key) throw new Fault("invalid_argument", "cursor");
                url += "&after=" + Uri.EscapeDataString(cursor);
            }
            using var get = new HttpRequestMessage(HttpMethod.Get, url);
            get.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            using var response = await DirectoryClient.SendAsync(get, token);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new Fault("auth_failed");
            if (response.StatusCode == HttpStatusCode.TooManyRequests) throw new Fault("busy");
            if (response.StatusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.GatewayTimeout) throw new Fault("timeout");
            if (!response.IsSuccessStatusCode) throw new Fault("network_error");
            var page = Parse(await response.Content.ReadAsByteArrayAsync(token));
            if (page["data"] is not JsonArray voices || voices.Count > 150) throw new Fault("protocol_error");
            var items = new JsonArray();
            foreach (var node in voices)
            {
                var item = node!.AsObject();
                var id = item.Str("id");
                var name = item.Str("name");
                if (string.IsNullOrWhiteSpace(id) || id.Length > 256 || id.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)) ||
                    name is null || name.Length > 256 || id.Contains(key) || name.Contains(key)) throw new Fault("protocol_error");
                if (string.IsNullOrWhiteSpace(name)) name = id;
                if (filter != null && !name.Contains(filter, StringComparison.OrdinalIgnoreCase) &&
                    !id.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
                var entry = new JsonObject { ["id"] = id, ["name"] = name, ["locale"] = "und", ["style"] = "unknown" };
                if (id == SampleId) entry["preview"] = "provider.voices.preview";
                items.Add((JsonNode)entry);
            }
            string? next = null;
            if (page["has_more"]!.GetValue<bool>())
            {
                next = page.Str("next_cursor");
                if (string.IsNullOrWhiteSpace(next) || next.Length > 4096 || next.Contains(key)) throw new Fault("protocol_error");
            }
            token.ThrowIfCancellationRequested();
            request.Reply(new() { ["items"] = items, ["nextCursor"] = next, ["source"] = "remote",
                ["updatedAt"] = DateTimeOffset.UtcNow.ToString("O") });
        }
        catch (Fault error) { request.Reply(error: error); }
        catch (OperationCanceledException) { request.Reply(error: request.Expired); }
        catch (HttpRequestException) { request.Reply(error: new Fault("network_error")); }
        catch { request.Reply(error: new Fault("protocol_error")); }
    }
}
