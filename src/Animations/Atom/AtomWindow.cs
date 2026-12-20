using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using static System.Math;

namespace Netor.Seenextor.Animations.Atom;

internal sealed class AtomWindow : Window
{
    private readonly AtomPipe pipe;
    private readonly ParticleLayer layer = new();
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
        Title = "微元 · Atom";
        Width = Height = 28;
        CanResize = ShowInTaskbar = ShowActivated = false;
        Topmost = true;
        WindowDecorations = WindowDecorations.None;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        Background = Brushes.Transparent;
        TransparencyBackgroundFallback = Brushes.Transparent;
        Content = layer;
        Opened += (_, _) =>
        {
            if (Screens.Primary is { } screen)
            {
                var area = screen.WorkingArea;
                center = new(area.Center.X, area.Y + (int)Round(area.Height * .8));
            }
            RequestAnimationFrame(Frame);
        };
        Closed += (_, _) => { closed = true; line?.Dispose(); };
        PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            grab = this.PointToScreen(e.GetPosition(this)) - center;
            layer.Mouse = default;
            e.Pointer.Capture(this);
        };
        PointerMoved += (_, e) =>
        {
            var point = this.PointToScreen(e.GetPosition(this));
            if (grab is { } offset) center = point - offset;
            else layer.Mouse = new((point.X - center.X) / RenderScaling, (point.Y - center.Y) / RenderScaling);
        };
        PointerReleased += (_, e) => { grab = null; e.Pointer.Capture(null); };
        PointerCaptureLost += (_, _) => grab = null;
        PointerExited += (_, _) => layer.Mouse = default;
        KeyDown += (_, e) =>
        {
            var step = (int)Round(8 * RenderScaling);
            center += e.Key switch
            {
                Key.Left => new PixelVector(-step, 0), Key.Right => new PixelVector(step, 0),
                Key.Up => new PixelVector(0, -step), Key.Down => new PixelVector(0, step), _ => default
            };
        };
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
        if (view.State == "starting" && previous == "idle") started = t + .22;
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
        var margin = Px(14);
        center = new(Clamp(center.X, area.X + margin, Max(area.X + margin, area.Right - margin)),
                     Clamp(center.Y, area.Y + margin, Max(area.Y + margin, area.Bottom - margin)));
        int direction = center.X > area.Center.X ? -1 : 1;
        if (extension < .6) side = direction;
        double room = Clamp((side > 0 ? area.Right - center.X : center.X - area.X) / scale - 24, 0, 320);
        var content = closing > 0 ? caption ?? "" : view.Text;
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
        int pad = layer.Ripple ? 31 : gain > 0 || w > 0 || phase == 5 ? 18 : 14;
        int left = pad + (side < 0 ? (int)Ceiling(w) : 0);
        int top = Max(pad, 18 + (int)Ceiling(extra / 2));
        if (extra == 0) top = pad;
        Width = pad * 2 + Ceiling(w);
        Height = top * 2;
        var pos = new PixelPoint(center.X - Px(left), center.Y - Px(top));
        if (Position != pos) Position = pos;
        layer.Origin = new(left, top);
        layer.InvalidateVisual();
    }
}
