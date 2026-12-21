using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;

namespace Netor.Saynextor.App;

public sealed class DesktopApp : Application
{
    [STAThread]
    public static int Main(string[] args)
    {
        Environment.SetEnvironmentVariable("SAYNEXTOR_DATA_ROOT", AppContext.BaseDirectory);
        AppDomain.CurrentDomain.UnhandledException += StartupCrash.Record;
        Avalonia.Threading.Dispatcher.UIThread.UnhandledException += StartupCrash.RecordDispatcher;
        AppDomain.CurrentDomain.ProcessExit += (_, _) => StartupCrash.Note("process-exit");
        return StartDesktop(args);
    }

    private static int StartDesktop(string[] args) => AppBuilder.Configure<DesktopApp>()
        .UsePlatformDetect()
        .StartWithClassicDesktopLifetime(args, Avalonia.Controls.ShutdownMode.OnExplicitShutdown);

    public override void Initialize()
    {
        RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
        Styles.Add(new Avalonia.Themes.Fluent.FluentTheme());
        Ui.ApplyFormTheme(this);
        Resources["ButtonBackground"] = Ui.Selected;
        Resources["ControlCornerRadius"] = Ui.Compact;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            StartupCrash.Stage = "construct-window";
            desktop.MainWindow = new MainWindow();
            StartupCrash.Stage = "before-open";
            desktop.MainWindow.Opened += (_, _) => StartupCrash.Stage = "opened";
        }
        base.OnFrameworkInitializationCompleted();
    }
}
