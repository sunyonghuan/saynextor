using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using static Netor.Seenextor.App.Ui;
using static System.Math;

namespace Netor.Seenextor.App;

// Small looping indicators. Both stop their timer when detached and freeze under reduced motion.
internal sealed class Spinner : Control
{
    private readonly Func<bool> animate;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly Color tone;
    private double phase;
    private bool attached;

    public Spinner(Func<bool>? animate = null, int size = 16, IBrush? stroke = null)
    {
        this.animate = animate ?? (() => true);
        Width = Height = size;
        Stroke = stroke ?? Lavender;
        tone = Stroke is ISolidColorBrush solid ? solid.Color : Lavender.Color;
        IsHitTestVisible = false;
        timer.Tick += (_, _) => { phase = (phase + 0.045) % 1.0; InvalidateVisual(); };
    }

    public IBrush Stroke { get; set; }

    protected override void OnAttachedToVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        attached = true;
        if (animate()) timer.Start();
    }

    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        attached = false;
        timer.Stop();
    }

    public override void Render(DrawingContext context)
    {
        if (!attached) return;
        bool moving = animate();
        if (moving && !timer.IsEnabled) timer.Start();
        if (!moving) timer.Stop();
        double cx = Bounds.Width / 2;
        double cy = Bounds.Height / 2;
        double maxR = Max(2, Min(cx, cy) - 1);
        double inner = maxR * 0.45;
        double outer = maxR;
        const int spokes = 8;
        // Classic 8-spoke radial loader: each spoke fades smoothly in sequence around the exact center.
        // No full circle + arc overlap; every spoke uses the same (cx, cy) origin.
        for (int i = 0; i < spokes; i++)
        {
            double angle = (i * 2 * PI / spokes) - PI / 2;
            double head = moving ? phase * spokes : 0;
            double dist = (head - i + spokes) % spokes;
            double alpha = moving ? 0.18 + 0.82 * Pow(1.0 - dist / spokes, 1.8) : (i < 3 ? 0.95 - i * 0.25 : 0.22);
            var brush = new SolidColorBrush(Color.FromArgb((byte)Clamp(alpha * tone.A, 24, 255), tone.R, tone.G, tone.B));
            var pen = new Pen(brush, 1.6, lineCap: PenLineCap.Round);
            double cos = Cos(angle), sin = Sin(angle);
            context.DrawLine(pen, new Point(cx + inner * cos, cy + inner * sin), new Point(cx + outer * cos, cy + outer * sin));
        }
    }
}

internal sealed class Equalizer : Control
{
    private readonly Func<bool> animate;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private double tick;
    private bool attached;

    public Equalizer(Func<bool>? animate = null, int size = 16, IBrush? stroke = null, int interval = 50)
    {
        this.animate = animate ?? (() => true);
        Width = Height = size;
        Stroke = stroke ?? Lavender;
        IsHitTestVisible = false;
        timer.Interval = TimeSpan.FromMilliseconds(interval);
        timer.Tick += (_, _) => { tick++; InvalidateVisual(); };
    }

    public IBrush Stroke { get; set; }

    protected override void OnAttachedToVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        attached = true;
        if (animate()) timer.Start();
    }

    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        attached = false;
        timer.Stop();
    }

    public override void Render(DrawingContext context)
    {
        if (!attached) return;
        bool moving = animate();
        if (moving && !timer.IsEnabled) timer.Start();
        if (!moving) timer.Stop();
        var pen = new Pen(Stroke, 2, lineCap: PenLineCap.Round);
        double w = Bounds.Width, h = Bounds.Height;
        // Four bars rise and fall in sequence; reduced motion freezes them at mid height.
        for (int i = 0; i < 4; i++)
        {
            double phase = moving ? Sin((tick + i * 2.2) * 0.55) : 0.2 * (i - 1.5);
            double bar = h * (0.25 + 0.3 * (phase + 1) / 2);
            double x = w * (0.18 + i * 0.215);
            context.DrawLine(pen, new Point(x, (h - bar) / 2), new Point(x, (h + bar) / 2));
        }
    }
}

// Soft rings that leave the live overview button. Drawn behind the button itself so the
// control keeps its 28 DIP size while the motion carries the state. Stops off-screen.
internal sealed class TalkHalo : Control
{
    private readonly Func<bool> live;
    private readonly Func<bool> animate;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private double tick, energy;

    public TalkHalo(Func<bool> live, Func<bool> animate)
    {
        this.live = live;
        this.animate = animate;
        Width = Height = 44;
        ClipToBounds = false;
        IsHitTestVisible = false;
        timer.Tick += (_, _) =>
        {
            tick++;
            energy += ((live() ? 1 : 0) - energy) * 0.25;
            if (!live() && energy < 0.02) { energy = 0; timer.Stop(); }
            InvalidateVisual();
        };
    }

    // Called when the session state flips; the timer only runs while a ring is visible.
    public void Notify()
    {
        if (live())
        {
            energy = Max(energy, animate() ? 0.35 : 1);
            if (animate() && !timer.IsEnabled) timer.Start();
        }
        InvalidateVisual();
    }

    protected override void OnAttachedToVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Notify();
    }

    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        timer.Stop();
    }

    public override void Render(DrawingContext context)
    {
        if (energy <= 0.01) return;
        if (live() && animate() && !timer.IsEnabled) timer.Start();
        var center = new Point(Bounds.Width / 2, Bounds.Height / 2);
        double max = Min(Bounds.Width, Bounds.Height) / 2 - 1;
        // Two rings on one 1.2 s phase, half a cycle apart. Reduced motion keeps a still pair.
        bool moving = animate();
        for (int i = 0; i < 2; i++)
        {
            double phase = moving ? (tick / 24 + i * 0.5) % 1 : 0.3 + i * 0.32;
            double radius = 15 + (max - 15) * phase;
            double alpha = 0.5 * (1 - phase) * energy;
            if (alpha <= 0.01) continue;
            var pen = new Pen(new SolidColorBrush(Color.FromArgb((byte)Clamp(alpha * 255, 0, 255), 0xFF, 0x86, 0x8D)),
                1.5, lineCap: PenLineCap.Round);
            context.DrawEllipse(null, pen, center, radius, radius);
        }
    }
}
