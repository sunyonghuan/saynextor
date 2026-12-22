using System.Diagnostics;

namespace Netor.Saynextor.Providers.Local;

internal static class Doctor
{
    public static async Task<int> Run()
    {
        using var timeout = new CancellationTokenSource(10000);
        var token = timeout.Token;
        var stages = new JsonArray();
        string stage = "config";
        int code;
        try
        {
            var config = await Task.Run(() => Program.Lines(true).Single()).WaitAsync(token);
            Config(new JsonObject { ["config"] = config });
            stages.Add((JsonNode)Stage(stage, "passed"));
            stage = "runtime";
            var runtime = FindRuntime();
            if (runtime == null)
            {
                stages.Add((JsonNode)Stage(stage, "failed", "missing"));
                code = 3;
            }
            else
            {
                var probe = Process.Start(new ProcessStartInfo(runtime, "version --json")
                {
                    RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false
                });
                using var doc = JsonDocument.Parse(await probe!.StandardOutput.ReadToEndAsync(token));
                string version = doc.RootElement.TryGetProperty("version", out var v) ? v.GetString() ?? "" : "";
                bool ok = version.StartsWith("0.1.148", StringComparison.Ordinal);
                stages.Add((JsonNode)Stage(stage, ok ? "passed" : "failed", ok ? null : "version"));
                code = ok ? 0 : 3;
            }
        }
        catch (OperationCanceledException) { stages.Add((JsonNode)Stage(stage, "failed", "timeout")); code = 6; }
        catch
        {
            stages.Add((JsonNode)Stage(stage, "failed", "invalid_argument"));
            code = 2;
        }
        var report = new JsonObject { ["stages"] = stages, ["exitCode"] = code };
        await Console.OpenStandardOutput().WriteAsync(Encoding.UTF8.GetBytes(report.ToJsonString() + "\n"));
        return code;
    }

    private static JsonObject Stage(string name, string status, string? reason = null) => new()
    {
        ["name"] = name, ["status"] = status, ["reason"] = reason
    };

    private static string? FindRuntime()
    {
        var directory = AppContext.BaseDirectory;
        var sub = OperatingSystem.IsWindows() ? "madorin-cli.exe" : "madorin-cli";
        foreach (var path in new[]
        {
            Path.Combine(directory, "madorin-cli", "bin", sub),
            Path.Combine(directory, sub)
        })
            if (File.Exists(path)) return path;
        return null;
    }
}
