using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Layout;
using Avalonia.Threading;
using static Netor.Saynextor.App.Ui;
using static System.Math;

namespace Netor.Saynextor.App;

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

// 列表行的悬停扫光：沿用使用统计「账户卡」的 119° 白色高光带（#11FFFFFF），
// 鼠标进入时从左向右扫过一次即停；不加底色、不改边框。离开立即复位，
// 再次进入重新扫一次。减少动态效果时不扫光。
internal sealed class MarqueeRow : Decorator
{
    private readonly Func<bool> still;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly System.Diagnostics.Stopwatch watch = new();
    private bool attached, hover;
    private double shine = -1;
    private static readonly Color Sweep = Color.Parse("#11FFFFFF");
    private const double SweepMs = 640;

    public MarqueeRow(Func<bool> still, Control child)
    {
        this.still = still;
        Child = child;
        ClipToBounds = false;
        timer.Tick += (_, _) => Step();
    }

    protected override void OnAttachedToVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        attached = true;
        PropertyChanged += OnProperty;
        Tick();
    }

    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        attached = false;
        timer.Stop();
        PropertyChanged -= OnProperty;
    }

    private void OnProperty(object? sender, Avalonia.AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsPointerOverProperty) Tick();
    }

    private void Tick()
    {
        hover = IsPointerOver;
        if (!hover || still())
        {
            shine = -1;
            timer.Stop();
            InvalidateVisual();
            return;
        }
        shine = 0;
        watch.Restart();
        if (attached && !timer.IsEnabled) timer.Start();
        InvalidateVisual();
    }

    private void Step()
    {
        if (!attached || !hover || still()) { shine = -1; timer.Stop(); InvalidateVisual(); return; }
        shine = watch.Elapsed.TotalMilliseconds / SweepMs;
        if (shine >= 1) { shine = -1; timer.Stop(); }
        InvalidateVisual();
    }

    private static SolidColorBrush Tint(Color tone, byte alpha) => new(Color.FromArgb(alpha, tone.R, tone.G, tone.B));

    // 与账户卡相同：角度投到矩形上的 CSS 线性渐变。
    private static LinearGradientBrush Wash(double degrees, double width, double height,
        params (double At, Color Color)[] stops)
    {
        double x = Math.Sin(degrees * Math.PI / 180), y = -Math.Cos(degrees * Math.PI / 180);
        double radius = (Math.Abs(width * x) + Math.Abs(height * y)) / 2;
        x *= radius / width;
        y *= radius / height;
        var brush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(.5 - x, .5 - y, RelativeUnit.Relative),
            EndPoint = new RelativePoint(.5 + x, .5 + y, RelativeUnit.Relative)
        };
        foreach (var (at, color) in stops) brush.GradientStops.Add(new GradientStop(color, at));
        return brush;
    }

    public override void Render(DrawingContext context)
    {
        if (shine < 0) return;
        double w = Bounds.Width, h = Bounds.Height;
        if (w <= 1 || h <= 1) return;
        var rect = new RoundedRect(new Rect(Bounds.Size), Compact);
        // 带子中心从 -0.2 扫到 1.2，与账户卡 sweep 位移同轨迹；边缘柔和衰减。
        double center = -0.2 + 1.4 * shine;
        double Strength(double at) => Math.Clamp(1 - Math.Abs(at - center) / 0.18, 0, 1);
        var stops = new List<(double At, Color Color)> { (0, Tint(Sweep, (byte)Math.Round(Sweep.A * Strength(0))).Color) };
        foreach (double at in new[] { center - 0.18, center, center + 0.18, 1.0 })
        {
            if (at <= 0 || at >= 1) continue;
            stops.Add((at, Tint(Sweep, (byte)Math.Round(Sweep.A * Strength(at))).Color));
        }
        stops.Add((1, Tint(Sweep, (byte)Math.Round(Sweep.A * Strength(1))).Color));
        context.DrawRectangle(Wash(119, w, h, stops.ToArray()), null, rect);
    }
}

// 概述状态卡片的美术状态图：每张卡片传入自己的绘制回调，tick 只在动画运行时递增；
// 离开可视树即停表，减少动态效果时只画静止帧。
internal sealed class StateArt : Control
{
    private readonly Func<bool> animate;
    private readonly Action<DrawingContext, Rect, double, bool> paint;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private double tick;
    private bool attached;

    public StateArt(Func<bool> animate, Action<DrawingContext, Rect, double, bool> paint)
    {
        this.animate = animate;
        this.paint = paint;
        MinHeight = 40;
        VerticalAlignment = VerticalAlignment.Stretch;
        IsHitTestVisible = false;
        ClipToBounds = false;
        timer.Tick += (_, _) => { tick++; InvalidateVisual(); };
    }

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
        paint(context, new Rect(Bounds.Size), moving ? tick : 0, moving);
    }
}
