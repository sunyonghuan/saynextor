using System.Diagnostics;
using System.Runtime.InteropServices;
using Netor.Saynextor.Providers.Local.Online;
using Netor.Saynextor.Providers.Local.Runtime;

namespace Netor.Saynextor.Providers.Local;

// 诊断：配置、令牌算法、模型目录、SDL2 与随包 madorin-cli 存在性与版本。
// 不打开音频设备、不启动 Runtime、不联网、不提交密钥。
// 退出码沿用契约约定：0 通过 / 2 配置 / 3 依赖缺失或损坏 / 5 版本或算法不一致 / 6 超时。
internal static class Doctor
{
    public static async Task<int> Run()
    {
        using var timeout = new CancellationTokenSource(20000);
        var token = timeout.Token;
        var stages = new JsonArray();
        string stage = "config";
        int code;
        try
        {
            var config = await Task.Run(() => Program.Lines(true).Single()).WaitAsync(token);
            Config(new JsonObject { ["config"] = config });
            var settings = Settings.Parse(config);
            stages.Add((JsonNode)Stage(stage, "passed"));
            stage = "token";
            bool tokenOk = EdgeTokenCheck.Verify();
            stages.Add((JsonNode)Stage(stage, tokenOk ? "passed" : "failed", tokenOk ? null : "token_mismatch"));
            if (!tokenOk) throw new DoctorFailure(5);
            stage = "models";
            Models.VerifyStt(settings.SttModel, true);
            Models.VerifyVad(true);
            stages.Add((JsonNode)Stage(stage, "passed"));
            stage = "sdl2";
            bool sdl = NativeLibrary.TryLoad("SDL2", typeof(Doctor).Assembly, null, out nint handle);
            if (sdl) NativeLibrary.Free(handle);
            stages.Add((JsonNode)Stage(stage, sdl ? "passed" : "failed", sdl ? null : "missing"));
            if (!sdl) throw new DoctorFailure(3);
            stage = "runtime";
            code = await CheckRuntime(stages, stage, token);
        }
        catch (OperationCanceledException) { stages.Add((JsonNode)Stage(stage, "failed", "timeout")); code = 6; }
        catch (DoctorFailure failure) { code = failure.Code; }
        catch (Fault fault)
        {
            stages.Add((JsonNode)Stage(stage, "failed", fault.Message));
            code = stage == "config" ? 2 : 3;
        }
        catch
        {
            stages.Add((JsonNode)Stage(stage, "failed", "unavailable"));
            code = stage == "config" ? 2 : 3;
        }
        var report = new JsonObject { ["stages"] = stages, ["exitCode"] = code };
        await Console.OpenStandardOutput().WriteAsync(Encoding.UTF8.GetBytes(report.ToJsonString() + "\n"));
        return code;
    }

    private sealed class DoctorFailure(int code) : Exception
    {
        public int Code { get; } = code;
    }

    private static JsonObject Stage(string name, string status, string? reason = null) => new()
    {
        ["name"] = name, ["status"] = status, ["reason"] = reason
    };

    private static async Task<int> CheckRuntime(JsonArray stages, string stage, CancellationToken token)
    {
        var runtime = LlmRuntime.Locate();
        if (runtime == null)
        {
            stages.Add((JsonNode)Stage(stage, "failed", "missing"));
            return 3;
        }
        using var probe = Process.Start(new ProcessStartInfo(runtime, "version --json")
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false
        });
        if (probe == null)
        {
            stages.Add((JsonNode)Stage(stage, "failed", "unavailable"));
            return 3;
        }
        using var doc = JsonDocument.Parse(await probe.StandardOutput.ReadToEndAsync(token));
        // madorin-cli version --json 输出 {success,data:{product,version,...}}；兼容根级 version。
        var root = doc.RootElement;
        if (root.TryGetProperty("data", out var data)) root = data;
        string version = root.TryGetProperty("version", out var v) ? v.GetString() ?? "" : "";
        bool ok = version.StartsWith(LlmRuntime.CliVersion, StringComparison.Ordinal);
        stages.Add((JsonNode)Stage(stage, ok ? "passed" : "failed", ok ? null : "version"));
        return ok ? 0 : 5;
    }
}
