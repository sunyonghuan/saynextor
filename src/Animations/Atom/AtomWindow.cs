using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Netor.Saynextor.Animations.Core;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using static System.Math;

namespace Netor.Saynextor.Animations.Atom;

internal sealed class AtomWindow : Window
{
    private static readonly double S = AnimationProfile.VisualScale;
    private readonly AtomPipe pipe;
    private readonly AnimationLayer layer = new();
    private readonly WindowPosition positionStore = new(AnimationProfile.Id);
    private readonly DispatcherTimer saveDelay = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private bool moved;
    private PixelPoint center;
    private PixelVector? grab;
    private double last, started, extension;
    private int side = 1;
    private string? previous, caption;
    private TextLayout? line;
    private double layoutRoom, extra, scroll, closing, gain;
    private static readonly IBrush Ink = Brush.Parse("#f4fcff");
    private bool closed;

    internal AtomWindow(AtomPipe pipe)
    {
        this.pipe = pipe;
        Title = AnimationProfile.Title;
        Width = Height = 28 * S;
        // 以动画锚点为不动点缩放：绘制层左上角放在 (1-S)*Origin，
        // 使 DIP 点 Origin 经缩放后仍落在窗口像素 Origin 上。
        if (S != 1)
        {
            // 以布局左上角为不动点纯缩放：绘制层锚点取 (left/S, top/S)，
            // 缩放后恰好落在窗口 DIP (left, top)，边距 pad 已含 S，无需平移补偿。
            layer.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
            layer.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top;
            layer.RenderTransformOrigin = new RelativePoint(0, 0, RelativeUnit.Absolute);
            layer.RenderTransform = new ScaleTransform(S, S);
        }
        CanResize = ShowInTaskbar = ShowActivated = false;
        Topmost = true;
        WindowDecorations = WindowDecorations.None;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        Background = Brushes.Transparent;
        TransparencyBackgroundFallback = Brushes.Transparent;
        Content = layer;
        saveDelay.Tick += (_, _) => SavePosition();
        Opened += (_, _) =>
        {
            if (positionStore.Load() is { } saved && Screens.All.Any(s => s.Bounds.Contains(saved)))
                center = saved;
            else if (Screens.Primary is { } screen)
            {
                var area = screen.WorkingArea;
                center = new(area.Center.X, area.Y + (int)Round(area.Height * .8));
            }
            ClampCenter();
            var radius = (int)Round(14 * S * RenderScaling);
            Position = new PixelPoint(center.X - radius, center.Y - radius);
            RequestAnimationFrame(Frame);
        };
        Closed += (_, _) => { closed = true; SavePosition(); line?.Dispose(); };
        PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            grab = this.PointToScreen(e.GetPosition(this)) - center;
            layer.Mouse = default;
            layer.Hover = false;
            e.Pointer.Capture(this);
        };
        PointerMoved += (_, e) =>
        {
            var point = this.PointToScreen(e.GetPosition(this));
            if (grab is { } offset) MoveCenter(point - offset);
            else
            {
                layer.Hover = true;
                layer.Mouse = new((point.X - center.X) / RenderScaling, (point.Y - center.Y) / RenderScaling);
            }
        };
        PointerReleased += (_, e) => { grab = null; SavePosition(); e.Pointer.Capture(null); };
        PointerCaptureLost += (_, _) => { grab = null; SavePosition(); };
        PointerExited += (_, _) => { layer.Mouse = default; layer.Hover = false; };
        KeyDown += (_, e) =>
        {
            var step = (int)Round(8 * RenderScaling);
            var delta = e.Key switch
            {
                Key.Left => new PixelVector(-step, 0), Key.Right => new PixelVector(step, 0),
                Key.Up => new PixelVector(0, -step), Key.Down => new PixelVector(0, step), _ => default
            };
            MoveCenter(center + delta);
        };
    }

    private void ClampCenter()
    {
        if ((Screens.ScreenFromPoint(center) ?? Screens.Primary) is not { } screen) return;
        center = Constrain(center, screen.WorkingArea, (int)Round(14 * S * screen.Scaling));
    }

    private static PixelPoint Constrain(PixelPoint point, PixelRect area, int margin) =>
        new(Clamp(point.X, area.X + margin, Max(area.X + margin, area.Right - margin)),
            Clamp(point.Y, area.Y + margin, Max(area.Y + margin, area.Bottom - margin)));

    private void MoveCenter(PixelPoint next)
    {
        if (next == center) return;
        var before = center;
        center = next;
        ClampCenter();
        if (center == before) return;
        moved = true;
        saveDelay.Stop();
        if (grab == null) saveDelay.Start();
    }

    private void SavePosition()
    {
        saveDelay.Stop();
        if (!moved) return;
        moved = false;
        positionStore.Save(center);
    }

    private void Frame(TimeSpan clock)
    {
        if (closed) return;
        RequestAnimationFrame(Frame);
        if (pipe.Latest is not { } view || (Screens.ScreenFromPoint(center) ?? Screens.Primary) is not { } screen) return;
        var area = screen.WorkingArea;
        var scale = RenderScaling;
        var t = clock.TotalSeconds;
        var dt = last == 0 ? 0 : Clamp(t - last, 0, .05);
        last = t;
        if (view.State == "starting" && previous == "idle") started = t + AnimationProfile.WakeSeconds;
        // A short stopping event may be coalesced away by the pipe reader.
        bool ending = view.State is "idle" or "stopping";
        if (!ending) closing = 0;
        else if (previous is not (null or "idle" or "stopping")) closing = .48;
        closing = Max(0, closing - dt);
        previous = view.State;
        var phase = view.Waking(Environment.TickCount64) ? 1 : closing > 0 ? 6 : view.State switch
        {
            "starting" => t < started ? 1 : 2,
            "listening" when view.Connection is "connecting" or "reconnecting" => 2,
            "listening" => 3, "thinking" => 4, "speaking" => 5, "stopping" => 6,
            "recovering" => 2, _ => 0
        };
        int Px(double dip) => (int)Round(dip * scale);
        center = Constrain(center, area, Px(14 * S));
        int direction = center.X > area.Center.X ? -1 : 1;
        if (extension < .6) side = direction;
        double room = Clamp((side > 0 ? area.Right - center.X : center.X - area.X) / scale - 24, 0, 320);
        var content = AnimationProfile.FadeCaption && closing > 0 ? caption ?? "" : view.Text;
        if (caption != content || room != layoutRoom)
        {
            int before = line?.TextLines.Count ?? 0;
            line?.Dispose();
            caption = content;
            layoutRoom = room;
            line = room < 32 || content.Length == 0 ? null : new TextLayout(
                content.ReplaceLineEndings("\n"), new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.Medium),
                12, Ink, textWrapping: TextWrapping.Wrap, maxWidth: room - 12, lineHeight: 18);
            int count = line?.TextLines.Count ?? 0;
            if (count > 2 && count > before && before >= 2) scroll = 18;
            if (count < 3) scroll = 0;
        }
        bool show = phase == 5 && line != null && side == direction;
        bool multi = line?.TextLines.Count > 1;
        double target = show ? Min(room, line!.TextLines.TakeLast(2).Max(l => l.Width) + 12) : 0;
        double Ease(double current, double goal, double rate)
        {
            var value = goal + (current - goal) * Exp(-rate * dt);
            return Abs(value - goal) < .1 ? goal : value;
        }
        extension = Ease(extension, target, closing > 0 ? 14 : 11);
        extra = Ease(extra, show && multi ? 18 : 0, 14);
        scroll = Ease(scroll, 0, 18);
        gain = Ease(gain, phase == 5 ? 1 : 0, 8);
        double w = Min(room, extension);
        layer.Step(t, dt, phase, view.MotionLevel, line, w, side, extra, scroll, gain);
        int pad = (int)Ceiling(S * (layer.PaddingOverride > 0 ? layer.PaddingOverride : gain > 0 || w > 0 || phase == 5 ? 18 : 14));
        int left = pad + (side < 0 ? (int)Ceiling(S * w) : 0);
        int top = Max(pad, (int)Ceiling(S * (18 + extra / 2)));
        if (extra == 0) top = pad;
        Width = pad * 2 + Ceiling(S * w);
        Height = top * 2;
        var pos = new PixelPoint(center.X - Px(left), center.Y - Px(top));
        if (Position != pos) Position = pos;
        layer.Origin = new(left / S, top / S);
        if (S != 1)
        {
            layer.Width = Width / S;
            layer.Height = Height / S;
        }
        layer.InvalidateVisual();
    }
}
