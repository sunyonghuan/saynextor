using Avalonia.Controls;
using Netor.Seenextor.Core;

namespace Netor.Seenextor.App;

internal sealed partial class MainWindow
{
    private readonly BackgroundPolicy background = new();
    private TrayIcon? tray;
    private NativeMenuItem? trayHangup, trayInterrupt;
    private bool exitRequested;

    private void InitializeTray()
    {
        if (tray != null || _closing) return;
        TrayIcon? candidate = null;
        try
        {
            using var stream = new MemoryStream(Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAEAAAABACAYAAACqaXHeAAABa0lEQVR4nO3XyxHCMAxF0XREBfRFpazoBfZhApb1PnIiz2SJrXsyJLBtvTTrfnu8I5d73vSKBp8GBB2+DAQ7vCyEOrwMhDvcCuGOtSK4I60I7jgrgjvKiuCOsSK4I6wI7uGtCO6h7Qjuga0AzEFez/fPqwSCOlqFIY+fDWdCSABQ4QwIezz78ykEVnilPQ8BGPGIu8XaHwageoKjz4EAqN/jyDPTAJlBsncTgQCNz8Kh9ppGqBKvRggBoAdlIox+fhhAHa9CGAJAPHAUADOzTgFEh1ICROdtgP4K9EOwX4P9Q6h/CvefoTkA1CCuMyEAiLvpOgcGoEBg7P8FwELIDMrY8zA+CzAy9MjgyLdEGECFMHvR41EAaAjkTH8B0AgZCPQcQ/EMgAgG8+xhADaC4wrFN8DJEKbiz4KQil8dARK/KgI0fjUESvwqCNT46giS+KoI0vhKELbw/bps+H5dNny/Lht+tC4XvMr6ABv5EC/F7HAXAAAAAElFTkSuQmCC"));
            var menu = new NativeMenu();
            var show = new NativeMenuItem("显示主窗口");
            var settings = new NativeMenuItem("设置");
            trayHangup = new NativeMenuItem("挂断当前会话");
            trayInterrupt = new NativeMenuItem("打断当前回答");
            var exit = new NativeMenuItem("完全退出");
            show.Click += (_, _) => RestoreWindow();
            settings.Click += (_, _) => { RestoreWindow(); if (!_closing) Navigate(4); };
            trayHangup.Click += (_, _) => { if (!_closing) Hangup(); };
            trayInterrupt.Click += (_, _) => { if (!_closing) _ = _voice.InterruptAsync(); };
            exit.Click += (_, _) => { if (!_closing) { exitRequested = true; Close(); } };
            menu.Items.Add(show);
            menu.Items.Add(settings);
            menu.Items.Add(new NativeMenuItemSeparator());
            menu.Items.Add(trayInterrupt);
            menu.Items.Add(trayHangup);
            menu.Items.Add(new NativeMenuItemSeparator());
            menu.Items.Add(exit);
            candidate = new TrayIcon { Icon = new WindowIcon(stream), Menu = menu, ToolTipText = "Seenextor" };
            candidate.Clicked += (_, _) => RestoreWindow();
            candidate.IsVisible = true;
            tray = candidate;
            UpdateTray();
        }
        catch (Exception)
        {
            tray = null;
            candidate?.Dispose();
        }
    }

    private void RestoreWindow()
    {
        if (_closing) return;
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private void UpdateTray()
    {
        if (tray == null) return;
        tray.ToolTipText = $"Seenextor · {(Idle ? _wakeState : StateLabel)}";
        trayHangup!.IsEnabled = _launch != null || _snapshot.State is "starting" or "listening" or "thinking" or "speaking";
        trayInterrupt!.IsEnabled = _snapshot.State is "thinking" or "speaking";
    }
}
