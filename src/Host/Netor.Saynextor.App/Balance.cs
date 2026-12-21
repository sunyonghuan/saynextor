using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using static Netor.Saynextor.App.Ui;

namespace Netor.Saynextor.App;

internal sealed partial class MainWindow
{
    private static TextBlock WalletText(string text, double size, IBrush color) => new()
    {
        Text = text, FontSize = size, Foreground = color, VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap
    };

    private Control Balance()
    {
        var providers = _catalog.For("provider").ToArray();
        if (providers.Length == 0) return Card(Copy("本地暂无语音供应商，余额查询未接入。"));
        int selected = Math.Max(0, Array.FindIndex(providers, p => p.Id == Prefs.ProviderId));
        int capacity = 1;
        var previous = UsageButton(new Button(), Glyph("M15 5l-7 7 7 7"), "上一页");
        var next = UsageButton(new Button(), Glyph("M9 5l7 7-7 7"), "下一页");
        var count = WalletText("", 12, Secondary);
        count.HorizontalAlignment = HorizontalAlignment.Center;
        var hint = Copy("滚轮或 ← → 翻页", 12, Muted);
        var pager = Across(hint, previous, count, next);
        previous.Width = next.Width = 28;
        count.MinWidth = 34;
        var toolbar = Columns("*,Auto", Copy($"账户卡包  ·  {providers.Length} 家供应商", 12, Muted), pager);
        var deck = new Grid();
        var details = new Border();
        var view = Stack(toolbar, deck, details);
        view.MaxWidth = 1100;
        view.Spacing = 0;
        view.VerticalAlignment = VerticalAlignment.Center;
        var slide = new UsageTween(this, deck);
        var arrive = new UsageTween(this, details);
        void Render(bool focus)
        {
            double w = ClientSize.Width - 2, h = ClientSize.Height - 2;
            capacity = w < 655 ? 1 : w < 815 ? 2 : 3;
            int first = selected / capacity * capacity;
            int length = Math.Min(capacity, providers.Length - first);
            bool low = h <= 555, tiny = h <= 460;
            toolbar.Height = tiny ? 34 : low ? 38 : 54;
            hint.IsVisible = w > 800;
            pager.Spacing = w <= 690 ? 4 : 8;
            pager.IsVisible = providers.Length > capacity;
            previous.IsEnabled = first > 0;
            next.IsEnabled = first + length < providers.Length;
            UsageTip(previous, previous.IsEnabled ? "上一页（←）" : "上一页不可用：已是第一页");
            UsageTip(next, next.IsEnabled ? "下一页（→）" : "下一页不可用：已是最后一页");
            count.Text = $"{first / capacity + 1} / {(providers.Length - 1) / capacity + 1}";
            deck.Height = tiny ? 108 : low ? Math.Clamp(h - 302, 112, 177) : Math.Clamp(h * .35, 174, 255);
            deck.Margin = new Thickness(0, low ? 0 : 3, 0, tiny ? 5 : low ? 7 : 16);
            deck.ColumnSpacing = w <= 800 ? 8 : 12;
            double width = Math.Clamp(_body.Bounds.Width, 1, view.MaxWidth);
            double cardWidth = Math.Max(1, (width - (length-1)*deck.ColumnSpacing) / length);
            deck.Children.Clear();
            deck.ColumnDefinitions = new ColumnDefinitions(string.Join(",", Enumerable.Repeat("*", length)));
            for (int i = first; i < first + length; ++i)
            {
                int index = i;
                var p = providers[i];
                bool moss = IsBundledMoss(p);
                string label = moss ? "MOSS" : p.Id;
                string[] palette = ["#BDA4FF", "#77C3FF", "#6DE7C8", "#FFB98F", "#99AEFF", "#9FBCD7", "#F6A5DF", "#6ADCEC", "#FACF8B"];
                var tone = Color.Parse(palette[moss ? 0 : i % palette.Length]);
                var button = WalletCard(label, moss, i == selected, length == 1, low, tone, w, cardWidth, deck.Height);
                button.Click += (_, _) => Select(index);
                Grid.SetColumn(button, i - first);
                deck.Children.Add(button);
                if (i != selected) continue;
                details.Child = WalletDetails(label, moss, low, tiny, tone, w, width);
                if (focus) button.Focus(NavigationMethod.Directional);
            }
        }
        void Select(int index)
        {
            if (index < 0 || index >= providers.Length || index == selected) return;
            int direction = Math.Sign(index / capacity - selected / capacity);
            selected = index;
            Render(true);
            if (direction != 0) slide.Enter(210, 16 * direction, 0, .32);
            arrive.Enter(210, 10, 0, .32);
        }
        void Flip(int delta) => Select((selected / capacity + delta) * capacity);
        previous.Click += (_, _) => Flip(-1);
        next.Click += (_, _) => Flip(1);
        long lastWheel = -400;
        deck.PointerWheelChanged += (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.None || providers.Length <= capacity) return;
            double delta = Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y) ? e.Delta.X : e.Delta.Y;
            int target = (selected / capacity - Math.Sign(delta)) * capacity;
            if (delta == 0 || target < 0 || target >= providers.Length) return;
            e.Handled = true;
            if (Environment.TickCount64 - lastWheel < 380) return;
            lastWheel = Environment.TickCount64;
            Flip(-Math.Sign(delta));
        };
        void Keys(object? sender, KeyEventArgs e)
        {
            if (e.KeyModifiers != KeyModifiers.None) return;
            switch (e.Key)
            {
                case Key.Left: case Key.Right:
                    int d = e.Key == Key.Left ? -1 : 1;
                    if (providers.Length > capacity) Flip(d);
                    else Select((selected + d + providers.Length) % providers.Length);
                    break;
                case Key.Home: Select(0); break;
                case Key.End: Select(providers.Length - 1); break;
                case Key.PageUp: Flip(-1); break;
                case Key.PageDown: Flip(1); break;
                default: return;
            }
            e.Handled = true;
        }
        void Resize(object? sender, SizeChangedEventArgs args) => Render(deck.IsKeyboardFocusWithin);
        view.AttachedToVisualTree += (_, _) =>
        {
            _body.SizeChanged += Resize;
            _body.KeyDown += Keys;
            Render(false);
            arrive.Enter(210, 10, 0, .32);
        };
        view.DetachedFromVisualTree += (_, _) => { _body.SizeChanged -= Resize; _body.KeyDown -= Keys; };
        return view;
    }

    private static SolidColorBrush Tint(Color tone, byte alpha) => new(Color.FromArgb(alpha, tone.R, tone.G, tone.B));
    private static SolidColorBrush Hex(string hex) => new(Color.Parse(hex));
    private static RelativePoint Rel(double x, double y) => new(x, y, RelativeUnit.Relative);

    // CSS gradients project the rectangle's corners onto the angle vector.
    private static LinearGradientBrush Wash(double degrees, double width, double height, params (double at, Color color)[] stops)
    {
        double x = Math.Sin(degrees * Math.PI / 180), y = -Math.Cos(degrees * Math.PI / 180);
        double radius = (Math.Abs(width * x) + Math.Abs(height * y)) / 2;
        x *= radius / width;
        y *= radius / height;
        var brush = new LinearGradientBrush { StartPoint = Rel(.5-x,.5-y), EndPoint = Rel(.5+x,.5+y) };
        foreach (var (at, color) in stops) brush.GradientStops.Add(new GradientStop(color, at));
        return brush;
    }

    private Button WalletCard(string label, bool moss, bool selected, bool hero, bool low, Color tone,
        double w, double width, double height)
    {
        var accent = new SolidColorBrush(tone);
        var logo = moss ? "M2 15V9m4 10V5l6 9 6-9v14M10 18l2 3 2-3M22 9v6" : "M12 2L22 8V16L12 22L2 16V8ZM2 8L12 14L22 8M12 14V22";
        int size = hero ? low ? 170 : 250 : low ? 104 : 142;
        var mark = (Viewbox)Glyph(logo, size, accent);
        ((Avalonia.Controls.Shapes.Path)mark.Child!).StrokeThickness = .48;
        mark.Opacity = .18;
        Canvas.SetLeft(mark, width - size + (hero ? w <= 690 ? 0 : -width * .09 : 24));
        Canvas.SetTop(mark, height * (hero ? -.1 : .1));
        var angle = new RotateTransform(-14);
        var drift = new TranslateTransform();
        mark.RenderTransform = new TransformGroup { Children = { angle, drift } };
        var sweep = new TranslateTransform(-width, 0);
        var origin = Rel(.9, .04);
        var glow = new RadialGradientBrush
        {
            Center = origin, GradientOrigin = origin,
            RadiusX = new RelativeScalar(.853, RelativeUnit.Relative), RadiusY = new RelativeScalar(.91, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Tint(tone, 82).Color, 0), new GradientStop(Tint(tone, 0).Color, 1) }
        };
        var glass = new Grid
        {
            ClipToBounds = true,
            Background = Wash(18, width, height, (0, Color.Parse("#ED131928")), (1, Color.Parse("#CE202538"))),
            Children =
            {
                new Border { Background = Wash(135, width, height, (0,Tint(tone,33).Color), (.59,Tint(tone,0).Color)) },
                new Border { Background = glow }, new Canvas { Children = { mark } },
                new Border { RenderTransform = sweep, Background = Wash(119,width,height,
                    (.32,Colors.Transparent),(.5,Color.Parse("#11FFFFFF")),(.64,Colors.Transparent)) },
                new Border { VerticalAlignment = VerticalAlignment.Top, Height = 1, Background = Hex(selected ? "#40FFFFFF" : "#21FFFFFF") }
            }
        };
        var name = WalletText(label, hero ? 18 : low ? 13 : 15, Ink);
        name.FontWeight = FontWeight.SemiBold;
        name.LetterSpacing = .3;
        var symbol = Glyph(logo, low ? 18 : 24, accent);
        symbol.HorizontalAlignment = HorizontalAlignment.Left;
        var caption = Columns(low ? "26,*,Auto" : "32,*,Auto", symbol, name,
            selected && !hero ? Glyph("M4 12l5 5 11-11", 16, accent) : new Border());
        double font = hero ? Math.Clamp(w*.05,34,55) : low ? 24 : w is >=815 and <=855 ? 26 : Math.Clamp(w*.035,24,36);
        var amount = WalletText("—", font, Brushes.White);
        amount.FontWeight = FontWeight.SemiBold;
        amount.LineHeight = font * 1.2;
        var value = Stack(WalletText("可用余额", 12, Hex("#DEE4F3")), amount);
        value.Spacing = 2;
        var flag = WalletFlag();
        var status = WalletText("无查询能力", 12, Hex("#CAD3E8"));
        Control content;
        if (hero)
        {
            var tail = Stack(flag, status);
            tail.HorizontalAlignment = HorizontalAlignment.Right;
            tail.VerticalAlignment = VerticalAlignment.Bottom;
            flag.HorizontalAlignment = HorizontalAlignment.Right;
            var left = Stack(caption, value);
            left.Spacing = low ? 5 : 22;
            content = Columns(w <= 690 ? "1.3*,*" : "*,*", left, tail);
            content.VerticalAlignment = VerticalAlignment.Center;
            content.Margin = new Thickness(low ? 22 : width*.06, 0);
        }
        else
        {
            var rows = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
            value.VerticalAlignment = VerticalAlignment.Center;
            var tail = new Border { Child = Columns("*,Auto", flag, status), BorderBrush = Rule,
                BorderThickness = new Thickness(0,1,0,0), Padding = new Thickness(0,low ? 4 : 10,0,0) };
            Grid.SetRow(value, 1);
            Grid.SetRow(tail, 2);
            rows.Children.Add(caption);
            rows.Children.Add(value);
            rows.Children.Add(tail);
            content = rows;
            content.Margin = new Thickness(low || w is >=815 and <=855 ? 10 : w <= 800 ? 12 : 16, low ? 7 : w <= 800 ? 12 : 16);
        }
        glass.Children.Add(content);
        if (selected) glass.Children.Add(new Border { Background = accent, Width = width*.36, Height = 2,
            BoxShadow = new BoxShadows(new BoxShadow { Color = tone, Blur = 10 }),
            VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center });
        var lift = new TranslateTransform();
        var scale = new ScaleTransform();
        var face = new Border { CornerRadius = Compact, BorderThickness = new Thickness(1), Child = glass,
            RenderTransform = new TransformGroup { Children = { lift, scale } } };
        var focus = new Border { CornerRadius = Compact, BorderBrush = Lavender, BorderThickness = new Thickness(2),
            Margin = new Thickness(-3), IsVisible = false, IsHitTestVisible = false };
        var button = new Button { Template = new FuncControlTemplate<Button>((_, _) => new Grid { Children = { face, focus } }),
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
            FocusAdorner = null, Padding = default, BorderThickness = default };
        AutomationProperties.SetName(button, $"{label}，余额查询未接入，{(selected ? "已选中" : "查看详情")}");
        button.GotFocus += (_, e) => focus.IsVisible = e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional;
        button.LostFocus += (_, _) => focus.IsVisible = false;
        var hover = new UsageTween(this, button);
        var press = new UsageTween(this, button);
        double raised = 0, shine = 0, rotation = 0, border = 0, shadow = 0;
        void Paint()
        {
            angle.Angle = -14 + 6*rotation;
            drift.X = -5*rotation;
            drift.Y = -3*rotation;
            sweep.X = width*(2*shine-1);
            lift.Y = -3*raised;
            face.Background = Tint(Color.Parse("#272C42"), (byte)(255*border));
            face.BorderBrush = selected ? accent : Blend(Hex("#42E4EAFF"), Tint(tone,184),border);
            face.BoxShadow = selected ? new BoxShadows(new BoxShadow { Color = Tint(tone,48).Color, Blur = 20 },
                [new BoxShadow { Color = Color.Parse("#1F080A14"), OffsetY = 8, Blur = 14 }]) :
                new BoxShadows(new BoxShadow { Color = Tint(Color.Parse("#080B15"),(byte)(30*(1-shadow))).Color, OffsetY = 6, Blur = 16 });
        }
        button.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsPointerOverProperty)
            {
                double target = button.IsPointerOver ? 1 : 0;
                double a = raised, b = shine, c = rotation, d = border, f = shadow;
                hover.Run(640, ms =>
                {
                    raised = a+(target-a)*Ease(ms/180);
                    shine = b+(target-b)*Ease(ms/640);
                    rotation = c+(target-c)*Ease(ms/400);
                    border = d+(target-d)*Ease(ms/160);
                    shadow = f+(target-f)*Ease(ms/200);
                    if (_still) raised = shine = rotation = 0;
                    Paint();
                });
            }
            if (e.Property == Button.IsPressedProperty)
            {
                double from = scale.ScaleX, to = button.IsPressed && !_still ? .96 : 1;
                press.Run(180, ms => scale.ScaleX = scale.ScaleY = from+(to-from)*Ease(ms/180));
            }
        };
        Paint();
        return button;
    }

    private static StackPanel WalletFlag()
    {
        var warn = Hex("#FFCA9E");
        var flag = Across(new Border { Width = 5, Height = 5, CornerRadius = new(3), Background = warn,
            BoxShadow = new BoxShadows(new BoxShadow { Color = warn.Color, Blur = 7 }) }, WalletText("未接入",12,warn));
        flag.Spacing = 6;
        return flag;
    }

    private Control WalletDetails(string name, bool moss, bool low, bool tiny, Color tone, double w, double width)
    {
        var refresh = UsageButton(new Button { IsEnabled = false }, Glyph("M20 10a8 8 0 1 0 -1 7M20 4v6h-6"), "刷新不可用：余额查询未接入");
        var title = WalletText(name + " · 账户详情", w <= 690 ? 13 : 14, Ink);
        title.FontWeight = FontWeight.Bold;
        var flag = WalletFlag();
        flag.IsVisible = w > 690;
        title.MaxWidth = width*.6;
        var top = Columns("Auto,*,28", title, flag, refresh);
        top.ColumnSpacing = w <= 800 ? 5 : 8;
        var source = WalletText(moss ? "MOSS MCP 授权账户积分，未核验与语音 Key 同账户" : "暂无账户信息，选择卡片不会切换语音供应商。", 12, Hex("#D6DBEF"));
        source.Margin = new Thickness(0, low ? 2 : 6, 0, tiny ? 2 : low ? 4 : 14);
        var fields = new[] { "冻结", "今日用量", "本月用量" }.Select((label, i) =>
        {
            var value = WalletText("—", low || w <= 690 ? 16 : 19, Ink);
            value.FontWeight = FontWeight.SemiBold;
            var data = Stack(Copy(label, 12, Muted), value);
            data.Spacing = low ? 0 : 2;
            return new Border { BorderBrush = Rule, BorderThickness = new Thickness(i == 0 ? 0 : 1, 0, 0, 0),
                Padding = new Thickness(i == 0 ? 0 : width*(w <= 800 ? .032 : .048), 0, 0, 0), Child = data };
        }).ToArray();
        var meta = Hex("#C2CCE0");
        var note = WalletText("— 表示未知", 12, meta);
        note.IsVisible = w > 690;
        var footer = Columns("20,*,Auto", Glyph("M12 3a9 9 0 1 1 0 18a9 9 0 1 1 0-18M12 7v5l4 2", 14, meta),
            WalletText("余额查询未接入，尚无结果", 12, meta), note);
        footer.Margin = new Thickness(0, tiny ? 2 : low ? 4 : 12, 0, 0);
        var info = Stack(top, source, new Border { BorderThickness = new Thickness(0,1,0,0), BorderBrush = Rule,
            Padding = new Thickness(0,tiny ? 3 : low ? 5 : 10,0,0), Child = Columns("*,*,*", fields) }, footer);
        info.Spacing = 0;
        info.Margin = new Thickness(low ? 9 : w <= 800 ? 10 : 16, tiny ? 4 : low ? 6 : 14);
        return new Border { CornerRadius = Compact, BorderBrush = Hex("#42E4EAFF"), BorderThickness = new Thickness(1),
            Background = Hex("#B5171C2B"), BoxShadow = new BoxShadows(new BoxShadow { Color = Color.Parse("#1E080B15"), OffsetY = 6, Blur = 16 }),
            Child = new Border { Background = Wash(108,width,low ? 120 : 180,(0,Tint(tone,23).Color),(.5,Tint(tone,0).Color)),
                BorderBrush = Tint(tone,135), BorderThickness = new Thickness(0,1,0,0), Child = info } };
    }
}
