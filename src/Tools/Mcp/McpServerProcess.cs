using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Netor.Saynextor.Tools.Mcp;

/// <summary>Owns a spawned stdio MCP process and its redirected streams.</summary>
public sealed class McpServerProcess : IDisposable
{
    private readonly Task _stderrDrain;
    private int _disposed;

    private McpServerProcess(Process process)
    {
        Process = process;
        StandardInput = process.StandardInput.BaseStream;
        StandardOutput = process.StandardOutput.BaseStream;
        _stderrDrain = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        process.EnableRaisingEvents = true;
        process.Exited += OnProcessExited;
        if (process.HasExited)
            Dispose();
    }

    public Process Process { get; }
    public Stream StandardInput { get; }
    public Stream StandardOutput { get; }

    public static McpServerProcess Start(McpConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentException.ThrowIfNullOrWhiteSpace(config.Command);

        var startInfo = new ProcessStartInfo
        {
            FileName = config.Command,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in config.Arguments)
            startInfo.ArgumentList.Add(argument);
        if (!string.IsNullOrWhiteSpace(config.WorkingDirectory))
            startInfo.WorkingDirectory = config.WorkingDirectory;
        foreach (var pair in config.Environment)
            startInfo.Environment[pair.Key] = pair.Value;

        var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
                throw new InvalidOperationException($"Failed to start MCP process '{config.Command}'.");
            return new McpServerProcess(process);
        }
        catch
        {
            process.Dispose();
            throw;
        }
    }

    private void OnProcessExited(object? sender, EventArgs e) => Dispose();

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        Process.Exited -= OnProcessExited;
        StandardInput.Dispose();
        StandardOutput.Dispose();
        Process.StandardError.Dispose();
        Process.Dispose();
        GC.SuppressFinalize(this);
    }
}
