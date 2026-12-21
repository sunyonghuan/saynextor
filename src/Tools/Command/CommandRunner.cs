using System.Buffers;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Netor.Saynextor.Tools.Command;

/// <summary>一次命令执行的有界结果。超时或取消时 ExitCode 为 -1，TimedOut 为 true。</summary>
internal sealed record CommandResult(
    int ExitCode,
    string Stdout,
    string Stderr,
    bool StdoutTruncated,
    bool StderrTruncated,
    bool TimedOut,
    string StdoutEncoding,
    string StderrEncoding);

/// <summary>按预算读取单条输出流；超出部分丢弃但继续排水，让进程自然结束。</summary>
internal sealed class BoundedOutput
{
    public const int MaxBytes = 200 * 1024;
    private const long MaxDrainBytes = 8 * 1024 * 1024;
    private readonly ArrayBufferWriter<byte> buffer = new();
    private long dropped;

    public bool Truncated { get; private set; }
    public string Encoding { get; private set; } = "utf-8";
    public ReadOnlyMemory<byte> Content => buffer.WrittenMemory;

    public async Task ReadAsync(Stream stream, CancellationToken ct)
    {
        var chunk = new byte[16 * 1024];
        while (true)
        {
            int read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false);
            if (read == 0) return;
            int accepted = (int)Math.Min(read, Math.Max(0, MaxBytes - buffer.WrittenCount));
            if (accepted > 0) buffer.Write(chunk.AsSpan(0, accepted));
            if (accepted < read)
            {
                Truncated = true;
                dropped += read - accepted;
                // 排水超过上限即停止读取：管道写满后子进程阻塞，由超时或取消兜底结束。
                if (dropped > MaxDrainBytes) return;
            }
        }
    }

    public string Decode()
    {
        var (text, encoding) = TextDecoder.Decode(Content.Span);
        Encoding = encoding;
        return text;
    }
}

/// <summary>解析 Shell、组装启动参数并运行脚本。</summary>
internal static class CommandRunner
{
    public const int MaxScriptChars = 8192;

    public static readonly string[] ShellCandidates = OperatingSystem.IsWindows()
        ? ["pwsh", "powershell", "cmd"]
        : ["bash", "zsh", "sh"];

    /// <summary>按优先级找到第一个可用的 Shell；返回显示名与完整路径。</summary>
    public static (string Name, string Path) ResolveShell()
    {
        foreach (var shell in ShellCandidates)
        {
            var path = FindOnPath(shell);
            if (path is not null) return (shell, path);
        }

        throw new Fault("internal_error", "shell");
    }

    public static string[] BuildArguments(string shell, string script)
    {
        if (OperatingSystem.IsWindows())
        {
            return shell switch
            {
                "cmd" => ["/d", "/s", "/c", "chcp 65001>nul & " + script],
                _ => ["-NoLogo", "-NoProfile", "-NonInteractive", "-Command",
                    // 无 BOM 的 UTF-8：pwsh 默认 UTF8 带序言，会污染 stdout 管道。
                    "$u=[Text.UTF8Encoding]::new($false);" +
                    "[Console]::InputEncoding=$u;[Console]::OutputEncoding=$u;$OutputEncoding=$u;" + script]
            };
        }

        var prefix = "export PYTHONIOENCODING=utf-8; ";
        return shell switch
        {
            "bash" or "zsh" => ["-lc", prefix + script],
            _ => ["-c", prefix + script]
        };
    }

    public static async Task<CommandResult> RunAsync(
        string executablePath,
        string[] arguments,
        string workingDirectory,
        string? standardInput,
        CancellationToken ct)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executablePath,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = Encoding.UTF8,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);

        using var job = WindowsJobObject.TryCreate();
        using var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start()) throw new Fault("internal_error", "process");
            job?.Assign(process);
        }
        catch (Win32Exception ex)
        {
            throw new Fault("internal_error", ex.NativeErrorCode.ToString());
        }

        var stdout = new BoundedOutput();
        var stderr = new BoundedOutput();
        Task outTask = stdout.ReadAsync(process.StandardOutput.BaseStream, ct);
        Task errTask = stderr.ReadAsync(process.StandardError.BaseStream, ct);
        Task inTask = WriteInputAsync(process, standardInput, ct);
        try
        {
            await Task.WhenAll(outTask, errTask, inTask, process.WaitForExitAsync(ct)).ConfigureAwait(false);
            var so = stdout.Decode(); var se = stderr.Decode();
            return new CommandResult(process.ExitCode, so, se, stdout.Truncated, stderr.Truncated, TimedOut: false, stdout.Encoding, stderr.Encoding);
        }
        catch (OperationCanceledException)
        {
            // 取消或超时：结束整棵进程树，带回已捕获的输出，由调用方按自身令牌区分二者。
            job?.Dispose();
            TryKill(process);
            await WaitBrieflyAsync(process).ConfigureAwait(false);
            await Task.WhenAll(IgnoreAsync(outTask), IgnoreAsync(errTask)).ConfigureAwait(false);
            var so = stdout.Decode(); var se = stderr.Decode();
            return new CommandResult(-1, so, se, stdout.Truncated, stderr.Truncated, TimedOut: true, stdout.Encoding, stderr.Encoding);
        }
    }
    private static async Task WriteInputAsync(Process process, string? input, CancellationToken ct)
    {
        try
        {
            if (input is not null)
            {
                await process.StandardInput.WriteAsync(input.AsMemory(), ct).ConfigureAwait(false);
                await process.StandardInput.FlushAsync(ct).ConfigureAwait(false);
            }
            process.StandardInput.Close();
        }
        catch (IOException) { }            // 进程不读 stdin 即退出：管道已断，不是执行失败
        catch (ObjectDisposedException) { }
    }

    /// <summary>结束进程后短暂等待其退出，避免残留句柄拖住调用。</summary>
    private static async Task WaitBrieflyAsync(Process process)
    {
        try
        {
            await process.WaitForExitAsync(new CancellationTokenSource(TimeSpan.FromSeconds(3)).Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
    }

    private static async Task IgnoreAsync(Task task)
    {
        try { await task.ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
    }

    private static void TryKill(Process process)
    {
        try { process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
        catch (Win32Exception) { }
    }

    /// <summary>在当前进程 PATH 中查找可执行文件；Windows 无扩展名时同时尝试 .exe。</summary>
    internal static string? FindOnPath(string name)
    {
        string[] candidates = OperatingSystem.IsWindows() && string.IsNullOrEmpty(Path.GetExtension(name))
            ? [name, name + ".exe"]
            : [name];
        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var candidate in candidates)
            {
                string full;
                try { full = Path.GetFullPath(Path.Join(dir.Trim().Trim('"'), candidate)); }
                catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { continue; }
                if (File.Exists(full)) return full;
            }
        }

        return null;
    }
}