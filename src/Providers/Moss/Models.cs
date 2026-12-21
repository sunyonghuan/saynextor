using System.Net;
using System.Net.Http.Headers;

namespace Netor.Saynextor.Providers.Moss;

// Provider模型目录契约：remote 目录。GET /v1/models 返回该 Key 全部模型（无分页、
// 无能力/价格字段）。2026-12-22 真实实测：/v1/models 不含 Live 系列（17 个模型均为
// TTS/VL/文本等），而 wss realtime 端点实测接受 moss-live-1.1（actual_model_id
// moss-live-1.1-2026-12-03）。因此目录 = 远端列表 ∩ moss-live- 前缀，再并入官方文档
// 记载且实测可用的 Live 别名（moss-live-1.1）；source 仍为 remote（含实测补充项）。
// 前缀与别名映射是静态语义映射，须随官方文档核对。
internal sealed partial class Program
{
    private static async Task ListModels(Request request, JsonObject config)
    {
        var token = request.Deadline.Token;
        try
        {
            string key = config.Need("apiKey");
            if (request.Payload.ContainsKey("cursor")) throw new Fault("invalid_argument", "cursor");
            string? filter = request.Payload.ContainsKey("filter") ? request.Payload.Need("filter") : null;
            if (filter is { Length: > 256 }) throw new Fault("invalid_argument", "filter");
            using var get = new HttpRequestMessage(HttpMethod.Get, "https://api.mosi.cn/v1/models");
            get.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            using var response = await DirectoryClient.SendAsync(get, token);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new Fault("auth_failed");
            if (response.StatusCode == HttpStatusCode.TooManyRequests) throw new Fault("busy");
            if (response.StatusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.GatewayTimeout) throw new Fault("timeout");
            if (!response.IsSuccessStatusCode) throw new Fault("network_error");
            var page = Parse(await response.Content.ReadAsByteArrayAsync(token));
            if (page["data"] is not JsonArray models) throw new Fault("protocol_error");
            var items = new JsonArray();
            foreach (var node in models)
            {
                var id = node!.AsObject().Str("id");
                if (id == null || id.Length > 256 || id.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)) ||
                    id.Contains(key)) throw new Fault("protocol_error");
                // 实时系列过滤：官方文档将 MOSS-Live 归为实时交互（/v1/realtime）。
                if (!id.StartsWith("moss-live-", StringComparison.Ordinal)) continue;
                if (filter != null && !id.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
                if (items.Count >= 150) throw new Fault("protocol_error");
                items.Add((JsonNode)new JsonObject { ["id"] = id, ["name"] = id });
            }
            // /v1/models 实测不含 Live 系列；并入官方文档记载且 realtime 端点实测
            // 接受的别名，避免目录为空导致无法选择（2026-12-22 实测 attach 成功）。
            var known = new HashSet<string>(StringComparer.Ordinal);
            foreach (var node in items) known.Add(node!.AsObject().Need("id"));
            foreach (var alias in new[] { "moss-live-1.1", "moss-live-1.1-2026-12-03" })
            {
                if (known.Contains(alias)) continue;
                if (filter != null && !alias.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
                items.Add((JsonNode)new JsonObject { ["id"] = alias, ["name"] = alias });
            }
            token.ThrowIfCancellationRequested();
            request.Reply(new()
            {
                ["items"] = items, ["nextCursor"] = null, ["source"] = "remote",
                ["updatedAt"] = DateTimeOffset.UtcNow.ToString("O")
            });
        }
        catch (Fault error) { request.Reply(error: error); }
        catch (OperationCanceledException) { request.Reply(error: request.Expired); }
        catch (HttpRequestException) { request.Reply(error: new Fault("network_error")); }
        catch { request.Reply(error: new Fault("protocol_error")); }
    }
}