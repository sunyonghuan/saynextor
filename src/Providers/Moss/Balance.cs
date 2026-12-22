using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Diagnostics;

namespace Netor.Saynextor.Providers.Moss;

// 余额契约：MOSS 独立 OAuth 账户通道。只允许官方 MCP 端点与 get_usage；
// 不依赖 src/Tools/Mcp，不注册工具，不经 tool.request/订阅/事件总线。
// 凭据仅在本实例内存持有，断开、失效、退出即清除；绝不读取或传入语音 apiKey。
internal sealed class Balance : IDisposable
{
    private const string Mcp = "https://moss-mcp.moss.cn/mcp";
    private const string ResourceMetadata = "https://moss-mcp.moss.cn/.well-known/oauth-protected-resource";
    private const string Issuer = "https://platform.moss.cn/api/v1";
    private const string AuthorizeEndpoint = Issuer + "/oauth/authorize";
    private const string TokenEndpoint = Issuer + "/oauth/token";
    private const string RegisterEndpoint = Issuer + "/oauth/register";

    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = false
    }) { MaxResponseContentBufferSize = 1 << 20, Timeout = Timeout.InfiniteTimeSpan };

    private readonly SemaphoreSlim gate = new(1, 1);
    private string? accessToken, clientId;
    private long generation;
    private CancellationTokenSource? inflight;

    // 凭据持久化由 Provider 自行决定（用户 2026-12-22 明确授权，不加密）。
    // 存插件自己的 data 目录，随便携包携带；绝不写入宿主 settings、日志或诊断。
    private static string StorePath => Path.Combine(AppContext.BaseDirectory, "data", "balance-oauth.json");

    private void LoadStored()
    {
        try
        {
            if (!File.Exists(StorePath)) return;
            var stored = Parse(File.ReadAllBytes(StorePath));
            // 只认本 issuer 的凭据，避免误用其他来源的令牌。
            if (stored.Str("issuer") != Issuer) return;
            if (stored.Str("accessToken") is { Length: > 0 } access) Volatile.Write(ref accessToken, access);
            if (stored.Str("clientId") is { Length: > 0 } id) clientId = id;
        }
        catch { /* 损坏或不可读即视为未授权，不影响语音链路 */ }
    }

    private void Persist()
    {
        try
        {
            var access = Volatile.Read(ref accessToken);
            if (string.IsNullOrWhiteSpace(access)) { Remove(); return; }
            Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
            var payload = new JsonObject
            {
                ["issuer"] = Issuer, ["accessToken"] = access, ["clientId"] = clientId ?? ""
            };
            File.WriteAllBytes(StorePath, Encoding.UTF8.GetBytes(payload.ToJsonString()));
        }
        catch { /* 落盘失败不影响本次会话，下次仍需重新授权 */ }
    }

    private static void Remove()
    {
        try { if (File.Exists(StorePath)) File.Delete(StorePath); } catch { }
    }

    // 授权代次：断开或失效即自增，在途结果按代次丢弃。
    public Balance() => LoadStored();

    public long Generation => Interlocked.Read(ref generation);
    public bool Authorized => Volatile.Read(ref accessToken) is { Length: > 0 };

    public void Dispose()
    {
        // 正常退出不删持久凭据（持久化就是为了免重复授权）；只清内存与在途。
        Forget();
        gate.Dispose();
    }

    // 清内存并作废代次，保留盘上凭据。
    private void Forget()
    {
        Interlocked.Increment(ref generation);
        Interlocked.Exchange(ref accessToken, null);
        inflight?.Cancel();
    }

    // 断开或授权失效：内存与持久副本一并清除。
    private void Clear()
    {
        Forget();
        Remove();
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static JsonObject Parse(byte[] body)
    {
        var text = Encoding.UTF8.GetString(body);
        using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { AllowDuplicateProperties = false });
        return JsonNode.Parse(text)!.AsObject();
    }

    private static Fault MapHttp(HttpStatusCode status, string stage) => status switch
    {
        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => new Fault("auth_failed", null, stage),
        HttpStatusCode.TooManyRequests => new Fault("busy", null, stage),
        HttpStatusCode.RequestTimeout or HttpStatusCode.GatewayTimeout => new Fault("timeout", null, stage),
        _ => new Fault("network_error", null, stage)
    };

    private static async Task<JsonObject> Send(HttpRequestMessage message, string stage, CancellationToken token)
    {
        using (message)
        {
            using var response = await Http.SendAsync(message, token);
            if (!response.IsSuccessStatusCode) throw MapHttp(response.StatusCode, stage);
            return Parse(await response.Content.ReadAsByteArrayAsync(token));
        }
    }

    // 校验发现链与固定信任关系：只接受官方 issuer 与其派生端点，禁止凭据跨目标转发。
    private async Task VerifyTrust(CancellationToken token)
    {
        var resource = await Send(new HttpRequestMessage(HttpMethod.Get, ResourceMetadata), "authorize", token);
        if (resource.Str("resource") != Mcp ||
            resource["authorization_servers"] is not JsonArray servers ||
            !servers.Any(s => s?.GetValue<string>() == Issuer))
            throw new Fault("protocol_error", null, "authorize");
        var meta = await Send(new HttpRequestMessage(HttpMethod.Get,
            "https://platform.moss.cn/.well-known/oauth-authorization-server/api/v1"), "authorize", token);
        if (meta.Str("issuer") != Issuer ||
            meta.Str("authorization_endpoint") != AuthorizeEndpoint ||
            meta.Str("token_endpoint") != TokenEndpoint ||
            meta.Str("registration_endpoint") != RegisterEndpoint ||
            meta["code_challenge_methods_supported"] is not JsonArray methods ||
            !methods.Any(m => m?.GetValue<string>() == "S256"))
            throw new Fault("protocol_error", null, "authorize");
    }

    // RFC 7591 动态注册：public client，token_endpoint_auth_method=none，仅授权码。
    private async Task<string> Register(string redirect, CancellationToken token)
    {
        if (clientId is { Length: > 0 } existing) return existing;
        var payload = new JsonObject
        {
            ["client_name"] = "Saynextor",
            ["redirect_uris"] = new JsonArray(JsonValue.Create(redirect)),
            ["grant_types"] = new JsonArray(JsonValue.Create("authorization_code")),
            ["response_types"] = new JsonArray(JsonValue.Create("code")),
            ["token_endpoint_auth_method"] = "none"
        };
        var post = new HttpRequestMessage(HttpMethod.Post, RegisterEndpoint)
        {
            Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
        };
        var registered = await Send(post, "authorize", token);
        var id = registered.Str("client_id");
        if (string.IsNullOrWhiteSpace(id)) throw new Fault("protocol_error", null, "authorize");
        // public client 不应下发密钥；若服务端仍返回，拒绝继续而不是悄悄使用。
        if (registered.ContainsKey("client_secret")) throw new Fault("protocol_error", null, "authorize");
        clientId = id;
        return id;
    }

    // 用户单独确认后由 Provider 拉起系统浏览器；校验完成才返回 authorized:true，不附带查询。
    public async Task<bool> Authorize(CancellationToken token)
    {
        if (!await gate.WaitAsync(0, token)) throw new Fault("busy", null, "authorize");
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token);
            inflight = linked;
            var cancel = linked.Token;
            long start = Generation;

            // RFC 8252 loopback：随机端口，仅绑 127.0.0.1，用完即关。
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            string redirect = $"http://127.0.0.1:{port}/callback";
            try
            {
                await VerifyTrust(cancel);
                string client = await Register(redirect, cancel);
                string verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
                string challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
                string state = Base64Url(RandomNumberGenerator.GetBytes(16));
                string url = AuthorizeEndpoint +
                    "?response_type=code&client_id=" + Uri.EscapeDataString(client) +
                    "&redirect_uri=" + Uri.EscapeDataString(redirect) +
                    "&code_challenge=" + challenge + "&code_challenge_method=S256" +
                    "&state=" + state + "&resource=" + Uri.EscapeDataString(Mcp);
                OpenBrowser(url);

                string query = await AcceptCallback(listener, cancel);
                var fields = ParseQuery(query);
                if (fields.GetValueOrDefault("state") != state) throw new Fault("auth_failed", null, "authorize");
                // RFC 9207：授权响应带 iss 时必须核对，防混淆代理。
                if (fields.TryGetValue("iss", out var iss) && iss != Issuer) throw new Fault("auth_failed", null, "authorize");
                if (fields.ContainsKey("error")) throw new Fault("auth_failed", null, "authorize");
                if (fields.GetValueOrDefault("code") is not { Length: > 0 } code) throw new Fault("auth_failed", null, "authorize");

                var form = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "authorization_code",
                    ["code"] = code,
                    ["redirect_uri"] = redirect,
                    ["client_id"] = client,
                    ["code_verifier"] = verifier,
                    ["resource"] = Mcp
                });
                var granted = await Send(new HttpRequestMessage(HttpMethod.Post, TokenEndpoint)
                { Content = form }, "authorize", cancel);
                var access = granted.Str("access_token");
                if (string.IsNullOrWhiteSpace(access)) throw new Fault("auth_failed", null, "authorize");
                if (start != Generation) throw new Fault("cancelled", null, "authorize");
                // 不保存 refresh_token：契约禁止自动刷新，失效即要求用户重新连接。
                Volatile.Write(ref accessToken, access);
                Persist();
                return true;
            }
            finally
            {
                listener.Stop();
                inflight = null;
            }
        }
        finally { gate.Release(); }
    }

    private static void OpenBrowser(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch { throw new Fault("internal_error", null, "authorize"); }
    }

    // 只读一次回调请求行；令牌只经 token 端点换取，不从浏览器传递。
    private static async Task<string> AcceptCallback(TcpListener listener, CancellationToken token)
    {
        using var client = await listener.AcceptTcpClientAsync(token);
        using var stream = client.GetStream();
        var buffer = new byte[4096];
        int read = await stream.ReadAsync(buffer, token);
        var request = Encoding.ASCII.GetString(buffer, 0, read);
        int space = request.IndexOf(' ');
        int end = request.IndexOf(' ', space + 1);
        string target = space >= 0 && end > space ? request[(space + 1)..end] : "";
        const string ok = "HTTP/1.1 200 OK\r\nContent-Type: text/plain; charset=utf-8\r\nConnection: close\r\n\r\n已连接，可以回到 Saynextor。";
        var bytes = Encoding.UTF8.GetBytes(ok);
        await stream.WriteAsync(bytes, token);
        await stream.FlushAsync(token);
        int mark = target.IndexOf('?');
        return mark < 0 ? "" : target[(mark + 1)..];
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=');
            if (eq <= 0) continue;
            string key = Uri.UnescapeDataString(pair[..eq]);
            // 重复参数视为不可信，置空该键，避免取值歧义。
            if (fields.ContainsKey(key)) { fields[key] = ""; continue; }
            fields[key] = Uri.UnescapeDataString(pair[(eq + 1)..].Replace("+", " "));
        }
        return fields;
    }

    // MCP Streamable HTTP：initialize → notifications/initialized → tools/call get_usage。
    // 只调 get_usage（免费工具），不列工具、不注册工具、不经语音会话。
    private async Task<JsonObject> CallUsage(string token, CancellationToken cancel)
    {
        string? session = null;
        async Task<JsonObject> Rpc(JsonObject body, bool notify)
        {
            var post = new HttpRequestMessage(HttpMethod.Post, Mcp)
            {
                Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")
            };
            post.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            post.Headers.Accept.ParseAdd("application/json");
            post.Headers.Accept.ParseAdd("text/event-stream");
            if (session != null) post.Headers.TryAddWithoutValidation("Mcp-Session-Id", session);
            using var response = await Http.SendAsync(post, cancel);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new Fault("auth_failed", null, "query");
            if (response.StatusCode == HttpStatusCode.TooManyRequests) throw new Fault("busy", null, "query");
            if (!response.IsSuccessStatusCode) throw new Fault("network_error", null, "query");
            if (response.Headers.TryGetValues("Mcp-Session-Id", out var ids))
                session = ids.FirstOrDefault() ?? session;
            if (notify) return new JsonObject();
            var raw = Encoding.UTF8.GetString(await response.Content.ReadAsByteArrayAsync(cancel));
            return ReadRpcPayload(raw);
        }

        var init = await Rpc(new JsonObject
        {
            ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "initialize",
            ["params"] = new JsonObject
            {
                ["protocolVersion"] = "2025-06-18",
                ["capabilities"] = new JsonObject(),
                ["clientInfo"] = new JsonObject { ["name"] = "Saynextor", ["version"] = "0.0.1" }
            }
        }, false);
        if (init["error"] is not null) throw new Fault("protocol_error", null, "query");
        await Rpc(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/initialized" }, true);
        var called = await Rpc(new JsonObject
        {
            ["jsonrpc"] = "2.0", ["id"] = 2, ["method"] = "tools/call",
            ["params"] = new JsonObject { ["name"] = "get_usage", ["arguments"] = new JsonObject() }
        }, false);
        if (called["error"] is not null) throw new Fault("protocol_error", null, "query");
        if (called["result"] is not JsonObject result) throw new Fault("protocol_error", null, "query");
        if (result["isError"]?.GetValue<bool>() == true) throw new Fault("internal_error", null, "query");
        // 结构化优先：有 structuredContent 或 JSON 文本块时必须走结构化路径。
        if (result["structuredContent"] is JsonObject structured) return structured;
        if (result["content"] is not JsonArray content) throw new Fault("protocol_error", null, "query");
        var texts = new List<string>();
        foreach (var node in content)
        {
            if (node is not JsonObject item || item.Str("type") != "text") continue;
            if (item.Str("text") is not { Length: > 0 } text) continue;
            try { return Parse(Encoding.UTF8.GetBytes(text)); }
            catch (JsonException) { texts.Add(text); }
        }
        // MOSS 文本快照例外（契约 2026-12-22 修订）：仅此处、仅 get_usage。
        // 只接受恰好一个匹配块；零个或多个均整次失败，不猜读、不透传原文。
        JsonObject? parsed = null;
        int matched = 0;
        foreach (var text in texts)
        {
            JsonObject? candidate;
            try { candidate = BalanceSnapshot.FromMossText(text); }
            catch (InvalidDataException) { throw new Fault("protocol_error", null, "query"); }
            if (candidate is null) continue;
            parsed = candidate;
            matched++;
        }
        if (matched != 1 || parsed is null) throw new Fault("protocol_error", null, "query");
        // 回转为 usage 形态（用 Snapshot 认识的候选键），交由 Query 统一归一化一次。
        var usage = new JsonObject { ["available_credits"] = parsed["available"]!.DeepClone() };
        if (parsed["frozen"] is JsonNode frozen) usage["frozen_credits"] = frozen.DeepClone();
        if (parsed["usedToday"] is JsonNode today) usage["used_today"] = today.DeepClone();
        if (parsed["usedMonth"] is JsonNode month) usage["used_month"] = month.DeepClone();
        return usage;
    }

    // Streamable HTTP 可能以 SSE 返回；取最后一条带 result/error 的 data 行。
    private static JsonObject ReadRpcPayload(string raw)
    {
        var trimmed = raw.TrimStart();
        if (trimmed.StartsWith('{')) return Parse(Encoding.UTF8.GetBytes(raw));
        JsonObject? last = null;
        foreach (var line in raw.Split('\n'))
        {
            var item = line.Trim();
            if (!item.StartsWith("data:", StringComparison.Ordinal)) continue;
            var json = item[5..].Trim();
            if (!json.StartsWith('{')) continue;
            try
            {
                var node = Parse(Encoding.UTF8.GetBytes(json));
                if (node.ContainsKey("result") || node.ContainsKey("error")) last = node;
            }
            catch (JsonException) { }
        }
        return last ?? throw new Fault("protocol_error", null, "query");
    }

    // 数量按上游十进制精度原样保留：不经浮点、不舍入、不截断、不含指数。
    // 只接受字符串或整数形态；小数（JSON number 带小数点）一律拒收，避免精度已丢失。
    // 查询成功结果为 Saynextor 内部快照，非上游响应透传。
    // 必填不可靠即整次失败；可选项缺失省略，不补零、不保留上次该项。
    // 仅手动刷新一次；未授权返回 auth_failed，不打开浏览器。
    public async Task<JsonObject> Query(CancellationToken token)
    {
        if (!await gate.WaitAsync(0, token)) throw new Fault("busy", null, "query");
        try
        {
            long start = Generation;
            string? access = Volatile.Read(ref accessToken);
            if (string.IsNullOrWhiteSpace(access)) throw new Fault("auth_failed", null, "query");
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token);
            inflight = linked;
            try
            {
                var usage = await CallUsage(access, linked.Token);
                if (start != Generation) throw new Fault("cancelled", null, "query");
                return BalanceSnapshot.Snapshot(usage);
            }
            catch (Fault error) when (error.Message == "auth_failed")
            {
                // 授权失效立即清空，宿主据此提示重新连接。
                Clear();
                throw;
            }
            finally { inflight = null; }
        }
        finally { gate.Release(); }
    }

    // 幂等：先使本地授权代次失效，取消相关操作并清除凭据；不声称已撤销服务端授权。
    public bool Disconnect()
    {
        Clear();
        return false;
    }
}
