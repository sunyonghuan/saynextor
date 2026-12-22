using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Netor.Saynextor.Core;

namespace Netor.Saynextor.App;

internal enum TrayCommand { Show = 1, Settings, Interrupt, Hangup, Exit }

internal sealed partial class MainWindow
{
    private readonly BackgroundPolicy background = new();
    private bool exitRequested;
    private Win32Tray? windowsTray;
    private TrayIcon? tray;
    private NativeMenuItem? trayHangup, trayInterrupt;
    // 非 Windows 分支（macOS）用 Avalonia TrayIcon 换图：同一套帧名，同一节奏。
    private readonly DispatcherTimer trayMotion = new() { Interval = TimeSpan.FromMilliseconds(TrayFrames.IntervalMs) };
    private readonly Dictionary<string, WindowIcon> trayFrames = new();
    private TrayMotion trayKind;
    private string trayShown = "";
    private int trayStep;

    private void InitializeTray()
    {
        if (windowsTray != null || tray != null || _closing) return;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                windowsTray = new Win32Tray(this, RunTrayCommand);
            }
            else if (Application.Current is { } app)
            {
                var menu = new NativeMenu();
                NativeMenuItem Add(string label, TrayCommand command)
                {
                    var item = new NativeMenuItem(label);
                    item.Click += (_, _) => RunTrayCommand(command);
                    menu.Items.Add(item);
                    return item;
                }
                Add("显示主窗口", TrayCommand.Show);
                Add("设置", TrayCommand.Settings);
                menu.Items.Add(new NativeMenuItemSeparator());
                trayInterrupt = Add("打断当前回答", TrayCommand.Interrupt);
                trayHangup = Add("挂断当前会话", TrayCommand.Hangup);
                menu.Items.Add(new NativeMenuItemSeparator());
                Add("完全退出", TrayCommand.Exit);
                tray = new TrayIcon { Icon = Icon, Menu = menu, IsVisible = true };
                tray.Clicked += (_, _) => RestoreWindow();
                trayMotion.Tick += (_, _) => { trayStep++; ShowTrayFrame(); };
                ShowTrayFrame();   // 初始一帧与 Win32 分支一致：idle 静态眼
                // Avalonia 12 creates the native implementation on attach.
                var icons = TrayIcon.GetIcons(app);
                if (icons == null) TrayIcon.SetIcons(app, new TrayIcons { tray });
                else icons.Add(tray);
            }
            UpdateTray();
        }
        catch (Exception)
        {
            DisposeTray();
        }
    }

    private bool CanHideToTray()
    {
        if (_closing || exitRequested) return false;
        if (OperatingSystem.IsWindows()) return windowsTray?.CheckRegistration() == true;
        // Do not assume Linux has a status notifier host.
        return OperatingSystem.IsMacOS() && tray is { IsVisible: true, NativeMenuExporter: not null };
    }

    private void DisposeTray()
    {
        windowsTray?.Dispose();
        windowsTray = null;
        trayMotion.Stop();
        if (tray is not { } icon) return;
        tray = null;
        trayShown = "";
        trayHangup = trayInterrupt = null;
        if (Application.Current is { } app) TrayIcon.GetIcons(app)?.Remove(icon);
        icon.Dispose();
        foreach (var frame in trayFrames.Values) frame.Dispose();
        trayFrames.Clear();
    }

    private void ShowTrayFrame()
    {
        if (tray == null) return;
        var name = TrayFrames.Frame(trayKind, trayStep);
        if (name == trayShown) return;
        if (!trayFrames.TryGetValue(name, out var icon))
        {
            using var stream = typeof(MainWindow).Assembly.GetManifestResourceStream($"Assets/Tray/{name}.ico");
            if (stream == null) return;
            trayFrames.Add(name, icon = new WindowIcon(stream));
        }
        trayShown = name;
        tray.Icon = icon;
    }

    private void RequestExit()
    {
        if (_closing || exitRequested) return;
        exitRequested = true;
        Close();
    }

    private void RunTrayCommand(TrayCommand command)
    {
        if (_closing || exitRequested) return;
        switch (command)
        {
            case TrayCommand.Show: RestoreWindow(); break;
            case TrayCommand.Settings: RestoreWindow(); Navigate(PageSettings); break;
            case TrayCommand.Interrupt when CanTrayInterrupt: _ = _voice.InterruptAsync(); break;
            case TrayCommand.Hangup when CanTrayHangup: Hangup(); break;
            case TrayCommand.Exit: RequestExit(); break;
        }
    }

    private void RestoreWindow()
    {
        if (_closing) return;
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private bool CanTrayInterrupt => _snapshot.State is "thinking" or "speaking";
    private bool CanTrayHangup => _launch != null || CanTrayInterrupt || _snapshot.State is "starting" or "listening";

    private void UpdateTray()
    {
        if (_closing || (tray == null && windowsTray == null)) return;
        var tip = $"Saynextor · {(Idle ? _wakeState : StateLabel)}";
        var motion = TrayFrames.For(Idle ? null : _snapshot.State);
        windowsTray?.Update(tip, CanTrayInterrupt, CanTrayHangup, motion);
        if (tray == null) return;
        tray.ToolTipText = tip;
        trayHangup!.IsEnabled = CanTrayHangup;
        trayInterrupt!.IsEnabled = CanTrayInterrupt;
        if (motion != trayKind)
        {
            trayKind = motion;
            trayStep = 0;
            if (motion == TrayMotion.Still) trayMotion.Stop();
            else if (!trayMotion.IsEnabled) trayMotion.Start();
        }
        ShowTrayFrame();
    }
}
