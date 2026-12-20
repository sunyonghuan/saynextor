using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using TKCode.Arc;

namespace Netor.Seenextor.App;

public sealed class DesktopApp : Application
{
    [STAThread]
    public static void Main(string[] args) => AppBuilder.Configure<DesktopApp>()
        .UsePlatformDetect()
        .UseArc(arc => arc.UseArcControls()
            .WithTheme(t => t.Appearance(ArcAppearance.Dark).Accent(ArcAccentPreset.Violet)))
        .StartWithClassicDesktopLifetime(args);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new MainWindow();
        base.OnFrameworkInitializationCompleted();
    }
}
