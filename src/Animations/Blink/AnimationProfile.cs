global using AnimationLayer = Netor.Saynextor.Animations.Blink.EyeLayer;
namespace Netor.Saynextor.Animations.Atom;

internal static class AnimationProfile
{
    internal const string Id = "blink", Title = "小眸 · Blink";
    internal const double WakeSeconds = .95;
    internal const bool FadeCaption = false;
    // 桌面悬浮眼睛整体放大 50%（28 → 42 DIP），字幕底板与命中区同步放大。
    internal const double VisualScale = 1.5;
}