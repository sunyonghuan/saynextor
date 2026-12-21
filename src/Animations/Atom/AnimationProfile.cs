global using AnimationLayer = Netor.Saynextor.Animations.Atom.ParticleLayer;
namespace Netor.Saynextor.Animations.Atom;

internal static class AnimationProfile
{
    internal const string Id = "atom", Title = "微元 · Atom";
    internal const double WakeSeconds = .22;
    internal const bool FadeCaption = true;
    // 桌面微元整体放大 50%（28 → 42 DIP），与小眸 Blink 一致；涟漪边距同倍放大。
    internal const double VisualScale = 1.5;
}