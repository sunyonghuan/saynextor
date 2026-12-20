using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Layout;
using Avalonia.Threading;
using static Netor.Seenextor.App.Ui;
using static System.Math;

namespace Netor.Seenextor.App;

internal sealed partial class MainWindow
{
    // 统计页的按钮共用一套外观。焦点、选中线和边框均叠加绘制，不改变内容尺寸。
    private static readonly IBrush UsageFill = new SolidColorBrush(Color.Parse("#166973AE")),
        UsageEdge = new SolidColorBrush(Color.Parse("#38BABAFF")),
        UsageHover = new SolidColorBrush(Color.Parse("#24BAA9FF")),
        UsageAccent = new SolidColorBrush(Color.Parse("#80BAA9FF")),
        UsageSelected = new SolidColorBrush(Color.Parse("#389581FF")),
        UsageSelectedHover = new SolidColorBrush(Color.Parse("#509581FF")),
        UsagePressed = new SolidColorBrush(Color.Parse("#66BAA9FF"));

    private static readonly Avalonia.Animation.Easings.SplineEasing CssEase = new(.25,.1,.25,1),
        CssOut = new(0,0,.58,1);
    private static double Ease(double t) => CssEase.Ease(Clamp(t,0,1));
    private static SolidColorBrush Blend(IBrush from, IBrush to, double t)
    {
        var a = ((ISolidColorBrush)from).Color;
        var b = ((ISolidColorBrush)to).Color;
        byte Mix(byte x, byte y) => (byte)Round(x + (y-x)*t);
        return new SolidColorBrush(Color.FromArgb(Mix(a.A,b.A),Mix(a.R,b.R),Mix(a.G,b.G),Mix(a.B,b.B)));
    }

    // Each transition owns its clock only while mounted and moving. Reversals start at the painted state.
    private sealed class UsageTween
    {
        private readonly MainWindow _owner;
        private readonly Control _target;
        private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
        private readonly System.Diagnostics.Stopwatch _watch = new();
        private Action<double>? _draw;
        private int _duration;
        public UsageTween(MainWindow owner, Control target)
        {
            _owner = owner;
            _target = target;
            target.DetachedFromVisualTree += (_, _) => End();
            _timer.Tick += (_, _) =>
            {
                double ms = _watch.Elapsed.TotalMilliseconds;
                if (ms >= _duration || !_owner.IsActive || _owner._still) End();
                else _draw?.Invoke(ms);
            };
        }
        private void End()
        {
            _timer.Stop();
            _watch.Reset();
            _draw?.Invoke(_duration);
            _draw = null;
        }
        public void Run(int ms, Action<double> draw)
        {
            _draw = draw;
            _duration = ms;
            if (!_owner.IsActive || _owner._still || TopLevel.GetTopLevel(_target) == null) { End(); return; }
            draw(0);
            _watch.Restart();
            _timer.Start();
        }
        public void Enter(int ms, double x, double y, double opacity)
        {
            var move = new TranslateTransform();
            _target.RenderTransform = move;
            Run(ms, elapsed =>
            {
                double remaining = 1-CssOut.Ease(elapsed/ms);
                move.X = remaining*x;
                move.Y = remaining*y;
                _target.Opacity = 1-(1-opacity)*remaining;
            });
        }
    }

    private void UsageTip(Button button, string name)
    {
        AutomationProperties.SetName(button, name);
        if (ToolTip.GetTip(button) is ToolTip tip) { tip.Content = name; return; }
        var popup = new ToolTip { Content = name, Padding = new Thickness(7,4), FontSize = 12,
            Background = Hex("#ED292F40"), BorderBrush = Hex("#545B71"), BorderThickness = new Thickness(1),
            Foreground = Brushes.White, CornerRadius = Compact };
        var hint = new UsageTween(this, popup);
        popup.AttachedToVisualTree += (_, _) => hint.Enter(110, 0, 2, 0);
        ToolTip.SetTip(button, popup);
        ToolTip.SetPlacement(button, PlacementMode.Bottom);
        ToolTip.SetVerticalOffset(button, 4);
    }

    private T UsageButton<T>(T button, Control content, string name, CornerRadius? corners = null) where T : Button
    {
        var mark = new Border { Height = 2, Background = Lavender, VerticalAlignment = VerticalAlignment.Bottom };
        var edge = new Border { CornerRadius = corners ?? Compact, BorderThickness = new Thickness(1) };
        var focus = new Border { CornerRadius = edge.CornerRadius, BorderThickness = new Thickness(2), BorderBrush = Hex("#E4DDFF"), IsVisible = false };
        var face = new Grid { Children = { edge, content, mark, focus } };
        button.Template = new FuncControlTemplate<Button>((_, _) => face);
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.VerticalAlignment = VerticalAlignment.Center;
        button.Height = 28;
        button.MinWidth = button.MinHeight = 0;
        button.FocusAdorner = null;
        button.Padding = button.BorderThickness = default;
        UsageTip(button, name);
        ToolTip.SetShowDelay(button, 400);
        ToolTip.SetShowOnDisabled(button, true);
        button.GotFocus += (_, e) =>
        {
            focus.IsVisible = e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional;
            if (focus.IsVisible) ToolTip.SetIsOpen(button, true);
        };
        button.LostFocus += (_, _) => { focus.IsVisible = false; ToolTip.SetIsOpen(button, false); };
        button.KeyDown += (_, e) => { if (e.Key == Key.Escape) ToolTip.SetIsOpen(button, false); };
        button.Click += (_, _) => ToolTip.SetIsOpen(button, false);
        button.DetachedFromVisualTree += (_, _) => ToolTip.SetIsOpen(button, false);
        var fade = new UsageTween(this, button);
        var press = new UsageTween(this, button);
        var scale = new ScaleTransform();
        face.RenderTransform = scale;
        bool tab = button is RadioButton { GroupName: "UsageView" };
        var highlight = new Border { CornerRadius = Compact, Background = Wash(115,72,28,
            (0,Color.Parse("#777460B5")), (1,Color.Parse("#70554784"))) };
        if (tab) face.Children.Insert(0, highlight);
        void Paint()
        {
            bool selected = button is ToggleButton { IsChecked: true };
            bool hover = button.IsEnabled && button.IsPointerOver;
            face.Opacity = button.IsEnabled ? 1 : .5;
            mark.IsVisible = selected && !tab;
            highlight.IsVisible = selected;
            IBrush stroke = tab ? selected ? Hex("#61B6A0FD") : Brushes.Transparent : selected || hover ? UsageAccent : UsageEdge;
            IBrush fill = tab ? hover ? UsageHover : Brushes.Transparent : button.IsPressed ? UsagePressed : selected
                ? (hover ? UsageSelectedHover : UsageSelected) : (hover ? UsageHover : UsageFill);
            var oldFill = edge.Background ?? fill;
            var oldStroke = edge.BorderBrush ?? stroke;
            fade.Run(120, ms =>
            {
                var t = Ease(ms/120);
                edge.BorderBrush = Blend(oldStroke, stroke, t);
                edge.Background = Blend(oldFill, fill, t);
            });
            if (tab || button.GetType() == typeof(Button) && button.Width == 28)
            {
                double from = scale.ScaleX, to = button.IsPressed && !_still ? .96 : 1;
                press.Run(90, ms => scale.ScaleX = scale.ScaleY = from+(to-from)*Ease(ms/90));
            }
        }
        button.PropertyChanged += (_, e) =>
        {
            if (e.Property == Button.IsPressedProperty || e.Property == IsPointerOverProperty ||
                e.Property == ToggleButton.IsCheckedProperty || e.Property == IsEnabledProperty) Paint();
        };
        Paint();
        return button;
    }

    private static void UsageChoices(RadioButton[] buttons, Action<int> changed)
    {
        for (int i = 0; i < buttons.Length; i++)
        {
            var index = i;
            var button = buttons[i];
            button.IsCheckedChanged += (_, _) => { if (button.IsChecked == true) changed(index); };
            button.KeyDown += (_, e) =>
            {
                if (e.Key is not (Key.Left or Key.Right)) return;
                var next = buttons[(index + (e.Key == Key.Left ? -1 : 1) + buttons.Length) % buttons.Length];
                next.IsChecked = true;
                next.Focus(NavigationMethod.Directional);
                e.Handled = true;
            };
        }
        buttons[0].IsChecked = true;
    }

    private bool _ambient = true;
    private Control Usage()
    {
        var dial = new Dial { Width = 204, Height = 204 };
        var date = Copy("", 12, Muted);
        var period = Copy("", 11, Muted);
        period.Foreground = Lavender;
        var title = Copy("", 12);
        title.Foreground = Lavender;
        var timeline = new Grid { ColumnDefinitions = new ColumnDefinitions("*,7*"),
            Background = new SolidColorBrush(Color.Parse("#5C0E1119")) };
        timeline.Children.Add(new Border { Background = new SolidColorBrush(Color.Parse("#780E1119")) });
        var selection = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#19BAA9FF")), BorderBrush = Lavender,
            BorderThickness = new Thickness(1), Child = Columns("3,*,3",
                new Border { Background = Lavender, Height = 20 }, new Border(), new Border { Background = Lavender, Height = 20 })
        };
        Grid.SetColumn(selection, 1);
        timeline.Children.Add(selection);
        int[] periods = [7, 30, 90];
        CornerRadius[] corners = [new(3, 0, 0, 3), default, new(0, 3, 3, 0)];
        var ranges = periods.Select((n, i) => UsageButton(new RadioButton { GroupName = "UsagePeriod" },
            new TextBlock { Text = $"{n} 天", FontSize = 12, Foreground = Ink,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            $"近 {n} 天（截至昨日）", corners[i])).ToArray();
        UsageChoices(ranges, i =>
        {
            var days = periods[i];
            var today = DateTime.Today;
            period.Text = $"{days} 天合计";
            timeline.ColumnDefinitions[0].Width = new GridLength(90 - days, GridUnitType.Star);
            timeline.ColumnDefinitions[1].Width = new GridLength(days, GridUnitType.Star);
            date.Text = $"{today.AddDays(-days):MM/dd} – {today.AddDays(-1):MM/dd} · {days} 天";
        });
        var toggle = UsageButton(new ToggleButton(),
            Glyph("M12 3a9 9 0 0 1 9 9M12 21a9 9 0 0 1-9-9M5 6l1-1M19 18l-1 1M15.5 12a3.5 3.5 0 1 1-7 0 3.5 3.5 0 1 1 7 0"), "仪表持续动效");
        var play = UsageButton(new Button { IsEnabled = false }, Glyph("M7 4L20 12L7 20Z"), "回放不可用：暂无历史记录");
        var reset = UsageButton(new Button(), Glyph("M20 10a8 8 0 1 0 -1 7M20 4v6h-6"), "重置为近 7 天、语音分钟和全部供应商");
        var clock = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        var elapsed = new System.Diagnostics.Stopwatch();
        void Update()
        {
            toggle.IsEnabled = !_still;
            if (toggle.IsEnabled && _ambient && IsActive && IsVisible && WindowState != WindowState.Minimized)
            {
                if (!clock.IsEnabled) { elapsed.Restart(); clock.Start(); }
            }
            else { clock.Stop(); elapsed.Reset(); }
            toggle.IsChecked = toggle.IsEnabled && _ambient;
            UsageTip(toggle, !toggle.IsEnabled ? "已减少动态效果" : _ambient ? "关闭仪表持续动效" : "开启仪表持续动效");
        }
        toggle.Click += (_, _) => { _ambient = toggle.IsChecked == true; Update(); };
        clock.Tick += (_, _) =>
        {
            var dt = elapsed.Elapsed.TotalSeconds;
            elapsed.Restart();
            if (!_ambient || _still || !IsActive || WindowState == WindowState.Minimized) { Update(); return; }
            dial.Seconds += dt;
            dial.InvalidateVisual();
        };
        void WindowChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == WindowStateProperty || e.Property == IsActiveProperty) Update();
        }
        dial.AttachedToVisualTree += (_, _) =>
        {
            PropertyChanged += WindowChanged;
            Update();
        };
        dial.DetachedFromVisualTree += (_, _) => { clock.Stop(); PropertyChanged -= WindowChanged; };
        var source = Copy("全部供应商", 12);
        source.Foreground = Lavender;
        var headings = Columns("16*,10*,7*,7*,7*", source, Copy("分钟", 12), Copy("会话", 12), Copy("搜索", 12), Copy("待核对", 12));
        headings.Height = 25;
        foreach (var cell in headings.Children.Skip(1)) cell.HorizontalAlignment = HorizontalAlignment.Right;
        var readout = Stack(headings, new Border { Height = 1, Background = Rule },
            Copy("暂无可回放的历史记录", 12, Muted));
        readout.Margin = new Thickness(0, 10, 5, 0);
        var labels = new[] { "语音分钟", "会话时段", "联网搜索", "待核对" };
        string[] tips = ["已确认语音时长（分钟）", "已结束会话数（按开始小时）", "已确认的成功联网搜索次数", "待核对会话数"];
        string[] symbols = [Symbols[3], "M12 3a9 9 0 1 1 0 18a9 9 0 1 1 0-18M12 7v5l4 2",
            "M10 3a7 7 0 1 1 0 14a7 7 0 1 1 0-14M15 15l6 6", "M2 12h6l3-9 4 18 2-9h5"];
        var metrics = labels.Select((label, index) =>
        {
            var caption = Copy(label, 12, Muted);
            caption.LineHeight = 16;
            var value = Copy("—", 17);
            value.FontWeight = FontWeight.SemiBold;
            var values = Stack(caption, value);
            values.VerticalAlignment = VerticalAlignment.Center;
            values.Spacing = 0;
            var row = Across(Glyph(symbols[index], 18, Lavender), values);
            row.VerticalAlignment = VerticalAlignment.Center;
            var button = UsageButton(new RadioButton { GroupName = "UsageMetric" }, row, tips[index]);
            AutomationProperties.SetName(button, $"{label}，暂无数据");
            return (button, row, value);
        }).ToArray();
        var tracks = metrics.Select(m => m.button).ToArray();
        var empty = Copy("", 13, Muted);
        empty.HorizontalAlignment = HorizontalAlignment.Center;
        UsageChoices(tracks, i =>
        {
            title.Text = labels[i];
            empty.Text = "暂无" + labels[i] + "记录";
        });
        reset.Click += (_, _) => { ranges[0].IsChecked = true; tracks[0].IsChecked = true; };
        var plot = new Grid { Children = { new Graticule { Margin = new Thickness(33, 13, 13, 20) }, empty },
            Background = new RadialGradientBrush
            {
                Center = new RelativePoint(.5, 1, RelativeUnit.Relative),
                GradientOrigin = new RelativePoint(.5, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Color.Parse("#177769E8"), 0), new GradientStop(Colors.Transparent, 1) }
            } };
        var amount = Copy("—", 25);
        var unit = Copy("确认分钟", 11, Muted);
        var legend = Stack(period, amount, unit);
        legend.Spacing = 0;
        legend.VerticalAlignment = VerticalAlignment.Center;
        foreach (var text in legend.Children) text.HorizontalAlignment = HorizontalAlignment.Center;
        var gauge = new Grid { Children = { new Viewbox { Child = dial }, legend } };
        var summary = Columns("220,12,*", gauge, new Border(), readout);
        var name = Copy("暂无历史", 12, Muted);
        var separator = new Border { Height = 16, Width = 1, Background = Rule };
        var bar = Columns("*,28,4,28,21,150,10,28", name, toggle, new Border(), play, separator,
            Columns("*,*,*", ranges), new Border(), reset);
        var toolbar = new Border { BorderBrush = Rule, BorderThickness = new Thickness(0,0,0,1), Child = bar };
        var strip = Columns("*,*,*,*", tracks);
        strip.ColumnSpacing = 4;
        strip.Margin = new Thickness(0, 2);
        var status = Columns("*,Auto", title, date);
        var hint = Columns("*,Auto", Copy("90 天语音 · 截至昨日", 11, Muted), Copy("仅计已确认用量", 11, Muted));
        var dashboard = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*,Auto,Auto,Auto") };
        foreach (var item in new Control[] { toolbar, summary, strip, plot, status, timeline, hint })
        {
            Grid.SetRow(item, dashboard.Children.Count);
            dashboard.Children.Add(item);
        }

        // Detaching the dashboard stops its clock without discarding the selected range or metric.
        var slot = new Border();
        var tabs = new[] { "用量分析", "账户余额" }.Select(label => UsageButton(
            new RadioButton { GroupName = "UsageView" },
            new TextBlock { Text = label, FontSize = 12, Foreground = Ink,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }, label)).ToArray();
        var tabsBox = new Border { Background = Hex("#73101321"), CornerRadius = Compact,
            BorderBrush = Hex("#25CBD2E5"), BorderThickness = new Thickness(1), Padding = new Thickness(1),
            Child = Columns("*,2,*", tabs[0], new Border(), tabs[1]), VerticalAlignment = VerticalAlignment.Center };
        var heading = Copy("使用统计",16);
        heading.FontWeight = FontWeight.Bold;
        var header = new Border { BorderThickness = new Thickness(0,0,0,1), BorderBrush = Rule,
            Child = Columns("*,Auto", Across(Glyph(Symbols[4],18,Lavender),heading), tabsBox) };
        void Fit()
        {
            var w = ClientSize.Width - 2;
            var h = ClientSize.Height - 2;
            bool narrow = w <= 760, low = h <= 520;
            bool tiny = h <= 460;
            header.Height = h <= 555 ? 35 : 41;
            tabsBox.Width = w <= 690 ? 138 : 156;
            foreach (var tab in tabs) tab.Height = h <= 555 ? 24 : 28;
            slot.Height = Max(0, _body.Bounds.Height - header.Height);
            dashboard.Height = slot.Height;
            dial.CompactFace = w <= 630 || h <= 445;
            dial.InvalidateVisual();
            headings.ColumnDefinitions = new ColumnDefinitions(narrow ? "97,*,40,39,42" : "16*,10*,7*,7*,7*");
            date.FontSize = title.FontSize = narrow ? 11 : 12;
            bar.ColumnDefinitions[4].Width = new GridLength(narrow ? 13 : 21);
            bar.ColumnDefinitions[5].Width = new GridLength(narrow ? 132 : 150);
            bar.ColumnDefinitions[6].Width = new GridLength(narrow ? 6 : 10);
            toolbar.Height = tiny ? 32 : low ? 34 : 38;
            summary.Height = tiny ? 98 : low ? Clamp(h - 310, 108, 154) : Clamp(h * .31, 110, 230);
            summary.ColumnDefinitions[0].Width = new GridLength(narrow ? Clamp(w - 510, 108, 156) : Clamp(w * .25, 144, 236));
            summary.ColumnDefinitions[1].Width = new GridLength(narrow ? 3 : 12);
            amount.FontSize = narrow || low ? 16 : Clamp(h * .042, 19, 33);
            amount.LineHeight = amount.FontSize * 1.15;
            period.FontSize = unit.FontSize = narrow || low ? 10 : 11;
            period.LineHeight = unit.LineHeight = narrow || low ? 12 : 14;
            readout.Margin = new Thickness(5, low ? 0 : Max(summary.Height * .05, (summary.Height - 168)/2), 9, 0);
            foreach (var (button, row, value) in metrics)
            {
                row.Margin = new Thickness(narrow ? 8 : 12, 0);
                row.Spacing = narrow ? 6 : 9;
                button.Height = tiny ? 36 : low ? 40 : 48;
                value.FontSize = low ? 15 : 17;
                value.LineHeight = low ? 18 : 20;
            }
            status.Height = tiny ? 21 : low ? 22 : 24;
            timeline.Height = tiny ? 32 : low ? 34 : 44;
            hint.Height = low ? 19 : 21;
        }
        void Resize(object? sender, SizeChangedEventArgs e) => Fit();
        Fit();
        slot.AttachedToVisualTree += (_, _) => { _body.SizeChanged += Resize; Fit(); };
        slot.DetachedFromVisualTree += (_, _) => _body.SizeChanged -= Resize;
        var page = new UsageTween(this, slot);
        Control? balance = null;
        UsageChoices(tabs, index =>
        {
            slot.Child = index == 0 ? dashboard : (balance ??= Balance());
            page.Enter(160,0,4,.25);
        });
        DockPanel.SetDock(header, Dock.Top);
        return new DockPanel { Children = { header, slot } };
    }

    private sealed class Graticule : Control
    {
        public override void Render(DrawingContext c)
        {
            var pen = new Pen(Rule, .5);
            for (int i = 0; i <= 6; i++)
            {
                double x = Bounds.Width * i / 6;
                c.DrawLine(pen, new(x, 0), new(x, Bounds.Height));
            }
            for (int i = 0; i <= 4; i++)
            {
                double y = Bounds.Height * i / 4;
                c.DrawLine(pen, new(0, y), new(Bounds.Width, y));
            }
        }
    }

    private sealed class Dial : Control
    {
        public bool CompactFace;
        public double Seconds;
        private static readonly IBrush Metal = Wash(135,1,1,(0,Color.Parse("#63CBD2E5")),
            (.52,Color.Parse("#90302957")),(1,Color.Parse("#807769E8")));
        private static readonly IBrush Glow = new RadialGradientBrush { GradientStops = {
            new GradientStop(Ink.Color,0), new GradientStop(Color.Parse("#88BAA9FF"),.42),
            new GradientStop(Color.Parse("#00BAA9FF"),1) } };
        private static readonly (int Start, int End)[] Panels =
            [(0,55),(61,89),(99,115),(120,167),(174,210),(218,235),(240,303),(310,336),(342,355)];
        private static readonly IBrush Blue = new SolidColorBrush(Color.Parse("#80AAFF"));
        private static readonly (int Head, int Length, IBrush Color)[] Trails =
            [(8,40,Lavender),(71,26,Blue),(155,45,Success),(207,18,Lavender),(297,34,Blue)];
        private static readonly IBrush Lens = new RadialGradientBrush
        {
            GradientStops = { new GradientStop(Color.Parse("#4A7769E8"), 0),
                new GradientStop(Color.Parse("#20171A23"), .75), new GradientStop(Color.Parse("#1ABAA9FF"), 1) }
        };
        private static Point At(double r, double degrees)
        {
            double angle = degrees * PI / 180;
            return new(102 + r * Cos(angle), 102 + r * Sin(angle));
        }
        public override void Render(DrawingContext c)
        {
            void Curve(double radius, double start, double end, IPen pen)
            {
                var path = new StreamGeometry();
                using (var ctx = path.Open())
                {
                    ctx.BeginFigure(At(radius, start), false);
                    ctx.ArcTo(At(radius, end), new Size(radius, radius), 0, end-start > 180, SweepDirection.Clockwise);
                    ctx.EndFigure(false);
                }
                c.DrawGeometry(null, pen, path);
            }
            var center = new Point(102, 102);
            c.DrawEllipse(Lens, new Pen(Rule), center, 54, 54);
            if (!CompactFace) c.DrawEllipse(null,new Pen(Hex("#33BAA9FF")),center,100,100);
            c.DrawEllipse(null,new Pen(Hex("#4080AAFF")),center,89,89);
            c.DrawEllipse(null,new Pen(Hex("#26BAA9FF")),center,76,76);
            Curve(60,130,410,new Pen(Hex("#1BCBD2E5"),6));
            var tick = new Pen(Hex("#56CBD2E5"));
            var major = new Pen(Secondary);
            for (int i = 0; i <= 60; i++)
            {
                if (CompactFace && i%5 != 0) continue;
                double angle = 130 + 280.0*i/60;
                c.DrawLine(i%5 == 0 ? major : tick, At(i%5 == 0 ? 65 : 67, angle), At(70, angle));
            }
            double spin = Seconds*360/29;
            for (int i = 0; i < Panels.Length; i++)
            {
                var (start,end) = Panels[i];
                var panel = new StreamGeometry();
                using (var ctx = panel.Open())
                {
                    ctx.BeginFigure(At(97,spin+start+3),true);
                    ctx.ArcTo(At(97,spin+end), new Size(97,97),0,false,SweepDirection.Clockwise);
                    ctx.LineTo(At(91,spin+end-3));
                    ctx.ArcTo(At(91,spin+start), new Size(91,91),0,false,SweepDirection.CounterClockwise);
                    ctx.EndFigure(true);
                }
                bool longer = i%3 == 0;
                c.DrawGeometry(Metal,new Pen(Hex("#6BCBD2E5"),.8),panel);
                Curve(96.5,spin+start+3,spin+end-1,new Pen(longer ? Hex("#D5CAFF") : Blue,longer ? 1.6 : 1));
                using (c.PushOpacity(longer ? .83 : .44))
                    Curve(93.5,spin+start+4,spin+start+(end-start)*.62,new Pen(longer ? Lavender : Blue,2.2));
                if (!CompactFace)
                    for (int j=8; j<=12; j+=4) c.DrawLine(new Pen(Hex("#99EEF1FA")),At(92,spin+end-j),At(96,spin+end-j+2));
            }
            for (int i = 0; i < 12; i++)
            {
                double angle = 7 + i*30 - Seconds*360/17;
                if (i%3 == 0)
                {
                    Curve(85,angle,angle+18,new Pen(Blue,2));
                    c.DrawLine(major,At(82,angle+20),At(85,angle+24));
                    c.DrawLine(major,At(85,angle+24),At(88,angle+20));
                }
                else for (int j = 0; j < 5; j++, angle += 5)
                    c.DrawLine(j == 0 ? new Pen(Lavender,2.6) : major,At(82,angle),At(j == 0 ? 88 : 86,angle));
            }
            foreach (var (head,length,color) in Trails)
            {
                double angle = head + Seconds*360/9;
                for (int j = 0; j < 8; j++)
                {
                    double start = angle-length+j*length/8.0;
                    using (c.PushOpacity((j+1)/9.0)) Curve(76,start,start+length/8.0+.1,new Pen(color,1+j*.25));
                }
                c.DrawEllipse(Glow,null,At(76,angle),6,6);
                c.DrawEllipse(Ink,null,At(76,angle),2,2);
            }
        }
    }
}

