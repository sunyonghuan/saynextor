using Avalonia;
using Avalonia.Media.TextFormatting;
using Avalonia.Controls;
using Avalonia.Media;
using static System.Math;

namespace Netor.Saynextor.Animations.Blink;

internal sealed class EyeLayer : Control
{
    // 说话胶囊：锚定在眼睛右侧，不包含眼睛；高度/字号/内边距在此单独调整（对齐原型 V5）。
    private const double CapAnchor = 15, CapH = 28, CapFont = 12, CapPadX = 7;
    internal double CapFontSize => CapFont;
    internal double CapAnchorDip => CapAnchor;
    internal double CapPadXDip => CapPadX;
    internal double CapHeightDip => CapH;
    internal double FaceRadiusDip => weights[3] > .001 ? 26 : 21;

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
        Mint = Brush.Parse("#12be99"), plate = Brush.Parse("#B410283a");
    private static readonly Pen Outline = new(Brush.Parse("#69192e43"), .8), edge = new(Brush.Parse("#5782f9d8"), .8),
        Brow = new(Mint, 3.23, lineCap: PenLineCap.Round), Ear = new(Mint, 2.55, lineCap: PenLineCap.Round),
        Lid = new(Dark, 2.33, lineCap: PenLineCap.Round), Rim = new(White, 4.2, lineCap: PenLineCap.Round);
    internal Point Origin, Mouse;
    internal bool Hover { get; set; }
    // 聆听态声波弧外扩到 ±23.25 DIP（18+5.25*1），窗口水平边距必须跟着扩，否则弧被裁切。
    internal int PaddingOverride => weights[3] > .001 ? 26 : 0;
    private TextLayout? line;
    private int side, phase = -1;
    private double width, gain, start, dwell, time, bob, lean, pop, blink;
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
        double opacity)
    {
        (line, width, side, gain) = (text, w, direction, opacity);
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
        gap.Follow(idle*6.375+wake*7.5+link*6+listen*6.15+think*6.6+speak*6.225+stop*3.975,24,dt);
        breadth.Follow(8.7+2.55*wake-.9*link-stop*3,22,dt);
        for (int i=0; i<2; i++)
        {
            int sign = i*2-1;
            double beat = .5+.5*Sin(8*time+PI*i);
            eyes[i].Top.Follow(idle*(6.975+.72*rising+1.5*sign*look)+wake*(9.375+pop*4.5+.96*bob+.525*sign*lean)
                +link*(1.95+4.8*beat)+listen*7.5+1.5*input+think*(4.65-sign*search*.975)+speak*6.6-1.5*nod+stop*1.35,26,dt);
            eyes[i].Bottom.Follow(idle*(5.775+.375*rising)+wake*(8.7+pop*3+.63*bob)+link*(1.5+3*beat)
                +listen*6+think*2.4+speak*6.6-1.5*nod+stop*1.35,26,dt);
        }
    }

    public override void Render(DrawingContext c)
    {
        using var translate = c.PushTransform(Matrix.CreateTranslation(Origin.X, Origin.Y));
        if (gain > 0)
        {
            using var alpha = c.PushOpacity(gain);
            double x0 = side > 0 ? CapAnchor : -CapAnchor-width;
            var rect = new Rect(x0, -CapH/2, width, CapH);
            c.DrawRectangle(plate, edge, rect, CapH/2, CapH/2);
            if (line != null && width > 10)
            {
                double x = x0 + CapPadX;
                using var clip = c.PushClip(new Rect(x, -CapH/2, width-CapPadX*2, CapH));
                // 单行：超宽时左移，先出现的字符逐步隐藏，最新尾部始终可见（对齐原型）。
                var row = line.TextLines[0];
                row.Draw(c, new Point(x + Min(0, width-CapPadX*2-row.Width), -9));
            }
        }
        using (c.PushTransform(Matrix.CreateRotation(roll.Value) * Matrix.CreateTranslation(shift.Value,lift.Value)))
        {
            for (int i=0; i<2; i++)
            {
                double top=eyes[i].Top.Value, bottom=eyes[i].Bottom.Value;
                double open=1-Clamp(blink,0,1);
                using var offset = c.PushTransform(Matrix.CreateTranslation((2*i-1)*gap.Value,(bottom-top)*open/2));
                DrawEye(c, Max(1,breadth.Value), Max(2.4,(top+bottom)*open));
            }
        }
        if (phase == 1)
        {
            using var alpha = c.PushOpacity(weights[1]);
            for (int sign=-1; sign<=1; sign+=2)
            {
                double x=sign*7.05+lean*2.33, y=-13.73-1.44*bob+.6*sign*lean+1.5*blink;
                c.DrawLine(Brow,new Point(x,y),new Point(x+sign*(3.15+1.5*pop),y-3.38));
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
                    p.BeginFigure(new Point(sign*12.9,-6-4.5*a),false);
                    p.QuadraticBezierTo(new Point(sign*(18+5.25*a),0),new Point(sign*12.9,6+4.5*a),true);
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
                double beat=Pow(Max(0,Sin(5*time-i*1.32)),3), radius=1.765+.715*beat;
                c.DrawEllipse(Mint,null,new Point((i-1)*7.5,-9.6-3*beat),radius,radius);
            }
        }
    }

    private void DrawEye(DrawingContext c, double w, double h)
    {
        double happy=Clamp(smile.Value,0,1), lid=Max(happy,Clamp((5.7-h)/3.3,0,1));
        if (lid < 1)
        {
            using var alpha=c.PushOpacity(1-lid);
            h *= 1-.65*happy;
            double r=.46*Min(w,h);
            var rect=new Rect(-w/2,-h/2,w,h);
            c.DrawRectangle(White,null,rect,r,r);
            // 瞳仁居中：以眼白几何中心为基准，视线与低头只做小幅偏移；
            // 半径同时受宽与高约束，眨眼压扁时随轮廓裁切而不是溢出（对齐原型 V5）。
            double pr=Min(w*.42,h*.46), px=gaze.Value*w*.16, py=down.Value*h*.16;
            using (c.PushClip(new RoundedRect(rect,r)))
            {
                c.DrawEllipse(Dark,null,new Point(px,py),pr,pr);
                // 高光钉在瞳仁左上，跟随视线一起移动。
                c.DrawEllipse(White,null,new Point(px-pr*.34,py-pr*.36),pr*.26,pr*.26);
            }
            c.DrawRectangle(null,Outline,rect,r,r);
        }
        if (lid > 0)
        {
            using var alpha=c.PushOpacity(lid);
            var arc=new StreamGeometry();
            using (var p=arc.Open())
            {
                p.BeginFigure(new Point(-3.48,happy*1.35),false);
                p.QuadraticBezierTo(new Point(0,-4.65*happy),new Point(3.48,happy*1.35),true);
                p.EndFigure(false);
            }
            c.DrawGeometry(null,Rim,arc);
            c.DrawGeometry(null,Lid,arc);
        }
    }
}