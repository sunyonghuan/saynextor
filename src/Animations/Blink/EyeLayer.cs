using Avalonia;
using Avalonia.Media.TextFormatting;
using Avalonia.Controls;
using Avalonia.Media;
using static System.Math;

namespace Netor.Seenextor.Animations.Blink;

internal sealed class EyeLayer : Control
{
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

    private static readonly IBrush Dark = Brush.Parse("#111923"), White = Brush.Parse("#fcfeff"),
        Mint = Brush.Parse("#12be99"), plate = Brush.Parse("#10283a");
    private static readonly Pen Outline = new(Brush.Parse("#69192e43"), .8), edge = new(Brush.Parse("#5782f9d8"), .8),
        Brow = new(Mint, 2.15, lineCap: PenLineCap.Round), Ear = new(Mint, 1.7, lineCap: PenLineCap.Round),
        Lid = new(Dark, 1.55, lineCap: PenLineCap.Round), Rim = new(White, 2.8, lineCap: PenLineCap.Round);
    internal Point Origin, Mouse;
    internal bool Hover { get; set; }
    internal int PaddingOverride => 0;
    private TextLayout? line;
    private int side, phase = -1;
    private double width, extra, scroll, gain, start, dwell, time, bob, lean, pop, blink;
    private Point anchor;
    private readonly double[] weights = new double[7];
    private Spring shift, lift, roll, gaze, down, smile, voice, gap, breadth;
    private sealed class Eye { internal Spring Top, Bottom; }
    private readonly Eye[] eyes = [new(), new()];

    private static double Pulse(double t, double a, double b, double ramp)
    {
        double u = Clamp(Min(t-a, b-t)/ramp, 0, 1);
        return u*u*(3-2*u);
    }

    private static double Shut(double t) => Clamp(Min(t/.058, (.21-t)/.119), 0, 1);

    internal void Step(double t, double dt, int state, double level, TextLayout? text, double w, int direction,
        double heightDelta, double offset, double opacity)
    {
        (line, width, side, extra, scroll, gain) = (text, w, direction, heightDelta, offset, opacity);
        if (phase != state) { phase = state; start = t; }
        time = Max(0,t-start);
        double k = dt == 0 ? 1 : 1-Exp(-9*dt);
        for (int i=0; i<weights.Length; i++) weights[i] += ((phase == i ? 1 : 0)-weights[i])*k;
        double idle=weights[0], wake=weights[1], link=weights[2], listen=weights[3],
            think=weights[4], speak=weights[5], stop=weights[6];

        // Only local pointer events, never global cursor polling.
        if (!Hover || state != 0 || Abs(Mouse.X-anchor.X)>5 || Abs(Mouse.Y-anchor.Y)>5)
        {
            anchor = Mouse;
            dwell = 0;
        }
        else dwell += dt;
        smile.Follow(Pulse(dwell,.52,1.54,.18),28,dt);
        double cycle = time%7.8;
        double look = Hover ? Clamp(Mouse.X/14,-1,1) : Pulse(cycle,.32,1.94,.32)-Pulse(cycle,3.51,5.26,.39)
            +.48*Pulse(cycle,6.18,7.06,.24);
        double dy = Hover ? Clamp(Mouse.Y/14,-1,1) : 0;
        double rising = 1.45*Sin(cycle*Tau*3/7.8)+.95*Pulse(cycle,.58,1.35,.22)
            -1.6*Pulse(cycle,3.12,3.6,.19)+1.4*Pulse(cycle,3.58,4.33,.26);
        double shut = Shut(cycle-1.73)+Shut(cycle-3.26)+Shut(cycle-5.08)+Shut(cycle-5.46)+Shut(cycle-7.14);
        double attentive = time%4.8;
        pop = Exp(-5*time)*Sin(14*time);
        bob = Sin(Tau*attentive/1.6);
        lean = Pulse(attentive,.32,1.62,.46)-Pulse(attentive,2.42,3.96,.54);
        blink = idle*shut+wake*Shut(attentive-2.12);
        double search = Pulse(time%2.8,.04,1.26,.18)-Pulse(time%2.8,1.37,2.71,.18);
        voice.Follow(level,18,dt);
        double input = listen*Clamp(voice.Value,0,1), nod = speak*Clamp(voice.Value,0,1);
        shift.Follow(idle*look*3.3+wake*1.65*lean+think*search*2.5,23,dt);
        lift.Follow(idle*(dy*2-rising*(Hover ? .35 : 1)-1.15*smile.Value)-wake*(.55+pop*3+1.35*bob)
            +think*1.6+2.4*nod-input+stop*1.5,20,dt);
        roll.Follow(idle*(look*.21+smile.Value*.09)+wake*.135*lean+think*search*.19+listen*.09,18,dt);
        gaze.Follow(idle*look+wake*lean*.44+think*search+speak*side*.85,42,dt);
        down.Follow(idle*(dy-.1*rising)+listen*.38,36,dt);
        gap.Follow(idle*4.25+wake*5+link*4+listen*4.1+think*4.4+speak*4.15+stop*2.65,24,dt);
        breadth.Follow(5.8+1.7*wake-.6*link-stop*2,22,dt);
        for (int i=0; i<2; i++)
        {
            int sign = i*2-1;
            double beat = .5+.5*Sin(8*time+PI*i);
            eyes[i].Top.Follow(idle*(4.65+.48*rising+sign*look)+wake*(6.25+pop*3+.64*bob+.35*sign*lean)
                +link*(1.3+3.2*beat)+listen*5+input+think*(3.1-sign*search*.65)+speak*4.4-nod+stop*.9,26,dt);
            eyes[i].Bottom.Follow(idle*(3.85+.25*rising)+wake*(5.8+pop*2+.42*bob)+link*(1+2*beat)
                +listen*4+think*1.6+speak*4.4-nod+stop*.9,26,dt);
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
        using (c.PushTransform(Matrix.CreateRotation(roll.Value) * Matrix.CreateTranslation(shift.Value,lift.Value)))
        {
            for (int i=0; i<2; i++)
            {
                double top=eyes[i].Top.Value, bottom=eyes[i].Bottom.Value;
                double open=1-Clamp(blink,0,1);
                using var offset = c.PushTransform(Matrix.CreateTranslation((2*i-1)*gap.Value,(bottom-top)*open/2));
                DrawEye(c, Max(1,breadth.Value), Max(1.6,(top+bottom)*open));
            }
        }
        if (phase == 1)
        {
            using var alpha = c.PushOpacity(weights[1]);
            for (int sign=-1; sign<=1; sign+=2)
            {
                double x=sign*4.7+lean*1.55, y=-9.15-.96*bob+.4*sign*lean+blink;
                c.DrawLine(Brow,new Point(x,y),new Point(x+sign*(2.1+pop),y-2.25));
            }
        }
        if (phase == 3)
        {
            using var alpha = c.PushOpacity(weights[3]);
            double a=Clamp(voice.Value,0,1);
            for (int sign=-1; sign<=1; sign+=2)
            {
                var arc=new StreamGeometry();
                using (var p=arc.Open())
                {
                    p.BeginFigure(new Point(sign*8.6,-4-3*a),false);
                    p.QuadraticBezierTo(new Point(sign*(12+3.5*a),0),new Point(sign*8.6,4+3*a),true);
                    p.EndFigure(false);
                }
                c.DrawGeometry(null,Ear,arc);
            }
        }
        if (phase == 4)
        {
            using var alpha = c.PushOpacity(weights[4]);
            for (int i=0; i<3; i++)
            {
                double beat=Pow(Max(0,Sin(5*time-i*1.32)),3), radius=1.175+.475*beat;
                c.DrawEllipse(Mint,null,new Point((i-1)*5,-6.4-2*beat),radius,radius);
            }
        }
    }

    private void DrawEye(DrawingContext c, double w, double h)
    {
        double happy=Clamp(smile.Value,0,1), lid=Max(happy,Clamp((3.8-h)/2.2,0,1));
        if (lid < 1)
        {
            using var alpha=c.PushOpacity(1-lid);
            h *= 1-.65*happy;
            double r=.46*Min(w,h), px=gaze.Value*w*.16, mid=h*.06*down.Value, curve=Min(.95,h*.11);
            var rect=new Rect(-w/2,-h/2,w,h);
            c.DrawRectangle(White,null,rect,r,r);
            var pupil=new StreamGeometry();
            using (var p=pupil.Open())
            {
                p.BeginFigure(new Point(-w,-h),true);
                p.LineTo(new Point(w,-h),true);
                p.LineTo(new Point(w,mid-curve),true);
                p.LineTo(new Point(px+w*.49,mid-curve),true);
                p.CubicBezierTo(new Point(px+w*.32,mid+curve),new Point(px-w*.32,mid+curve),new Point(px-w*.49,mid-curve),true);
                p.LineTo(new Point(-w,mid-curve),true);
                p.EndFigure(true);
            }
            using (c.PushClip(new RoundedRect(rect,r))) c.DrawGeometry(Dark,null,pupil);
            c.DrawRectangle(null,Outline,rect,r,r);
        }
        if (lid > 0)
        {
            using var alpha=c.PushOpacity(lid);
            var arc=new StreamGeometry();
            using (var p=arc.Open())
            {
                p.BeginFigure(new Point(-2.32,happy*.9),false);
                p.QuadraticBezierTo(new Point(0,-3.1*happy),new Point(2.32,happy*.9),true);
                p.EndFigure(false);
            }
            c.DrawGeometry(null,Rim,arc);
            c.DrawGeometry(null,Lid,arc);
        }
    }
}