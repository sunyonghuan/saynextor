using Avalonia;
using Avalonia.Media.TextFormatting;
using Avalonia.Controls;
using Avalonia.Media;
using static System.Math;

namespace Netor.Saynextor.Animations.Atom;

internal sealed class ParticleLayer : Control
{
    private readonly record struct Pose(double Time, double Ax, double Ay, double Bx, double By, double Squash);
    private static readonly Pose[] Poses =
    [
        new(0, 6,-3, -5,3, 0), new(.36, 5,-2.5, -5,3, .06),
        new(.72, 9,-6, -5,3, -.05), new(1.12, 9.3,-6.2, -4,4.6, 0),
        new(1.56, 8,-7, 1,6, 0), new(1.95, 7,-5, 5.6,2, -.03),
        new(2.32, 4,-1.8, 5,2, .08), new(2.55, 4,-1.8, 3.7,2.1, .04),
        new(3.02, 6,-4, -1,6, -.04), new(3.65, 6,-3, -5,3, 0),
        new(4.45, 5.8,-3, -5.1,3, 0), new(4.92, 5.8,-3, -10,1, -.06),
        new(5.36, 4,-5, -9,-2, 0), new(5.85, -1,-6, -7,-4, 0),
        new(6.22, -.5,-4.5, -4,0, .07), new(6.51, 1,-4.5, -4,.2, .02),
        new(7.04, 7,-2, -6,4, -.03), new(7.8, 6,-3, -5,3, 0)
    ];

    private static Pose Sample(double t)
    {
        t %= Poses[^1].Time;
        int i = 1;
        while (Poses[i].Time <= t) i++;
        var a = Poses[i - 1];
        var b = Poses[i];
        var u = (t - a.Time) / (b.Time - a.Time);
        double Mix(double x, double y) => x + (y - x) * u * u * (3 - 2 * u);
        return new(t, Mix(a.Ax,b.Ax), Mix(a.Ay,b.Ay), Mix(a.Bx,b.Bx), Mix(a.By,b.By), Mix(a.Squash,b.Squash));
    }

    private struct Spring
    {
        internal double Value;
        private double speed;
        internal void Follow(double target, double rate, double dt)
        {
            if (dt == 0) { Value = target; speed = 0; return; }
            var steps = Ceiling(dt * 120);
            var h = dt / steps;
            for (int i = 0; i < steps; i++)
            {
                speed += ((target - Value) * rate * rate - 1.35 * rate * speed) * h;
                Value += speed * h;
            }
        }
    }

    private sealed class Drop(double rate, string color)
    {
        internal readonly double Rate = rate;
        internal readonly IBrush Ink = Brush.Parse(color);
        internal Spring X, Y, R, H, Stretch;
    }
    private readonly Drop[] drops = [new(24,"#8deaff"), new(21,"#64e1ed"), new(17,"#a2c6ff"),
                                      new(14,"#86edf4"), new(24,"#8deaff")];
    private readonly double[] weights = [1,0,0,0,0,0,0];
    private readonly IBrush plate = Brush.Parse("#0b213b"), aqua = Brush.Parse("#89f4ff");
    private readonly Pen edge = new(Brush.Parse("#57d0faff"), .8), ring = new(Brush.Parse("#63f5ff"), 2.2),
        ripple = new(Brush.Parse("#59efff"), 1.25);
    internal Point Origin, Mouse;
    internal bool Hover { get; set; }
    internal int PaddingOverride => Ripple ? 31 : 0;
    internal bool Ripple => weights[3] > .001;
    private double time, volume, pulse, width, extra, scroll, gain;
    private int phase, side;
    private TextLayout? line;

    internal void Step(double t, double dt, int state, double level, TextLayout? text, double w, int direction,
        double heightDelta, double offset, double opacity)
    {
        (extra, scroll, gain) = (heightDelta, offset, opacity);
        (time, phase, volume, line, width, side) = (t, state, level, text, w, direction);
        pulse = (1 + Sin(5*t)) / 2;
        var k = dt == 0 ? 1 : 1 - Exp(-9*dt);
        for (int i = 0; i < weights.Length; i++) weights[i] += ((i == phase ? 1 : 0) - weights[i]) * k;
        double idle = weights[0], wake = weights[1], listen = weights[3], think = weights[4], speak = weights[5];
        var a = Sample(t);
        var dist = Sqrt(Mouse.X*Mouse.X + Mouse.Y*Mouse.Y);
        var reach = Pow(Max(0, 1 - dist/115), 2) / Max(12, dist);
        double gx = Mouse.X*reach, gy = Mouse.Y*reach;
        for (int i = 0; i < drops.Length; i++)
        {
            var d = drops[i];
            var j = i - 2;
            var (x,y,r) = i switch
            {
                1 => (a.Ax + 3*gx, a.Ay + 3*gy, 1.65),
                2 => (1.5*gx - .085*(a.Ax+a.Bx), 1.5*gy - .085*(a.Ay+a.By), 3.1),
                3 => (a.Bx + 2.4*gx, a.By + 2.4*gy, 1.35),
                _ => (0d,0d,0d)
            };
            var beat = Sin(6*t - i*1.1);
            var amp = (.5 + .5*Sin(10*t + i*1.7)) * (1 - Abs(j)*.14);
            d.X.Follow(idle*x + think*j*3.5 + speak*j*4.35, d.Rate, dt);
            d.Y.Follow(idle*y + think*beat*3, d.Rate, dt);
            d.R.Follow(idle*r + (i == 2 ? wake*(5+1.5*pulse) + listen*(3+level*pulse*2) + weights[6]*2 : 0)
                + think*(i%2 == 0 ? 2.65+.4*beat : 0) + speak*1.45, 23, dt);
            d.H.Follow(speak*(.7 + level*amp*10), 23, dt);
            d.Stretch.Follow(i == 2 ? idle*a.Squash : 0, 18, dt);
        }
    }

    public override void Render(DrawingContext c)
    {
        using var translate = c.PushTransform(Matrix.CreateTranslation(Origin.X, Origin.Y));
        if (gain > 0)
        {
            using var alpha = c.PushOpacity(gain);
            var rect = new Rect(side < 0 ? -14-width : -14, -14-extra/2, 28+width, 28+extra);
            c.DrawRectangle(plate, edge, rect, 14, 14);
            if (line != null && width > 10)
            {
                double x = side > 0 ? 14 : -10-width;
                using var clip = c.PushClip(new Rect(x, -9-extra/2, width-8, 18+extra));
                var rows = line.TextLines;
                for (int i = Max(0, rows.Count-2); i < rows.Count; i++)
                {
                    var row = rows[i];
                    double y = extra/2 - 9 + (i+1-rows.Count)*18 + scroll;
                    row.Draw(c, new Point(x + Min(0, width-10-row.Width), y));
                }
            }
        }
        double wake = weights[1], link = weights[2], listen = weights[3];
        if (wake+link+listen > .001)
        {
            var radius = link*8.6 + listen*(8+pulse*volume*2) + wake*3;
            using var alpha = c.PushOpacity(Min(1, link+listen+wake*.6));
            if (link < .001) c.DrawEllipse(null, ring, default(Point), radius, radius);
            else
            {
                var arc = new StreamGeometry();
                Point At(double angle) => new(radius*Cos(angle), radius*Sin(angle));
                using (var path = arc.Open())
                {
                    path.BeginFigure(At(time*4), false);
                    path.ArcTo(At(time*4 + Tau*(1-.24*link)), new Size(radius,radius), 0, true, SweepDirection.Clockwise, true);
                    path.EndFigure(false);
                }
                c.DrawGeometry(null, ring, arc);
            }
        }
        if (Ripple)
            for (int i = 0; i < 2; i++)
            {
                var u = (time*.8 + i*.5)%1;
                var r = 8 + u*(10+volume*11);
                using var fade = c.PushOpacity(listen*(1-u));
                c.DrawEllipse(null, ripple, default(Point), r, r);
            }
        foreach (var d in drops)
        {
            double r = d.R.Value, h = Max(0, d.H.Value), sx = 1+d.Stretch.Value;
            if (r < .02) continue;
            double x = d.X.Value, y = d.Y.Value;
            var scale = Clamp((14-r*Max(sx,1/sx)-h)/Max(.01,Sqrt(x*x+y*y)),0,1);
            var rect = new Rect(x*scale-r*sx, y*scale-(r+h)/sx, 2*r*sx, 2*(r+h)/sx);
            c.DrawRectangle(d.Ink, null, rect, r*sx, r/sx);
            using var tint = c.PushOpacity(1-weights[0]);
            c.DrawRectangle(aqua, null, rect, r*sx, r/sx);
        }
    }
}
