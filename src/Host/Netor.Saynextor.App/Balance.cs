using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Netor.Saynextor.PluginRuntime;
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
        // 每家供应商一个会话；离页统一释放，实例退出即需重新授权。
        var sessions = new Dictionary<string, WalletSession>();
        var page = new CancellationTokenSource();
        long pageGeneration = 0;
        string? pendingConnect = null;
        WalletSession? Session(Plugin plugin) => sessions.GetValueOrDefault(plugin.Id);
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
                var button = WalletCard(label, moss, i == selected, length == 1, low, tone, w, cardWidth, deck.Height, Session(p));
                button.Click += (_, _) => Select(index);
                Grid.SetColumn(button, i - first);
                deck.Children.Add(button);
                if (i != selected) continue;
                details.Child = WalletDetails(label, moss, low, tiny, tone, w, width, p, Session(p),
                    () => Render(false), page.Token, pendingConnect, value => pendingConnect = value);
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
        async Task OpenSessions()
        {
            long start = Interlocked.Read(ref pageGeneration);
            foreach (var plugin in providers)
            {
                if (page.IsCancellationRequested) return;
                var session = new WalletSession(plugin);
                sessions[plugin.Id] = session;
                try
                {
                    await session.Open(page.Token);
                    if (session.OAuth) await session.ReadStatus(page.Token);
                }
                catch { /* 不支持或打不开：保持未接入，不试发 */ }
                if (start != Interlocked.Read(ref pageGeneration)) return;
                if (deck.IsVisible) Render(false);
            }
        }
        view.AttachedToVisualTree += (_, _) =>
        {
            _body.SizeChanged += Resize;
            _body.KeyDown += Keys;
            Render(false);
            arrive.Enter(210, 10, 0, .32);
            _ = OpenSessions();
        };
        view.DetachedFromVisualTree += (_, _) =>
        {
            _body.SizeChanged -= Resize;
            _body.KeyDown -= Keys;
            // 离页清空展示并取消在途操作。
            Interlocked.Increment(ref pageGeneration);
            page.Cancel();
            foreach (var session in sessions.Values) _ = session.DisposeAsync().AsTask();
            sessions.Clear();
        };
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
        double w, double width, double height, WalletSession? session)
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
        var snapshot = session?.Snapshot;
        string amountText = snapshot?["available"]?.GetValue<string>() is string available
            ? available + (snapshot["unit"]?.GetValue<string>() is string unit ? " " + unit : "")
            : "—";
        var amount = WalletText(amountText, font, Brushes.White);
        amount.FontWeight = FontWeight.SemiBold;
        amount.LineHeight = font * 1.2;
        var value = Stack(WalletText("可用余额", 12, Hex("#DEE4F3")), amount);
        value.Spacing = 2;
        var flag = WalletFlag(session);
        var status = WalletText(WalletStatus(session), 12, Hex("#CAD3E8"));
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
        AutomationProperties.SetName(button, $"{label}，{WalletStatus(session)}，{(selected ? "已选中" : "查看详情")}");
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

    // 状态口径：未接入 / 待连接 / 待刷新 / 已就绪 / 需重新连接 / 刷新失败。
    private static string WalletStatus(WalletSession? session)
    {
        if (session is not { Supported: true }) return "无查询能力";
        if (session.Error is { Length: > 0 } && session.Authorized == false) return "需重新连接";
        if (session.OAuth && session.Authorized != true) return "待连接账户";
        if (session.Snapshot == null) return "待刷新";
        return session.Stale ? "上次结果，刷新失败" : "已就绪";
    }

    private static StackPanel WalletFlag(WalletSession? session)
    {
        bool ready = session is { Supported: true, Snapshot: not null, Stale: false };
        bool pending = session is { Supported: true } && !ready;
        var tone = Hex(ready ? "#8FE3B0" : pending ? "#9FC7FF" : "#FFCA9E");
        string text = ready ? "已接入" : pending ? "待刷新" : "未接入";
        if (session is { Supported: true } && session.Authorized == false && session.Error != null)
        {
            tone = Hex("#FFCA9E");
            text = "需重连";
        }
        var flag = Across(new Border { Width = 5, Height = 5, CornerRadius = new(3), Background = tone,
            BoxShadow = new BoxShadows(new BoxShadow { Color = tone.Color, Blur = 7 }) }, WalletText(text,12,tone));
        flag.Spacing = 6;
        return flag;
    }

    private Control WalletDetails(string name, bool moss, bool low, bool tiny, Color tone, double w, double width,
        Plugin plugin, WalletSession? session, Action repaint, CancellationToken token,
        string? pendingConnect, Action<string?> setPending)
    {
        bool supported = session is { Supported: true };
        bool oauth = session is { OAuth: true };
        bool authorized = session?.Authorized == true;
        bool busy = session?.Busy == true;
        bool canRefresh = supported && (!oauth || authorized) && !busy;
        var refresh = UsageButton(new Button { IsEnabled = canRefresh }, Glyph("M20 10a8 8 0 1 0 -1 7M20 4v6h-6"),
            canRefresh ? "刷新余额（手动，一次）"
                : !supported ? "刷新不可用：余额查询未接入"
                : oauth && !authorized ? "刷新不可用：请先连接账户" : "正在处理，请稍候");
        refresh.Click += async (_, _) =>
        {
            if (session == null || busy) return;
            try
            {
                await session.Refresh(token);
            }
            catch (RpcFault) { }
            catch (OperationCanceledException) { }
            catch (Exception) { }
            if (!token.IsCancellationRequested) repaint();
        };
        var title = WalletText(name + " · 账户详情", w <= 690 ? 13 : 14, Ink);
        title.FontWeight = FontWeight.Bold;
        var flag = WalletFlag(session);
        flag.IsVisible = w > 690;
        title.MaxWidth = width*.6;
        var top = Columns("Auto,*,28", title, flag, refresh);
        top.ColumnSpacing = w <= 800 ? 5 : 8;
        var source = WalletText(moss ? "MOSS MCP 授权账户积分，未核验与语音 Key 同账户" : "暂无账户信息，选择卡片不会切换语音供应商。", 12, Hex("#D6DBEF"));
        source.Margin = new Thickness(0, low ? 2 : 6, 0, tiny ? 2 : low ? 4 : 14);
        // 仅 OAuth：未授权显示连接入口与用途说明；已授权显示断开。更换账户先断开。
        Control accountRow = new Border();
        if (supported && oauth)
        {
            if (!authorized)
            {
                if (pendingConnect == plugin.Id)
                {
                    // 先说明用途，用户确认才授权；拒绝或取消不查询。
                    var yes = IconAction(IconCheck, "确认连接：打开 MOSS 官方登录页", () => _ = Connect());
                    async Task Connect()
                    {
                        setPending(null);
                        if (session == null) return;
                        try { await session.Authorize(token); }
                        catch (RpcFault fault) { Toast(fault.Message == "busy" ? "操作正在进行，请稍候" : "授权未完成，请重试", ToastKind.Error); }
                        catch (OperationCanceledException) { }
                        catch (Exception) { Toast("授权未完成，请重试", ToastKind.Error); }
                        if (!token.IsCancellationRequested) repaint();
                    }
                    yes.Background = Selected;
                    var no = IconAction(IconClose, "取消连接", () => { setPending(null); repaint(); });
                    var buttons = Across(yes, no);
                    buttons.Spacing = 6;
                    accountRow = new Border { MinHeight = 40, Padding = new Thickness(6, 4),
                        Child = Columns("*,Auto",
                            WalletText("将打开 MOSS 官方登录页，仅用于读取积分余额与用量；不发送语音 Key，不计费。", 12, Ink), buttons) };
                }
                else
                {
                    const string linkIcon = "M12 2a5 5 0 0 1 5 5v3h2v10H5V10h2V7a5 5 0 0 1 5-5Z";
                    var connect = UsageButton(new Button { IsEnabled = !busy },
                        Across(Glyph(linkIcon, 14, Ink), WalletText("连接账户", 12, Ink)),
                        "连接 MOSS 账户：将打开官方登录页，仅用于读取积分余额与用量");
                    connect.Click += (_, _) => { setPending(plugin.Id); repaint(); };
                    accountRow = Across(connect, Copy("授权后可手动刷新，不会自动查询", 12, Muted));
                }
            }
            else
            {
                const string unlinkIcon = "M9 21H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h4M16 17l5-5-5-5M21 12H9";
                var disconnect = UsageButton(new Button { IsEnabled = !busy },
                    Across(Glyph(unlinkIcon, 14, Ink), WalletText("断开", 12, Ink)),
                    "断开本地授权：清除本插件保存的授权，不影响官方账户");
                disconnect.Click += async (_, _) =>
                {
                    if (session == null || busy) return;
                    try { await session.Disconnect(token); }
                    catch (OperationCanceledException) { }
                    catch (Exception) { }
                    if (!token.IsCancellationRequested) repaint();
                };
                accountRow = Across(disconnect, Copy("更换账户请先断开；远端撤权请在 MOSS 官方账户侧办理", 12, Muted));
            }
        }
        var snapshot = session?.Snapshot;
        string Field(string key) => snapshot?[key]?.GetValue<string>() ?? "—";
        var fields = new[] { ("冻结", "frozen"), ("今日用量", "usedToday"), ("本月用量", "usedMonth") }.Select((pair, i) =>
        {
            var (label, key) = pair;
            var value = WalletText(Field(key), low || w <= 690 ? 16 : 19, Ink);
            value.FontWeight = FontWeight.SemiBold;
            var data = Stack(Copy(label, 12, Muted), value);
            data.Spacing = low ? 0 : 2;
            return new Border { BorderBrush = Rule, BorderThickness = new Thickness(i == 0 ? 0 : 1, 0, 0, 0),
                Padding = new Thickness(i == 0 ? 0 : width*(w <= 800 ? .032 : .048), 0, 0, 0), Child = data };
        }).ToArray();
        var meta = Hex("#C2CCE0");
        var note = WalletText("— 表示未知", 12, meta);
        note.IsVisible = w > 690;
        string footerText = !supported ? "余额查询未接入，尚无结果"
            : session!.Error is { Length: > 0 } error ? error
            : snapshot?["queriedAt"]?.GetValue<string>() is string at ? $"查询时间 {at}"
            : oauth && !authorized ? "尚未连接账户，连接后可手动刷新"
            : "已连接，点击刷新获取余额";
        var footer = Columns("20,*,Auto", Glyph("M12 3a9 9 0 1 1 0 18a9 9 0 1 1 0-18M12 7v5l4 2", 14, meta),
            WalletText(footerText, 12, meta), note);
        footer.Margin = new Thickness(0, tiny ? 2 : low ? 4 : 12, 0, 0);
        var info = Stack(top, source, accountRow, new Border { BorderThickness = new Thickness(0,1,0,0), BorderBrush = Rule,
            Padding = new Thickness(0,tiny ? 3 : low ? 5 : 10,0,0), Child = Columns("*,*,*", fields) }, footer);
        info.Spacing = 0;
        info.Margin = new Thickness(low ? 9 : w <= 800 ? 10 : 16, tiny ? 4 : low ? 6 : 14);
        return new Border { CornerRadius = Compact, BorderBrush = Hex("#42E4EAFF"), BorderThickness = new Thickness(1),
            Background = Hex("#B5171C2B"), BoxShadow = new BoxShadows(new BoxShadow { Color = Color.Parse("#1E080B15"), OffsetY = 6, Blur = 16 }),
            Child = new Border { Background = Wash(108,width,low ? 120 : 180,(0,Tint(tone,23).Color),(.5,Tint(tone,0).Color)),
                BorderBrush = Tint(tone,135), BorderThickness = new Thickness(0,1,0,0), Child = info } };
    }

    // 余额会话：OAuth 凭据只在 Provider 实例内存，故页面期间持有长驻 peer；
    // 离页即释放，实例退出后需重新授权（契约已预期）。快照只存页面内存，不落盘、不播报。
    private sealed class WalletSession : IAsyncDisposable
    {
        private readonly Plugin _plugin;
        private readonly CancellationTokenSource _life = new();
        private readonly SemaphoreSlim _gate = new(1, 1);
        private PluginPeer? _peer;
        private string? _mode;
        private long _generation;

        public WalletSession(Plugin plugin) => _plugin = plugin;

        public bool Supported => _mode != null;
        public bool OAuth => _mode == "oauth";
        public bool? Authorized { get; private set; }
        public JsonObject? Snapshot { get; private set; }
        public string? Error { get; private set; }
        public bool Stale { get; private set; }
        // 同实例授权与查询互斥；UI 据此禁用重复点击。
        public bool Busy => _gate.CurrentCount == 0;

        // 打开实例并协商能力；不支持时保持禁用，不试发、不猜测。
        public async Task Open(CancellationToken token)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _life.Token);
            var peer = await Task.Run(() => PluginPeer.OpenAsync(_plugin, token: linked.Token), linked.Token);
            try
            {
                var desc = await peer.CallAsync("provider.describe", new(), token: linked.Token);
                peer.CheckIdentity(desc, false);
                _mode = peer.ReadBalanceMode(desc);
                _peer = peer;
            }
            catch
            {
                await peer.DisposeAsync();
                throw;
            }
        }

        // 进页最多读取一次本地 status；未知或失败禁用刷新，不视作已授权。
        public async Task ReadStatus(CancellationToken token)
        {
            if (_peer == null || !OAuth) return;
            try
            {
                var reply = await _peer.CallAsync("provider.balance.status", new(), timeout: 5000, token: token);
                Authorized = reply["authorized"]?.GetValue<bool>();
            }
            catch { Authorized = null; }
        }

        public async Task Authorize(CancellationToken token)
        {
            if (_peer == null || !OAuth) throw new InvalidOperationException();
            if (!await _gate.WaitAsync(0, token)) throw new RpcFault("busy");
            try
            {
                var reply = await _peer.CallAsync("provider.balance.authorize", new(), timeout: 120000, token: token);
                Authorized = reply["authorized"]?.GetValue<bool>() == true;
                Error = null;
            }
            finally { _gate.Release(); }
        }

        // 仅手动刷新一次；同实例授权与查询互斥，冲突 busy。
        public async Task Refresh(CancellationToken token)
        {
            if (_peer == null || _mode == null) throw new InvalidOperationException();
            if (!await _gate.WaitAsync(0, token)) throw new RpcFault("busy");
            long start = Interlocked.Read(ref _generation);
            try
            {
                var reply = await _peer.CallAsync("provider.balance.query", new(), timeout: 30000, token: token);
                if (start != Interlocked.Read(ref _generation)) return;   // 过期只丢弃
                Snapshot = reply;
                Stale = false;
                Error = null;
                Authorized = true;
            }
            catch (RpcFault fault)
            {
                if (start != Interlocked.Read(ref _generation)) return;
                if (fault.Message == "auth_failed")
                {
                    // 授权失效立即清空，不保留上次结果。
                    Snapshot = null;
                    Stale = false;
                    Authorized = false;
                    Error = "账户授权已失效，请重新连接。";
                }
                else
                {
                    // 同一授权下临时失败可保留带时间的上次结果。
                    Stale = Snapshot != null;
                    Error = fault.Message switch
                    {
                        "busy" => "操作正在进行，请稍后再试。",
                        "timeout" => "查询超时，请手动重试。",
                        "network_error" => "网络不可用，请手动重试。",
                        "cancelled" => null,
                        _ => "查询失败，请手动重试。"
                    };
                }
            }
            finally { _gate.Release(); }
        }

        public async Task Disconnect(CancellationToken token)
        {
            // 断开优先：先作废代次并取消在途，再清凭据。
            Interlocked.Increment(ref _generation);
            Snapshot = null;
            Stale = false;
            Error = null;
            if (_peer == null || !OAuth) { Authorized = false; return; }
            try
            {
                await _peer.CallAsync("provider.balance.disconnect", new(), timeout: 5000, token: token);
            }
            catch { }
            // 结果不确定时重新读取本地状态，不自动查询。
            await ReadStatus(token);
        }

        public void Invalidate()
        {
            Interlocked.Increment(ref _generation);
            Snapshot = null;
            Stale = false;
            Error = null;
        }

        public async ValueTask DisposeAsync()
        {
            Interlocked.Increment(ref _generation);
            _life.Cancel();
            if (_peer != null) await _peer.DisposeAsync();
            _peer = null;
            Snapshot = null;
            _gate.Dispose();
        }
    }
}
