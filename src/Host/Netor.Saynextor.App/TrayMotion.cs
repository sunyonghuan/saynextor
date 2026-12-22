namespace Netor.Saynextor.App;

// 托盘动画只在活跃态播放，idle 停止；帧名对应 Assets/Tray/<name>.ico。
internal enum TrayMotion { Still, Listening, Thinking, Speaking }

internal static class TrayFrames
{
    // 350ms/帧 ≈ 2.9fps：2 帧状态一圈 0.7s、3 帧的思考一圈 1.05s，接近呼吸节奏。
    // 140ms 实测太跳；超过 500ms 又会像卡住没反应，区间 250~500 可调。
    internal const int IntervalMs = 350;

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
