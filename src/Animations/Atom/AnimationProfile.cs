global using AnimationLayer = Netor.Saynextor.Animations.Atom.ParticleLayer;
namespace Netor.Saynextor.Animations.Atom;

internal static class AnimationProfile
{
    internal const string Id = "atom", Title = "微元 · Atom";
    internal const double WakeSeconds = .22;
    internal const bool FadeCaption = true;
    // 全局缩放已撤销：待机簇在 ParticleLayer 内按 idle 权重放大 1.5 倍，胶囊右侧独立。
    internal const double VisualScale = 1;
}