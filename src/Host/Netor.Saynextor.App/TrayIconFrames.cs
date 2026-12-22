using System.Runtime.InteropServices;

namespace Netor.Saynextor.App;

// 托盘图标取自内嵌的 Assets/Tray/<name>.ico；每个 ICO 内含 16/24/32/48/64 多帧，
// 加载时挑不小于系统小图标尺寸的最小一帧，避免放大发虚。
internal static unsafe partial class TrayIconFrames
{
    internal const int DefaultSize = 16;

    internal static int SystemSize()
    {
        // 托盘图标画在主任务栏上，属于系统 DPI：16px @ 96dpi，150% 时 24px，200% 时 32px。
        int dpi = 96;
        try { if (GetDpiForSystem() > 0) dpi = (int)GetDpiForSystem(); }
        catch (EntryPointNotFoundException) { }
        int size = (int)Math.Round(DefaultSize * dpi / 96.0);
        return Math.Clamp(size, 16, 64);
    }

    internal static byte[] Frame(string name, int pixels, out int actual)
    {
        actual = 0;
        using var image = typeof(TrayIconFrames).Assembly.GetManifestResourceStream($"Assets/Tray/{name}.ico")
            ?? throw new InvalidOperationException($"Missing tray frame {name}");
        using var reader = new BinaryReader(image);
        image.Position = 4;
        int count = reader.ReadUInt16();
        int best = 0, offset = 0, length = 0;
        for (int i = 0; i < count; i++)
        {
            image.Position = 6 + 16 * i;
            int size = reader.ReadByte();
            if (size == 0) size = 256;
            if (best >= pixels ? size < pixels || size >= best : size <= best) continue;
            best = size;
            image.Position += 7;
            length = reader.ReadInt32();
            offset = reader.ReadInt32();
        }
        if (length <= 0) throw new InvalidDataException($"Empty tray frame {name}");
        actual = best;
        image.Position = offset;
        return reader.ReadBytes(length);
    }

    internal static nint Load(string name, int pixels)
    {
        var frame = Frame(name, pixels, out int actual);
        fixed (byte* bits = frame)
            return CreateIconFromResourceEx(bits, (uint)frame.Length, 1, 0x30000, actual, actual, 0);
    }

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForSystem();
    [LibraryImport("user32.dll")]
    private static partial nint CreateIconFromResourceEx(byte* bits, uint size, int icon, uint version,
        int width, int height, uint flags);
    [LibraryImport("user32.dll")]
    internal static partial int DestroyIcon(nint icon);
}
