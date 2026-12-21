using System.Diagnostics;
using System.Text;

namespace Netor.Saynextor.App;

internal static class StartupCrash
{
    internal static volatile string Stage = "desktop";

    // UI-thread exceptions never reach AppDomain.UnhandledException; they terminate the
    // process silently. Record them the same way so a vanishing window leaves a trace.
    internal static void RecordDispatcher(object? sender, Avalonia.Threading.DispatcherUnhandledExceptionEventArgs args)
    {
        try
        {
            var directory = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "data", "diagnostics"));
            var report = new StringBuilder().AppendLine($"{DateTime.UtcNow:O} pid={Environment.ProcessId} stage={Stage} dispatcher");
            Exception? current = args.Exception;
            for (var depth = 0; current != null && depth < 4; depth++, current = current.InnerException)
            {
                report.AppendLine($"{current.GetType().FullName} hr={current.HResult:X8}");
                foreach (var frame in new StackTrace(current, false).GetFrames().Take(16))
                {
                    var method = frame.GetMethod();
                    if (method?.DeclaringType is not { } type) continue;
                    report.AppendLine($"  {type.FullName}.{method.Name} IL={frame.GetILOffset()}");
                }
            }
            File.WriteAllText(Path.Combine(directory.FullName, "last-crash.log"), report.ToString());
        }
        catch (Exception) { }
        // Let the default behaviour stand: this is a diagnostic, not a recovery path.
        args.Handled = false;
    }

    // A clean exit also leaves a mark, so "vanished" and "exited" can be told apart.
    internal static void Note(string what)
    {
        try
        {
            var directory = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "data", "diagnostics"));
            File.AppendAllText(Path.Combine(directory.FullName, "lifecycle.log"),
                $"{DateTime.UtcNow:O} pid={Environment.ProcessId} {what} stage={Stage}\n");
        }
        catch (Exception) { }
    }

    internal static void Record(object sender, UnhandledExceptionEventArgs args)
    {
        if (!args.IsTerminating || args.ExceptionObject is not Exception error) return;
        try
        {
            var directory = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "data", "diagnostics"));
            var report = new StringBuilder().AppendLine($"{DateTime.UtcNow:O} pid={Environment.ProcessId} stage={Stage}");
            // Metadata only: never format the exception, arguments, file names or source paths.
            Exception? current = error;
            for (var depth = 0; current != null && depth < 4; depth++, current = current.InnerException)
            {
                report.AppendLine($"{current.GetType().FullName} hr={current.HResult:X8}");
                foreach (var frame in new StackTrace(current, false).GetFrames().Take(12))
                {
                    var method = frame.GetMethod();
                    if (method?.DeclaringType is not { } type) continue;
                    report.AppendLine($"  {type.FullName}.{method.Name} IL={frame.GetILOffset()}");
                }
            }
            File.WriteAllText(Path.Combine(directory.FullName, "last-crash.log"), report.ToString());
        }
        catch (Exception)
        {
            // Only the diagnostic operation failed. Runtime termination remains unchanged.
        }
    }
}
