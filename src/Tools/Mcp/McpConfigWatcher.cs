using System.Diagnostics;
using System.Threading.Channels;

namespace Netor.Saynextor.Tools.Mcp;

/// <summary>Coalesces top-level configuration changes into serialized reload requests.</summary>
public sealed class McpConfigWatcher : IDisposable, IAsyncDisposable
{
    private readonly FileSystemWatcher _watcher;
    private readonly CancellationTokenSource _stop;
    private readonly Task _worker;
    private readonly Lazy<Task> _dispose;
    private readonly TaskCompletionSource _watcherDisposed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    // Only the newest timestamp matters, including while a reload is in flight.
    private readonly Channel<long> _changes = Channel.CreateBounded<long>(new BoundedChannelOptions(1)
    {
        SingleReader = true,
        FullMode = BoundedChannelFullMode.DropOldest
    });

    /// <summary>
    /// Watches an existing configuration directory without requesting an initial reload.
    /// The callback receives the source "watcher" and a token canceled on shutdown.
    /// The quiet period defaults to 300 ms and applies across all files.
    /// </summary>
    public static McpConfigWatcher Start(string configDirectory, Func<string, CancellationToken, Task> reload,
        CancellationToken cancellationToken = default, TimeSpan? debounce = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configDirectory);
        ArgumentNullException.ThrowIfNull(reload);
        cancellationToken.ThrowIfCancellationRequested();
        var delay = debounce ?? TimeSpan.FromMilliseconds(300);
        if (delay < TimeSpan.FromMilliseconds(1) || delay.TotalMilliseconds > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(debounce));

        return new McpConfigWatcher(Path.GetFullPath(configDirectory), reload, cancellationToken, delay);
    }

    private McpConfigWatcher(string directory, Func<string, CancellationToken, Task> reload,
        CancellationToken cancellationToken, TimeSpan delay)
    {
        _watcher = new FileSystemWatcher(directory)
        {
            IncludeSubdirectories = false,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size
        };
        _stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try
        {
            _watcher.Created += OnChange;
            _watcher.Changed += OnChange;
            _watcher.Deleted += OnChange;
            _watcher.Renamed += OnRename;
            _watcher.Error += OnError;
            _watcher.EnableRaisingEvents = true;
            _worker = RunAsync(reload, delay, _stop.Token);
            _dispose = new Lazy<Task>(StopAsync);
        }
        catch
        {
            _watcher.Dispose();
            _stop.Dispose();
            throw;
        }
    }

    private static bool IsConfig(string? name)
    {
        if (string.IsNullOrEmpty(name) || name != Path.GetFileName(name) || name[0] is '.' or '~' or '#'
            || !name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            return false;

        var stem = name.AsSpan(0, name.Length - 5);
        return !stem.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)
            && !stem.EndsWith(".temp", StringComparison.OrdinalIgnoreCase)
            && !stem.EndsWith(".swp", StringComparison.OrdinalIgnoreCase)
            && !stem.EndsWith("~", StringComparison.Ordinal);
    }

    private void OnChange(object sender, FileSystemEventArgs e)
    {
        if (IsConfig(e.Name))
            _changes.Writer.TryWrite(Stopwatch.GetTimestamp());
    }

    private void OnRename(object sender, RenamedEventArgs e)
    {
        if (IsConfig(e.OldName) || IsConfig(e.Name))
            _changes.Writer.TryWrite(Stopwatch.GetTimestamp());
    }

    private static void OnError(object sender, ErrorEventArgs e) =>
        Report(e.GetException() is InternalBufferOverflowException ? "watcher_overflow" : "watcher_error");

    private static void Report(string code)
    {
        // Never forward paths, exception messages or configuration data to diagnostics.
        try { Console.Error.WriteLine($"[MCP] {code}"); }
        catch (Exception) { /* A closed diagnostic stream must not stop the watcher. */ }
    }

    private async Task RunAsync(Func<string, CancellationToken, Task> reload, TimeSpan delay, CancellationToken token)
    {
        // External cancellation must also close the watcher if the worker has already exited.
        token.Register(() =>
        {
            try { _watcher.Dispose(); }
            finally { _watcherDisposed.TrySetResult(); }
        });
        var reader = _changes.Reader;
        try
        {
            while (!token.IsCancellationRequested)
            {
                var last = await reader.ReadAsync(token).ConfigureAwait(false);
                do
                {
                    var remaining = delay - Stopwatch.GetElapsedTime(last);
                    if (remaining > TimeSpan.Zero)
                        await Task.Delay(remaining, token).ConfigureAwait(false);
                } while (reader.TryRead(out last));

                token.ThrowIfCancellationRequested();
                try
                {
                    await reload("watcher", token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                catch (Exception) { Report("watcher_reload_failed"); }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    /// <summary>Signals shutdown without waiting for an active callback, which may itself call Dispose.</summary>
    public void Dispose() => _ = _dispose.Value;

    /// <summary>Waits for the worker and resource cleanup. Call from outside the callback.</summary>
    public ValueTask DisposeAsync() => new(_dispose.Value);

    private async Task StopAsync()
    {
        try
        {
            try { await _stop.CancelAsync().ConfigureAwait(false); }
            catch (AggregateException) { Report("watcher_cancel_failed"); }

            // CancelAsync does not join callbacks already started by the linked token.
            await _watcherDisposed.Task.ConfigureAwait(false);
            await _worker.ConfigureAwait(false);
        }
        finally { _stop.Dispose(); }
    }
}
