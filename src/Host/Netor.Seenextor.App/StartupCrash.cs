using System.Diagnostics;
using System.Text;

namespace Netor.Seenextor.App;

internal static class StartupCrash
{
    internal static volatile string Stage = "desktop";

    internal static void Record(object sender, UnhandledExceptionEventArgs args)
    {
        if (!args.IsTerminating || args.ExceptionObject is not Exception error) return;
        try
        {
            var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(root)) return;
            var directory = Directory.CreateDirectory(Path.Combine(root, "Seenextor", "Diagnostics"));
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
