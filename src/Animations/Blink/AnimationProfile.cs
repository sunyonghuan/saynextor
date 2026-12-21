global using AnimationLayer = Netor.Saynextor.Animations.Blink.EyeLayer;
namespace Netor.Saynextor.Animations.Atom;

internal static class AnimationProfile
{
    internal const string Id = "blink", Title = "小眸 · Blink";
    internal const double WakeSeconds = .95;
    internal const bool FadeCaption = false;
    // 全局缩放已撤销：眼睛/装饰在 EyeLayer 内按 1.5 倍绘制，胶囊右侧独立，不再整体缩放窗口。
    internal const double VisualScale = 1;
}