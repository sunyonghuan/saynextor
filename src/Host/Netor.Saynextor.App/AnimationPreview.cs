using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Netor.Saynextor.Animations.Atom;
using Netor.Saynextor.Animations.Blink;
using static System.Math;

namespace Netor.Saynextor.App;

// Settings-page preview for the selected animation. Built-in glass reuses SoundRing; Atom and
// Blink reuse the same layer source as their plugin windows, without starting a plugin process.
internal sealed class AnimationPreview : Border
{
    internal const double LayerSize = 64;
    private const double LayerScale = 1.55;
    private readonly ParticleLayer? atom;
    private readonly EyeLayer? blink;
    private readonly Func<bool> talking;
    private readonly Func<bool> animate;
    private readonly DispatcherTimer resume = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly System.Diagnostics.Stopwatch elapsed = new();
    private Action<TimeSpan>? frame;
    private double time;

    // null = built-in glass, atom/blink = embedded plugin layer, anything else = placeholder.
    internal static bool Supports(string? id) => id is null or "atom" or "blink";

    // height / layerScale 供概述卡片等较小区域复用：默认值保持动画表现页原来的 112 / 1.55。
    internal AnimationPreview(string? id, Func<bool> talking, Func<bool> animate, double height = 112, double layerScale = LayerScale)
    {
        this.talking = talking;
        this.animate = animate;
        Height = height;
        if (id is null)
        {
            Child = new SoundRing(new OrbClock(), talking, animate);
            return;
        }
        if (id is not ("atom" or "blink"))
        {
            Child = new TextBlock
            {
                Text = "该动画由独立进程渲染\n设置页暂不支持内嵌预览",
                Foreground = Brushes.Gray, FontSize = 12, TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
            return;
        }
        Control layer;
        if (id == "atom") atom = new ParticleLayer();
        else blink = new EyeLayer();
        layer = (Control?)atom ?? blink!;
        layer.Width = LayerSize;
        layer.Height = LayerSize;
        layer.HorizontalAlignment = HorizontalAlignment.Center;
        layer.VerticalAlignment = VerticalAlignment.Center;
        layer.RenderTransformOrigin = new RelativePoint(.5, .5, RelativeUnit.Relative);
        layer.RenderTransform = new ScaleTransform(layerScale, layerScale);
        Child = layer;

        resume.Tick += (_, _) => Tick();
        AttachedToVisualTree += (_, _) =>
        {
            void OnFrame(TimeSpan timestamp) { if (frame == OnFrame) Tick(); }
            frame = OnFrame;
            elapsed.Restart();
            TopLevel.GetTopLevel(this)?.RequestAnimationFrame(frame);
            resume.Start();
        };
        DetachedFromVisualTree += (_, _) => { frame = null; resume.Stop(); elapsed.Reset(); };
    }

    private void Tick()
    {
        if (frame == null || TopLevel.GetTopLevel(this) is not { } root) return;
        bool running = IsEffectivelyVisible && animate() && Bounds.Width > 0 && Bounds.Height > 0;
        if (!running)
        {
            elapsed.Reset();
            resume.Start();
            return;
        }
        resume.Stop();
        root.RequestAnimationFrame(frame);
        double dt = Min(.05, elapsed.Elapsed.TotalSeconds);
        elapsed.Restart();
        time += dt;
        bool on = talking();
        int phase = on ? 5 : 0;
        double level = on ? .52 + .22 * Sin(time * 7.3) : 0;
        var origin = new Point(LayerSize / 2, LayerSize / 2);
        if (atom != null)
        {
            atom.Origin = origin;
            atom.Mouse = default;
            atom.Hover = false;
            atom.Step(time, dt, phase, level, null, 0, 1, 0);
            atom.InvalidateVisual();
        }
        else if (blink != null)
        {
            blink.Origin = origin;
            blink.Mouse = default;
            blink.Hover = false;
            blink.Step(time, dt, phase, level, null, 0, 1, 0);
            blink.InvalidateVisual();
        }
    }
}
