using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Transformation;
using static Netor.Saynextor.App.Ui;

namespace Netor.Saynextor.App;

// 概述页「系统状态」：四张横向卡片，保留原有图标；每张卡片的状态用图形表达而不是文字，
// 卡片底部左右两端显示真实的配置值。整张卡片都是导航入口，右上角箭头提示可跳转；
// 悬停时描边、高光与轻微缩小都有过渡动画，减少动态效果时保持静止；光标保持默认箭头。
internal sealed partial class MainWindow
{
    private static readonly SolidColorBrush CardEdge = new(Color.Parse("#54CBD2E5"));
    private static readonly SolidColorBrush CardHoverEdge = new(Color.Parse("#B8C7BDFF"));
    private static readonly SolidColorBrush CardHoverWash = new(Color.Parse("#14BAA9FF"));
    private static readonly Color ArtLavender = Color.Parse("#BAA9FF");
    private static readonly Color ArtMint = Color.Parse("#81E1CD");
    private static readonly Color ArtRose = Color.Parse("#FF868D");
    private static readonly Color ArtDim = Color.Parse("#5B6482");
    private const string PlugIcon = "M9 7 V3 M15 7 V3 M7 7 H17 V11 A5 5 0 0 1 7 11 Z M12 16 V21";
    private const string ClockIcon = "M12 7 V12 L15 15 M12 21 A9 9 0 1 0 12 3 A9 9 0 0 0 12 21 Z";

    private Control SystemStatus(bool idle, int enabled, int plugins)
    {
        bool AnimateArt() => !_still && IsVisible && WindowState != WindowState.Minimized;
        string connection = _snapshot.Connection;
        string state = _snapshot.State;
        bool standby = Prefs.Standby;

        var provider = SelectedProvider;
        string providerName = provider?.Name ?? "未配置供应商";
        string voiceName = "未配置音色";
        if (Prefs.ProviderId is string id && Prefs.Voice.TryGetValue(id, out var voice)) voiceName = voice.DisplayVoice;

        var animation = _catalog.For("animation").FirstOrDefault(p => p.Id == Prefs.AnimationId);
        string animationName = animation?.Name ?? "玻璃原子";
        string animationVersion = animation == null ? "内置" : "v" + animation.Version;

        string micCaption = idle ? (standby ? "待机" : "已释放") : StateLabel;
        string micDetail = "系统默认";
        string toolsDetail = $"插件 {plugins} 个，内置 1 个";

        // 动画卡：能内嵌的动画直接复用动画表现页的真实预览（内置玻璃原子用 SoundRing，
        // atom/blink 用与插件窗口相同的图层）；第三方进程渲染的动画无法内嵌，退回简化示意。
        bool talkingNow() => _snapshot.State == "speaking";
        Control animationArt = AnimationPreview.Supports(Prefs.AnimationId)
            ? new AnimationPreview(Prefs.AnimationId, talkingNow, AnimateArt, 100, 1.45)
            : new StateArt(AnimateArt, (ctx, r, t, moving) => DrawAnimationArt(ctx, r, t, moving, false));

        var cards = new (string Label, int Page, string State, string Detail, Control Left, Control Right,
            Control Art)[]
        {
            ("语音供应商", PageProvider, ConnectionLabel, $"供应商 {providerName} · {voiceName}", Foot(providerName, 12, 1),
                Foot(voiceName, 12, 0),
                new StateArt(AnimateArt, (ctx, r, t, moving) => DrawProviderArt(ctx, r, t, moving, connection))),
            ("动画界面", PageAnimation, animationVersion, $"动画 {animationName} · {animationVersion}", Foot(animationName, 12, 1),
                Foot(animationVersion, 12, 0),
                animationArt),
            ("麦克风", PageSettings, micCaption, $"麦克风 {micDetail} · {micCaption}", Foot(micCaption, 12, 1),
                Foot(micDetail, 12, 0),
                new StateArt(AnimateArt, (ctx, r, t, moving) => DrawMicArt(ctx, r, t, moving, idle, standby, _snapshot.Level, state))),
            ("工具总数", PageTools, $"插件 {plugins} 个", toolsDetail,
                FootCount(PlugIcon, enabled.ToString(), $"已启用插件 {enabled} 个"),
                FootCount(Wrench, "1", "内置工具 1 个"),
                new StateArt(AnimateArt, (ctx, r, t, moving) => DrawToolsArt(ctx, r, t, moving, enabled, plugins)))
        };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*,*"), ColumnSpacing = 10 };
        for (int i = 0; i < cards.Length; i++)
        {
            var c = cards[i];
            var card = StatusCard(c.Label, c.Page, c.State, c.Detail, c.Left, c.Right, c.Art, AnimateArt);
            Grid.SetColumn(card, i);
            grid.Children.Add(card);
        }
        return grid;
    }

    // 概述页底部「今日」条：只保留真实数据，不放图表，把高度让给上方的主视觉动画。
    // 一行三列：语音分钟 / 会话 / 工具调用，右上角只显示今天的时段（00:00 – 当前时间）。
    private Control TodayStrip()
    {
        var today = DateTime.Today;
        var usage = _usage.Query(new DateTimeOffset(today), DateTimeOffset.Now);
        var title = Heading("今日");
        title.Margin = default;
        var stamp = Copy($"00:00 – {DateTime.Now:HH:mm}", 12, Muted);
        stamp.HorizontalAlignment = HorizontalAlignment.Right;

        Control Tile(string icon, string label, string value, string unit, string tip)
        {
            var iconView = Glyph(icon, 16, Lavender);
            iconView.VerticalAlignment = VerticalAlignment.Center;
            var caption = Copy(label, 12, Muted);
            var number = Copy(value, 17);
            number.FontWeight = FontWeight.SemiBold;
            number.LineHeight = 20;
            var tile = Across(iconView, caption, number);
            if (unit.Length > 0) tile.Children.Add(Copy(unit, 11.5, Muted));
            tile.Spacing = 7;
            tile.VerticalAlignment = VerticalAlignment.Center;
            number.Margin = new Thickness(1, 0, 0, 0);
            AutomationProperties.SetName(tile, $"{label} {value}{unit}");
            return tile;
        }

        string minutes = usage.Minutes >= 100 ? usage.Minutes.ToString("0") : usage.Minutes.ToString("0.0");
        var tiles = Columns("*,*,*",
            Tile(Symbols[PageUsage], "语音分钟", minutes, "", "今日已结束会话的累计语音分钟"),
            Tile("M12 3a9 9 0 1 1 0 18a9 9 0 1 1 0-18M12 7v5l4 2", "会话", usage.Sessions.ToString(), "次", "今日已结束的会话数"),
            Tile("M10 3a7 7 0 1 1 0 14a7 7 0 1 1 0-14M15 15l6 6", "工具调用", usage.ToolCalls.ToString(), "次", "今日已路由到工具插件的调用次数"));

        var head = Columns("Auto,*", title, stamp);
        head.ColumnSpacing = 10;
        var content = Stack(head, tiles);
        content.Spacing = 6;
        content.Margin = new Thickness(2, 7, 2, 8);
        var strip = Card(content);
        AutomationProperties.SetName(strip, $"今日 00:00 至 {DateTime.Now:HH:mm}，语音 {minutes} 分钟，会话 {usage.Sessions} 次，工具调用 {usage.ToolCalls} 次");
        return strip;
    }

    // 卡片底部文字：主项为卡片当前值（略大、亮色，不加粗），次项为补充信息（小、蓝灰），过长时省略。
    private static Control Foot(string text, double size, double weight)
    {
        var block = Copy(text, size, weight > .5 ? Token.Foreground : Muted);
        block.TextWrapping = TextWrapping.NoWrap;
        block.TextTrimming = TextTrimming.CharacterEllipsis;
        block.FontWeight = FontWeight.Normal;
        if (weight <= .5) block.Foreground = Subtle;
        return block;
    }

    // 图标 + 数字：语义由图标承担，数字只给值。
    private static Control FootCount(string icon, string text, string tip)
    {
        var glyph = Glyph(icon, 13, Lavender);
        glyph.VerticalAlignment = VerticalAlignment.Center;
        var count = Copy(text, 13);
        var row = Across(glyph, count);
        row.Spacing = 5;
        row.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetName(row, tip);
        return row;
    }

    private Control StatusCard(string label, int page, string state, string detail, Control left, Control right,
        Control artView, Func<bool> animate)
    {
        string icon = page == PageSettings ? "M2 12h6l3-9 4 18 2-9h5" : Symbols[page];
        var glyph = Glyph(icon, 18, Lavender);
        glyph.VerticalAlignment = VerticalAlignment.Center;
        glyph.HorizontalAlignment = HorizontalAlignment.Left;
        var arrow = Glyph(Next, 14, Subtle);
        arrow.VerticalAlignment = VerticalAlignment.Center;
        arrow.HorizontalAlignment = HorizontalAlignment.Right;
        var arrowPath = (Avalonia.Controls.Shapes.Path)((Viewbox)arrow).Child!;
        left.VerticalAlignment = VerticalAlignment.Center;
        right.VerticalAlignment = VerticalAlignment.Center;
        right.HorizontalAlignment = HorizontalAlignment.Right;
        var foot = Columns("*,Auto", left, right);
        foot.ColumnSpacing = 6;
        var body = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*,Auto"),
            RowSpacing = 4,
            Margin = new Thickness(11, 9, 11, 10)
        };
        body.Children.Add(Columns("*,Auto", glyph, arrow));
        artView.IsHitTestVisible = false;
        artView.VerticalAlignment = VerticalAlignment.Stretch;
        Grid.SetRow(artView, 1);
        body.Children.Add(artView);
        Grid.SetRow(foot, 2);
        body.Children.Add(foot);
        var scrim = new Border { Background = Brushes.Transparent, CornerRadius = Compact, IsHitTestVisible = false };
        var surface = new Border
        {
            Background = new LinearGradientBrush
            {
                EndPoint = new RelativePoint(1, .45, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Color.Parse("#69555863"), 0),
                    new GradientStop(Color.Parse("#651D212B"), .36), new GradientStop(Color.Parse("#642E3044"), 1) }
            },
            BorderBrush = CardEdge, BorderThickness = new Thickness(1), CornerRadius = Compact,
            Height = 168,
            RenderTransformOrigin = new RelativePoint(.5, .5, RelativeUnit.Relative),
            Child = new Grid { Children = { body, scrim } }
        };
        if (!_still)
        {
            surface.Transitions = new Transitions
            {
                new BrushTransition { Property = Border.BorderBrushProperty, Duration = TimeSpan.FromMilliseconds(180) },
                new TransformOperationsTransition
                {
                    Property = Visual.RenderTransformProperty, Duration = TimeSpan.FromMilliseconds(160),
                    Easing = new CubicEaseOut()
                }
            };
            scrim.Transitions = new Transitions
            {
                new BrushTransition { Property = Border.BackgroundProperty, Duration = TimeSpan.FromMilliseconds(180) }
            };
        }
        bool hovered = false;
        void Hover(bool on)
        {
            if (hovered == on) return;
            hovered = on;
            surface.BorderBrush = on ? CardHoverEdge : CardEdge;
            scrim.Background = on ? CardHoverWash : Brushes.Transparent;
            arrowPath.Stroke = on ? Lavender : Subtle;
            if (animate()) surface.RenderTransform = TransformOperations.Parse(on ? "scale(0.972)" : "scale(1)");
        }
        surface.PointerEntered += (_, _) => Hover(true);
        surface.PointerExited += (_, _) => Hover(false);
        surface.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(surface).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            Navigate(page);
        };
        AutomationProperties.SetName(surface, $"{label}，{state}，{detail}，点击进入{Titles[page]}");
        return surface;
    }

    private static Pen ArtPen(Color color, double thickness, double alpha = 1, bool dashed = false)
    {
        var brush = new SolidColorBrush(Color.FromArgb((byte)Math.Clamp(alpha * 255, 0, 255), color.R, color.G, color.B));
        return new Pen(brush, thickness, dashed ? new DashStyle([2, 2.2], 0) : null, PenLineCap.Round, PenLineJoin.Round);
    }

    // 沿水平线绘制可流动的虚线：phase 递增时虚线向前推进（用于未连接与连接中的流动感）。
    private static void DrawFlowLine(DrawingContext ctx, Color tone, double thickness, double alpha,
        double x1, double x2, double y, double phase)
    {
        const double dash = 4, gap = 4;
        double span = dash + gap;
        double offset = ((phase % span) + span) % span;
        var pen = ArtPen(tone, thickness, alpha);
        for (double x = x1 - span + offset; x < x2; x += span)
        {
            double a = Math.Max(x1, x), b = Math.Min(x2, x + dash);
            if (b - a > 0.5) ctx.DrawLine(pen, new Point(a, y), new Point(b, y));
        }
    }

    // 语音供应商：两端节点之间的链路线。已连接为薄荷绿实线 + 沿线滑行的光点并带呼吸光晕；
    // 连接/重连为淡紫流动虚线 + 脉冲节点；失败为玫红断开 + 叉；未连接为灰色流动虚线 + 缓慢呼吸节点。
    // 每种状态都有动效：空闲时也在流动，切到连接后换成滑动光点。
    private static void DrawProviderArt(DrawingContext ctx, Rect r, double t, bool moving, string connection)
    {
        double cy = r.Height / 2, x1 = 12, x2 = r.Width - 12;
        Color tone = connection switch
        {
            "connected" => ArtMint,
            "connecting" or "reconnecting" => ArtLavender,
            "failed" => ArtRose,
            _ => ArtDim
        };
        bool linked = connection == "connected";
        bool busy = connection is "connecting" or "reconnecting";
        bool failed = connection == "failed";
        double gap = failed ? 14 : 0;
        double mid = (x1 + x2) / 2;
        if (linked)
        {
            var line = ArtPen(tone, 1.8, 1);
            ctx.DrawLine(line, new Point(x1, cy), new Point(x2, cy));
            double breath = moving ? .5 + .5 * Math.Sin(t * .14) : .5;
            ctx.DrawEllipse(null, ArtPen(tone, 1.4, .18 + .22 * breath), new Point(x1, cy), 8 + 1.5 * breath, 8 + 1.5 * breath);
            ctx.DrawEllipse(null, ArtPen(tone, 1.4, .18 + .22 * breath), new Point(x2, cy), 8 + 1.5 * breath, 8 + 1.5 * breath);
        }
        else if (failed)
        {
            var line = ArtPen(tone, 1.8, 1);
            ctx.DrawLine(line, new Point(x1, cy), new Point(mid - gap / 2, cy));
            ctx.DrawLine(line, new Point(mid + gap / 2, cy), new Point(x2, cy));
            var cross = ArtPen(ArtRose, 1.8);
            ctx.DrawLine(cross, new Point(mid - 4, cy - 4), new Point(mid + 4, cy + 4));
            ctx.DrawLine(cross, new Point(mid - 4, cy + 4), new Point(mid + 4, cy - 4));
        }
        else
        {
            double flow = moving ? t * .45 : 0;
            double alpha = busy ? .95 : .8;
            DrawFlowLine(ctx, tone, 1.7, alpha, x1, mid - gap / 2, cy, flow);
            DrawFlowLine(ctx, tone, 1.7, alpha, mid + gap / 2, x2, cy, flow);
        }
        double pulse = moving ? (busy ? .55 + .45 * Math.Sin(t * .22) : .72 + .28 * Math.Sin(t * .12)) : 1;
        foreach (double x in new[] { x1, x2 })
        {
            if (linked) ctx.DrawEllipse(new SolidColorBrush(tone), null, new Point(x, cy), 4.6, 4.6);
            else ctx.DrawEllipse(null, ArtPen(tone, 1.7, pulse), new Point(x, cy), 4.6, 4.6);
        }
        if (linked && moving)
        {
            double pos = (t / 50) % 1;
            double x = x1 + (x2 - x1) * pos;
            double fade = Math.Sin(pos * Math.PI);
            ctx.DrawEllipse(new SolidColorBrush(Color.FromArgb((byte)(255 * Math.Clamp(fade * 1.4, 0, 1)), tone.R, tone.G, tone.B)),
                null, new Point(x, cy), 3.2, 3.2);
            ctx.DrawEllipse(null, ArtPen(tone, 1.2, .35 * fade), new Point(x, cy), 6.5, 6.5);
        }
        // 上下两条很淡的基线，让图形在加高的卡片里不显得悬空。
        var rail = ArtPen(tone, 1, linked ? .22 : .12);
        ctx.DrawLine(rail, new Point(6, cy - 16), new Point(r.Width - 6, cy - 16));
        ctx.DrawLine(rail, new Point(6, cy + 16), new Point(r.Width - 6, cy + 16));
    }

    // 动画界面（仅第三方进程动画的兜底示意）：缓慢转动的三条轨道 + 沿轨道滑行的光点（淡紫）。
    private static void DrawAnimationArt(DrawingContext ctx, Rect r, double t, bool moving, bool builtin)
    {
        double cx = r.Width / 2, cy = r.Height / 2;
        if (builtin)
        {
            double rx = Math.Min(r.Width * .32, r.Height * .95), ry = rx * .42;
            for (int i = 0; i < 3; i++)
            {
                double rot = i * Math.PI / 3 + (moving ? t * .012 : 0);
                ctx.DrawGeometry(null, ArtPen(ArtLavender, 1.4, .82), EllipseRing(cx, cy, rx, ry, rot));
            }
            var dot = OnEllipse(cx, cy, rx, ry, 0, moving ? t * .07 : .6);
            ctx.DrawEllipse(new SolidColorBrush(ArtLavender), null, dot, 2.8, 2.8);
            return;
        }
        int bars = 5;
        double span = Math.Min(r.Width - 18, 54);
        for (int i = 0; i < bars; i++)
        {
            double wave = moving ? (Math.Sin(t * .22 + i * 1.1) + 1) / 2 : (i % 2 == 0 ? .7 : .35);
            double h = 8 + (r.Height * .7) * wave;
            double x = cx - span / 2 + span * i / (bars - 1);
            ctx.DrawLine(ArtPen(ArtMint, 2.8), new Point(x, cy - h / 2), new Point(x, cy + h / 2));
        }
    }

    // 麦克风：通话中是由真实音量驱动的频谱条（说话为玫红，其他为淡紫）；空闲待机是呼吸光环；
    // 已释放是灰环加斜杠。
    private static void DrawMicArt(DrawingContext ctx, Rect r, double t, bool moving, bool idle, bool standby, double level, string state)
    {
        double cx = r.Width / 2, cy = r.Height / 2;
        if (!idle)
        {
            Color tone = state == "speaking" ? ArtRose : ArtLavender;
            int bars = 7;
            double span = Math.Min(r.Width - 22, 58);
            double energy = Math.Clamp(level, 0, 1);
            for (int i = 0; i < bars; i++)
            {
                double wave = moving ? (Math.Sin(t * .42 + i * .8) + 1) / 2 : .5;
                double h = 5 + (r.Height * .85) * energy * (.35 + .65 * wave);
                double x = cx - span / 2 + span * i / (bars - 1);
                ctx.DrawLine(ArtPen(tone, 2.4), new Point(x, cy - h / 2), new Point(x, cy + h / 2));
            }
            return;
        }
        if (standby)
        {
            double breath = moving ? (Math.Sin(t * .12) + 1) / 2 : .5;
            double radius = 11 + 3.5 * breath;
            ctx.DrawEllipse(null, ArtPen(ArtMint, 1.6, .35 + .4 * breath), new Point(cx, cy), radius, radius);
            ctx.DrawEllipse(new SolidColorBrush(ArtMint), null, new Point(cx, cy), 3.6, 3.6);
            return;
        }
        ctx.DrawEllipse(null, ArtPen(ArtDim, 1.7, .9), new Point(cx, cy), 10, 10);
        ctx.DrawLine(ArtPen(ArtDim, 1.7, .9), new Point(cx - 8, cy + 6), new Point(cx + 8, cy - 6));
    }

    // 工具总数：小方格阵列，第一格（内置工具）薄荷绿，已启用插件的格子淡紫，未启用的只有暗描边。
    private static void DrawToolsArt(DrawingContext ctx, Rect r, double t, bool moving, int enabled, int plugins)
    {
        int total = Math.Clamp(plugins + 1, 1, 12);
        int lit = Math.Clamp(enabled + 1, 0, total);
        int cols = Math.Min(total, 6);
        int rows = (total + cols - 1) / cols;
        const double gap = 5;
        double cell = Math.Min(11, Math.Min((r.Width - 12 - (cols - 1) * gap) / cols, (r.Height - 8 - (rows - 1) * gap) / rows));
        double gridW = cols * cell + (cols - 1) * gap;
        double gridH = rows * cell + (rows - 1) * gap;
        double ox = (r.Width - gridW) / 2, oy = (r.Height - gridH) / 2;
        for (int i = 0; i < total; i++)
        {
            var rect = new Rect(ox + (i % cols) * (cell + gap), oy + (i / cols) * (cell + gap), cell, cell);
            var rounded = new RoundedRect(rect, new CornerRadius(2.2));
            if (i >= lit)
            {
                ctx.DrawRectangle(null, ArtPen(ArtDim, 1.2, .85), rounded);
                continue;
            }
            Color tone = i == 0 ? ArtMint : ArtLavender;
            double alpha = moving ? .76 + .24 * Math.Sin(t * .16 + i * .6) : 1;
            ctx.DrawRectangle(new SolidColorBrush(Color.FromArgb((byte)Math.Clamp(alpha * 255, 0, 255), tone.R, tone.G, tone.B)), null, rounded);
        }
    }

    private static Point OnEllipse(double cx, double cy, double rx, double ry, double rotation, double angle)
    {
        double x = rx * Math.Cos(angle), y = ry * Math.Sin(angle);
        double cos = Math.Cos(rotation), sin = Math.Sin(rotation);
        return new Point(cx + x * cos - y * sin, cy + x * sin + y * cos);
    }

    private static StreamGeometry EllipseRing(double cx, double cy, double rx, double ry, double rotation)
    {
        var geometry = new StreamGeometry();
        using var figure = geometry.Open();
        for (int i = 0; i <= 40; i++)
        {
            var point = OnEllipse(cx, cy, rx, ry, rotation, i * 2 * Math.PI / 40);
            if (i == 0) figure.BeginFigure(point, false);
            else figure.LineTo(point);
        }
        figure.EndFigure(false);
        return geometry;
    }
}
