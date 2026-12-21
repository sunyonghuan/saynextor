using Avalonia;
using Avalonia.Controls;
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
        if (tray is not { } icon) return;
        tray = null;
        trayHangup = trayInterrupt = null;
        if (Application.Current is { } app) TrayIcon.GetIcons(app)?.Remove(icon);
        icon.Dispose();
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
        windowsTray?.Update(tip, CanTrayInterrupt, CanTrayHangup);
        if (tray == null) return;
        tray.ToolTipText = tip;
        trayHangup!.IsEnabled = CanTrayHangup;
        trayInterrupt!.IsEnabled = CanTrayInterrupt;
    }
}
