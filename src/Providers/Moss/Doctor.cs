using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;

namespace Netor.Saynextor.Providers.Moss;

internal static class Doctor
{
    public static async Task<int> Run()
    {
        const string host = "api.mosi.cn";
        using var timeout = new CancellationTokenSource(10000);
        var token = timeout.Token;
        var stages = new JsonArray();
        string stage = "config";
        var timer = Stopwatch.StartNew();
        void Record(string status, string? reason = null)
        {
            stages.Add((JsonNode)new JsonObject
            {
                ["name"] = stage, ["status"] = status,
                ["elapsedMs"] = timer.ElapsedMilliseconds, ["reason"] = reason
            });
            timer.Restart();
        }
        int code;
        try
        {
            var config = await Task.Run(() => Program.Lines(true).Single()).WaitAsync(token);
            Config(new JsonObject { ["config"] = config });
            Record("passed");
            stage = "dns";
            var addresses = await Dns.GetHostAddressesAsync(host, token);
            Record("passed");
            stage = "tcp";
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(addresses, 443, token);
            Record("passed");
            stage = "tls";
            using var tls = new SslStream(tcp.GetStream());
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = host }, token);
            Record("passed");
            stage = "auth";
            Record("not_testable", "未发起 WebSocket 升级或创建会话，无法确认密钥。");
            code = 7;
        }
        catch (OperationCanceledException) { Record("failed", "timeout"); code = 6; }
        catch
        {
            code = stage == "config" ? 2 : 3;
            Record("failed", code == 2 ? "invalid_argument" : "network_error");
        }
        var report = new JsonObject { ["stages"] = stages, ["exitCode"] = code };
        await Console.OpenStandardOutput().WriteAsync(Encoding.UTF8.GetBytes(report.ToJsonString() + "\n"));
        return code;
    }
}
