using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Netor.Seenextor.App;

// The main HWND stays alive while hidden and receives TaskbarCreated broadcasts.
internal sealed unsafe partial class Win32Tray : IDisposable
{
    private const uint Add = 0, Modify = 1, Delete = 2;
    private const uint MessageFlag = 1, IconFlag = 2, TipFlag = 4;
    private const uint Callback = 0x8000 + 0x531; // WM_APP + private offset
    private const uint LeftUp = 0x202, RightUp = 0x205;
    private const uint Grayed = 1, Separator = 0x800;
    private const uint RightButton = 2, ReturnCommand = 0x100, NoNotify = 0x80;
    private readonly Window owner;
    private readonly Action<TrayCommand> execute;
    private readonly uint taskbarCreated;
    private readonly DispatcherTimer retry = new() { Interval = TimeSpan.FromSeconds(2) };
    private NotifyIconData data;
    private bool registered, disposed, menuOpen, interrupt, hangup;
    private string? tooltip;

    internal Win32Tray(Window window, Action<TrayCommand> execute)
    {
        owner = window;
        this.execute = execute;
        data.Window = window.TryGetPlatformHandle()?.Handle ?? 0;
        if (data.Window == 0) throw new InvalidOperationException("Missing tray owner HWND");
        data.Size = (uint)sizeof(NotifyIconData);
        data.Id = 1;
        data.CallbackMessage = Callback;
        data.Flags = MessageFlag | IconFlag | TipFlag;
        taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
        retry.Tick += Retry;
        data.Icon = LoadTrayIcon();
        if (data.Icon == 0) throw new InvalidOperationException("Missing tray HICON");
        try { Win32Properties.AddWndProcHookCallback(owner, WindowProc); }
        catch { DestroyIcon(data.Icon); throw; }
    }

    private static nint LoadTrayIcon()
    {
        // CreateIconFromResourceEx expects one frame. Prefer the closest ICO
        // size at or above the system small-icon size to avoid upscaling.
        int width = GetSystemMetrics(49), height = GetSystemMetrics(50);
        using var image = typeof(Win32Tray).Assembly.GetManifestResourceStream("Assets/Seenextor.ico")!;
        using var reader = new BinaryReader(image);
        image.Position = 4;
        int count = reader.ReadUInt16();
        int best = 0, offset = 0, length = 0;
        for (int i = 0; i < count; i++)
        {
            image.Position = 6 + 16 * i;
            int size = reader.ReadByte();
            if (size == 0) size = 256;
            if (best >= width ? size < width || size >= best : size <= best) continue;
            best = size;
            image.Position += 7;
            length = reader.ReadInt32();
            offset = reader.ReadInt32();
        }
        image.Position = offset;
        var frame = reader.ReadBytes(length);
        fixed (byte* pixels = frame)
            return CreateIconFromResourceEx(pixels, (uint)frame.Length, 1, 0x30000, width, height, 0);
    }

    internal void Update(string tip, bool canInterrupt, bool canHangup)
    {
        interrupt = canInterrupt;
        hangup = canHangup;
        if (disposed || (registered && tip == tooltip)) return;
        tooltip = tip;
        fixed (char* text = data.Tip)
        {
            int count = Math.Min(tip.Length, 127);
            tip.AsSpan(0, count).CopyTo(new Span<char>(text, 128));
            text[count] = '\0';
        }
        CheckRegistration();
    }

    private bool Notify(uint operation)
    {
        fixed (NotifyIconData* ptr = &data) return Shell_NotifyIconW(operation, ptr) != 0;
    }

    internal bool CheckRegistration()
    {
        if (disposed) return false;
        // MODIFY requires an existing (HWND, uID). Unlike a rectangle check this
        // also works in the overflow area, without changing the user's pinning.
        registered = (registered && Notify(Modify))
            || Notify(Add)
            || Notify(Modify);
        if (registered) retry.Stop();
        else if (!retry.IsEnabled) retry.Start();
        return registered;
    }

    private void Retry(object? sender, EventArgs args)
    {
        if (!disposed && !CheckRegistration() && !owner.IsVisible)
            execute(TrayCommand.Show);
    }

    private nint WindowProc(nint hwnd, uint message, nint wParam, nint lParam, ref bool handled)
    {
        if (disposed || hwnd != data.Window) return 0;
        if (taskbarCreated != 0 && message == taskbarCreated)
        {
            registered = false;
            Dispatcher.UIThread.Post(() => CheckRegistration());
        }
        // Default (pre-v4) callback layout: wParam is uID, lParam is the mouse message.
        if (message != Callback || (uint)wParam != data.Id) return 0;
        handled = true;
        if ((uint)lParam == LeftUp) execute(TrayCommand.Show);
        else if ((uint)lParam == RightUp && !menuOpen) ShowMenu();
        return 0;
    }

    private void ShowMenu()
    {
        if (GetCursorPos(out var point) == 0) return;
        var menu = CreatePopupMenu();
        if (menu == 0) return;
        menuOpen = true;
        int selected;
        try
        {
            AppendMenuW(menu, 0, (nuint)TrayCommand.Show, "显示主窗口");
            AppendMenuW(menu, 0, (nuint)TrayCommand.Settings, "设置");
            AppendMenuW(menu, Separator, 0, null);
            AppendMenuW(menu, interrupt ? 0 : Grayed, (nuint)TrayCommand.Interrupt, "打断当前回答");
            AppendMenuW(menu, hangup ? 0 : Grayed, (nuint)TrayCommand.Hangup, "挂断当前会话");
            AppendMenuW(menu, Separator, 0, null);
            AppendMenuW(menu, 0, (nuint)TrayCommand.Exit, "完全退出");
            // Required by TrackPopupMenu for notification icons, including hidden owners.
            SetForegroundWindow(data.Window);
            selected = TrackPopupMenu(menu, RightButton | ReturnCommand | NoNotify,
                point.X, point.Y, 0, data.Window, 0);
            PostMessageW(data.Window, 0, 0, 0); // WM_NULL makes the next popup dismiss correctly.
        }
        finally
        {
            DestroyMenu(menu);
            menuOpen = false;
        }
        if (!disposed && selected > 0) execute((TrayCommand)selected);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        retry.Stop();
        retry.Tick -= Retry;
        if (menuOpen) EndMenu();
        Notify(Delete);
        DestroyIcon(data.Icon);
        Win32Properties.RemoveWndProcHookCallback(owner, WindowProc);
    }

    // NOTIFYICONDATAW, including the trailing v4 fields (976 bytes on x64).
    [StructLayout(LayoutKind.Sequential)]
    private struct NotifyIconData
    {
        public uint Size;
        public nint Window;
        public uint Id, Flags, CallbackMessage;
        public nint Icon;
        public fixed char Tip[128];
        public uint State, StateMask;
        public fixed char Info[256];
        public uint Version;
        public fixed char InfoTitle[64];
        public uint InfoFlags;
        public Guid GuidItem;
        public nint BalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }

    [LibraryImport("shell32.dll")]
    private static partial int Shell_NotifyIconW(uint operation, NotifyIconData* data);
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint RegisterWindowMessageW(string name);
    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int index);
    [LibraryImport("user32.dll")]
    private static partial nint CreateIconFromResourceEx(byte* bits, uint size, int icon, uint version,
        int width, int height, uint flags);
    [LibraryImport("user32.dll")]
    private static partial int DestroyIcon(nint icon);
    [LibraryImport("user32.dll")]
    private static partial int GetCursorPos(out Point point);
    [LibraryImport("user32.dll")]
    private static partial nint CreatePopupMenu();
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int AppendMenuW(nint menu, uint flags, nuint id, string? text);
    [LibraryImport("user32.dll")]
    private static partial int SetForegroundWindow(nint window);
    [LibraryImport("user32.dll")]
    private static partial int TrackPopupMenu(nint menu, uint flags, int x, int y, int reserved, nint owner, nint rect);
    [LibraryImport("user32.dll")]
    private static partial int PostMessageW(nint window, uint message, nint wParam, nint lParam);
    [LibraryImport("user32.dll")]
    private static partial int EndMenu();
    [LibraryImport("user32.dll")]
    private static partial int DestroyMenu(nint menu);
}
