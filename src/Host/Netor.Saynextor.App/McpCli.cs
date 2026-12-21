using System.Diagnostics;
using System.Text;
using Netor.Saynextor.PluginRuntime;

namespace Netor.Saynextor.App;

// The host never reads or writes MCP configuration files itself. Every change goes
// through the plugin's own CLI, so validation and the storage layout stay owned by
// the MCP plugin and the host only supplies arguments and reads JSON back.
internal sealed record McpCliResult(int ExitCode, string StdOut, string StdErr);

internal static class McpCli
{
    private static readonly UTF8Encoding Utf8 = new(false);

    public static async Task<McpCliResult> RunAsync(Plugin plugin, string[] args, string? stdin,
        int timeoutMs, CancellationToken token)
    {
        try
        {
            var start = new ProcessStartInfo(plugin.EntryPath)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardInputEncoding = Utf8, StandardOutputEncoding = Utf8, StandardErrorEncoding = Utf8
            };
            foreach (var argument in args) start.ArgumentList.Add(argument);
            using var process = Process.Start(start);
            if (process is null) return new(-1, "", "start_failed");
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(timeoutMs);
            try
            {
                if (stdin is not null) await process.StandardInput.WriteAsync(stdin);
                process.StandardInput.Close();
                var output = process.StandardOutput.ReadToEndAsync(deadline.Token);
                var error = process.StandardError.ReadToEndAsync(deadline.Token);
                await process.WaitForExitAsync(deadline.Token);
                return new(process.ExitCode, (await output).Trim(), (await error).Trim());
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(true); } catch { }
                return new(-1, "", token.IsCancellationRequested ? "cancelled" : "timeout");
            }
        }
        catch (Exception)
        {
            return new(-1, "", "start_failed");
        }
    }

    // Fixed, user-facing wording for the plugin's error codes. Never echoes plugin text.
    public static string Explain(string code) => code switch
    {
        "invalid_config" => "配置无效",
        "invalid_json" => "不是有效的 JSON",
        "invalid_timeout" => "超时参数无效",
        "not_found" => "配置不存在",
        "access_denied" => "没有访问权限",
        "io_error" => "读写失败",
        "unsupported_format" => "不支持的文件格式",
        "timeout" => "连接超时",
        "start_failed" => "无法启动服务",
        "duplicate_tool_name" => "服务返回了重名的工具",
        "cancelled" => "已取消",
        _ => code
    };
}
