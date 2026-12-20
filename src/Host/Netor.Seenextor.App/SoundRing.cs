using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using static System.Math;

namespace Netor.Seenextor.App;

internal enum VoicePose { Idle, Listening, Thinking, Speaking }

internal sealed class SoundRing : Control
{
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly Func<double> _level;
    private readonly Func<bool> _animate;
    private readonly VoicePose _pose;
    private double _phase;
    private static readonly Pen[] Threads = Enumerable.Range(0, 17).Select(i =>
        new Pen(new SolidColorBrush(Color.FromArgb((byte)(i == 8 ? 255 : 110),
            (byte)(100 + i * 8), (byte)(233 - i * 6), 255)), i == 8 ? 2 : .85)).ToArray();

    public SoundRing(VoicePose pose, Func<double> level, Func<bool> animate)
    {
        _level = level;
        _pose = pose;
        _animate = animate;
        IsHitTestVisible = false;
        _clock.Tick += (_, _) =>
        {
            if (!_animate()) return;
            _phase += .033;
            InvalidateVisual();
        };
        AttachedToVisualTree += (_, _) => _clock.Start();
        DetachedFromVisualTree += (_, _) => _clock.Stop();
    }

    public override void Render(DrawingContext context)
    {
        var center = new Point(Bounds.Width / 2, Bounds.Height / 2);
        var r = Min(center.X, center.Y) * .72;
        var t = _phase;
        double Pulse(double a) => _pose switch
        {
            VoicePose.Listening => .11 * Cos(6*a - 4*t) * Sin(3*t),
            VoicePose.Thinking => .13 * Cos(2*a - 3*t),
            VoicePose.Speaking => .16 * Sin(9*a + t) * Cos(7*t) + .045 * Cos(23*a - 6*t),
            _ => .038 * Sin(1.5*t)
        };

        // Seventeen phase-offset contours cross at moving nodes like a vibrating membrane.
        for (int k = 0; k < Threads.Length; k++)
        {
            double band = (k - 8) / 8d;
            var contour = new StreamGeometry();
            using (var path = contour.Open())
            {
                for (int j = 0; j < 180; j++)
                {
                    double a = Tau * j / 180;
                    double radius = r * (1 + Pulse(a) + .085 * Sin(3*a + t + band*2)
                        + .065 * band * Cos(5*a - t) + .032 * band);
                    var point = new Point(center.X + radius*Cos(a), center.Y + radius*Sin(a));
                    if (j == 0) path.BeginFigure(point, false);
                    else path.LineTo(point);
                }
                path.EndFigure(true);
            }
            context.DrawGeometry(null, Threads[k], contour);
        }

        for (int i = -8; i <= 8; i++)
        {
            var x = center.X + r * i * .055;
            var h = r * (.025 + Sqrt(_level()) * .48 * Exp(-i*i/26d));
            context.DrawLine(Threads[i+8], new Point(x, center.Y-h), new Point(x, center.Y+h));
        }
    }
}
