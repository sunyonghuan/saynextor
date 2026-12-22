namespace Netor.Saynextor.App;

// 托盘动画只在活跃态播放，idle 停止；帧名对应 Assets/Tray/<name>.ico。
internal enum TrayMotion { Still, Listening, Thinking, Speaking }

internal static class TrayFrames
{
    // 140ms ≈ 7fps：低于 100ms 托盘重绘跟不上，高于 200ms 看起来像卡顿。
    internal const int IntervalMs = 140;

    // 索引与 TrayMotion 取值一一对应。
    private static readonly string[][] Sets =
    [
        ["idle"],
        ["listen-1", "listen-2"],
        ["think-1", "think-2", "think-3"],
        ["speak-1", "speak-2"],
    ];

    internal static TrayMotion For(string? state) => state switch
    {
        "listening" => TrayMotion.Listening,
        "thinking" => TrayMotion.Thinking,
        "speaking" => TrayMotion.Speaking,
        _ => TrayMotion.Still,
    };

    internal static int Count(TrayMotion motion) => Sets[(int)motion].Length;

    internal static string Frame(TrayMotion motion, int step)
    {
        var set = Sets[(int)motion];
        return set[((step % set.Length) + set.Length) % set.Length];
    }

    internal static IEnumerable<string> All => Sets.SelectMany(set => set);
}
