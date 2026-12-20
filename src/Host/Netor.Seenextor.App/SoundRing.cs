using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Threading;
using SkiaSharp;
using static System.Math;

namespace Netor.Seenextor.App;

internal enum VoicePose { Idle, Listening, Thinking, Speaking }
internal sealed class OrbClock
{
    public double Time, Energy;
}

internal sealed class SoundRing : Control
{
    public SoundRing(OrbClock state, Func<bool> live, Func<bool> animate)
    {
        _state = state;
        IsHitTestVisible = false;
        // Only one pending frame per attachment. Keep the shared phase across page changes.
        var resume = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        var elapsed = new System.Diagnostics.Stopwatch();
        Action<TimeSpan>? frame = null;
        void Tick()
        {
            if (frame == null || TopLevel.GetTopLevel(this) is not { } root) return;
            bool running = IsEffectivelyVisible && animate() && Bounds.Width > 0 && Bounds.Height > 0;
            double target = live() ? 1 : 0;
            if (!running)
            {
                elapsed.Reset();
                resume.Start();
                if (state.Energy == target) return;
                state.Energy = target;
            }
            else
            {
                resume.Stop();
                root.RequestAnimationFrame(frame);
                double dt = Min(.05, elapsed.Elapsed.TotalSeconds);
                elapsed.Restart();
                state.Energy += (target - state.Energy) * Min(1, dt * 4);
                state.Time += dt * (1 + .65 * state.Energy);
            }
            InvalidateVisual();
        }
        resume.Tick += (_, _) => Tick();
        AttachedToVisualTree += (_, _) =>
        {
            void OnFrame(TimeSpan timestamp) { if (frame == OnFrame) Tick(); }
            frame = OnFrame;
            TopLevel.GetTopLevel(this)?.RequestAnimationFrame(frame);
        };
        DetachedFromVisualTree += (_, _) => { frame = null; resume.Stop(); elapsed.Reset(); };
    }
    private readonly OrbClock _state;
    public override void Render(DrawingContext context) =>
        context.Custom(new Frame(new Rect(Bounds.Size), _state.Time, _state.Energy));

    private sealed class Frame(Rect bounds, double t, double energy) : ICustomDrawOperation
    {
        public Rect Bounds => bounds;
        public bool HitTest(Point p) => false;
        public bool Equals(ICustomDrawOperation? other) => ReferenceEquals(this, other);
        public void Dispose() { }

        private static SKImage Sprite(string[] colors, float[] stops, bool lit = false)
        {
            using var surface = SKSurface.Create(new SKImageInfo(128,128));
            using var shader = SKShader.CreateTwoPointConicalGradient(lit ? new(43,39) : new(64,64),0,
                new(64,64),63,colors.Select(SKColor.Parse).ToArray(),stops,SKShaderTileMode.Clamp);
            using var paint = new SKPaint { Shader = shader };
            surface.Canvas.DrawPaint(paint);
            return surface.Snapshot();
        }
        private static readonly SKImage Bloom = Sprite(["eef1fa","b0baa9ff","4d7769e8","007769e8"],[0,.15f,.46f,1]);
        private static readonly SKImage Electron = Sprite(["ffffff","eef1fa","baa9ff","8080aaff","2880aaff","0080aaff"],[0,.12f,.18f,.22f,.54f,1]);
        private static readonly SKImage[] Core = new[]{"80aaff","baa9ff"}.Select(c =>
            Sprite(["ffffff","eef1fa",c,"7769e8","302957",c,"00eef1fa"],[0,.12f,.35f,.68f,.88f,.97f,1],true)).ToArray();
        private static readonly (int Count,double R,double Angle,double Tilt,double Speed,double Phase)[] Orbits =
            [(3,144,-.19,.19,.77,.28),(2,119,.78,.36,-1.03,1.35),(2,113,-.94,.48,.93,2.82),(2,96,.24,.66,-1.24,.65)];

        public void Render(ImmediateDrawingContext context)
        {
            using var lease = context.TryGetFeature<ISkiaSharpApiLeaseFeature>()?.Lease();
            if (lease == null) return;
            var canvas = lease.SkCanvas;
            using var restore = new SKAutoCanvasRestore(canvas);
            canvas.Translate((float)bounds.Width/2,(float)bounds.Height/2);
            // Reference dots are fixed to the glass in DIP, independent of the atom scale.
            if (bounds.Width > 180)
            {
                using var dot = new SKPaint { IsAntialias = true };
                for (int x = 9; x < bounds.Width / 2; x += 18)
                for (int y = 9; y < bounds.Height / 2; y += 18)
                {
                    double r = 2 * Sqrt(Pow(x / bounds.Width, 2) + Pow(y / bounds.Height, 2));
                    double mask = Min((r - .2) / .46, (1 - r) / .34);
                    if (mask <= 0) continue;
                    dot.Color = new SKColor(203, 210, 229, (byte)Round(31 * mask));
                    canvas.DrawCircle(x, y, .85f, dot);
                    canvas.DrawCircle(-x, y, .85f, dot);
                    canvas.DrawCircle(x, -y, .85f, dot);
                    canvas.DrawCircle(-x, -y, .85f, dot);
                }
            }
            canvas.Scale((float)Min(bounds.Width/360,bounds.Height/244));
            using var paint = new SKPaint();
            void Light(SKImage image,double x,double y,double r,double alpha=1)
            {
                paint.Color = SKColors.White.WithAlpha((byte)Round(alpha*255));
                canvas.DrawImage(image,new SKRect((float)(x-r),(float)(y-r),(float)(x+r),(float)(y+r)),new SKSamplingOptions(SKFilterMode.Linear),paint);
            }
            double pulse = Sin(t*1.95), size = 1+.055*pulse+.1*energy;
            Light(Bloom,0,0,128*size,.55+.12*pulse+.16*energy);
            void Particles(bool front)
            {
                for(int i=0;i<196;i++)
                {
                    double y=(2*i+1)/196d-1,r=Sqrt(1-y*y),angle=i*2.39996,a=angle+t*.22,z=r*Sin(a);
                    if((z>0)!=front) continue;
                    double d=(53+12*Sin(angle*7+t*.8)+8*Cos(angle*3))*size;
                    Light(Electron,r*Cos(a)*d,y*d,3.1+z,.33+.2*Sin(t*1.5+angle));
                }
                foreach(var o in Orbits)
                for(int i=0;i<o.Count;i++)
                {
                    double a=o.Phase+i*Tau/o.Count+t*o.Speed,z=Sin(a)*Sqrt(1-o.Tilt*o.Tilt);
                    if((z>0)!=front) continue;
                    double x=o.R*Cos(a),y=o.R*o.Tilt*Sin(a);
                    Light(Electron,x*Cos(o.Angle)-y*Sin(o.Angle),x*Sin(o.Angle)+y*Cos(o.Angle),24+8*z,.78+.22*z);
                }
            }
            Particles(false);
            Span<(double Z,double X,double Y,int Id)> beads = stackalloc (double,double,double,int)[13];
            for(int i=0;i<13;i++)
            {
                double y=(2*i+1)/13d-1,r=Sqrt(1-y*y),a=i*2.39996+t*.55,z=r*Sin(a),b=t*.29;
                beads[i]=(y*Sin(b)+z*Cos(b),r*Cos(a),y*Cos(b)-z*Sin(b),i%2);
            }
            beads.Sort();
            Light(Core[1],0,0,24*size);
            foreach(var p in beads) Light(Core[p.Id],p.X*24*size,p.Y*24*size,(13+1.5*p.Z)*size,.9+.1*p.Z);
            paint.BlendMode=SKBlendMode.Plus;
            Light(Bloom,0,0,62*size,.38+.13*pulse+.16*energy);
            paint.BlendMode=SKBlendMode.SrcOver;
            Particles(true);
        }
    }
}
