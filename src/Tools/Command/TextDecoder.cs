using System.Runtime.InteropServices;
using System.Text;

namespace Netor.Saynextor.Tools.Command;

/// <summary>
/// 输出解码：先按严格 UTF-8 校验，通过即 UTF-8；否则在 Windows 上按系统 ANSI 代码页（中文系统为 GBK）
/// 经 MultiByteToWideChar 解码，其他平台回退 Latin1。所有结果统一为 .NET UTF-16 字符串，
/// 回复帧以 UTF-8 序列化，调用方无需关心源编码。
/// </summary>
internal static class TextDecoder
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>解码并返回实际使用的编码名（utf-8 / gbk / latin1）。</summary>
    public static (string Text, string Encoding) Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length == 0) return (string.Empty, "utf-8");
        // 截断可能切掉末尾多字节序列：先去掉末尾最多 3 个不完整字节再严格校验。
        var body = TrimTrailingIncompleteUtf8(bytes);
        try
        {
            var text = StrictUtf8.GetString(body);
            // pwsh 等会把 stdin/stdout 的 BOM 原样透传；统一 UTF-8 后开头不应残留 U+FEFF。
            if (text.Length > 0 && text[0] == '\uFEFF') text = text[1..];
            return (text, "utf-8");
        }
        catch (DecoderFallbackException) { }

        if (OperatingSystem.IsWindows())
        {
            return (DecodeWindowsAnsi(body), "gbk");
        }

        return (Encoding.Latin1.GetString(body), "latin1");
    }

    /// <summary>末尾若是 UTF-8 续字节（10xxxxxx）则回退到首个前导字节处。</summary>
    private static ReadOnlySpan<byte> TrimTrailingIncompleteUtf8(ReadOnlySpan<byte> bytes)
    {
        var cut = bytes.Length;
        while (cut > 0 && (bytes[cut - 1] & 0xC0) == 0x80 && bytes.Length - cut < 3) cut--;
        if (cut > 0 && (bytes[cut - 1] & 0x80) != 0 && bytes.Length - cut < 3) cut--;
        return bytes[..cut];
    }

    private static unsafe string DecodeWindowsAnsi(ReadOnlySpan<byte> bytes)
    {
        // CP_ACP = 0：当前系统 ANSI 代码页。中文 Windows 为 936（GBK），与控制台程序默认输出一致。
        fixed (byte* input = bytes)
        {
            var length = MultiByteToWideChar(0, 0, input, bytes.Length, null, 0);
            if (length == 0) return string.Empty;
            var wide = new char[length];
            fixed (char* output = wide)
            {
                MultiByteToWideChar(0, 0, input, bytes.Length, output, length);
            }
            return new string(wide);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static unsafe extern int MultiByteToWideChar(uint codePage, uint flags, byte* input, int inputLength, char* output, int outputLength);
}