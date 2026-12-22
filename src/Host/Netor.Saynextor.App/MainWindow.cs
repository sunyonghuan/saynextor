using Netor.Saynextor.Core;
using Netor.Saynextor.PluginRuntime;
using Avalonia;
using Avalonia.VisualTree;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using static Netor.Saynextor.App.Ui;

namespace Netor.Saynextor.App;

internal sealed partial class MainWindow : Window
{
    internal const int PageOverview = 0, PageProvider = 1, PageTools = 2, PageMcp = 3,
        PageAnimation = 4, PageUsage = 5, PageSettings = 6;
    private static readonly string[] Titles = ["概述", "语音设置", "工具插件", "MCP 设置", "动画表现", "使用统计", "设置"];
    private readonly Border[] _nav = new Border[Titles.Length];
    private readonly ScrollViewer _body = new() { Margin = new Thickness(16, 34, 16, 12) };
    private readonly TextBlock _notice = Copy("", 12, Muted);
    private VoicePose _pose;
    private readonly LocalSettings _settings = new();
    private Preferences Prefs => _settings.Value;
    private bool _still => Prefs.PauseMotion || ReducedMotion();

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    private static extern int AnimationPolicy(uint action, uint size, out int enabled, uint flags);

    private static bool ReducedMotion() => OperatingSystem.IsWindows() &&
        AnimationPolicy(0x1042, 0, out int enabled, 0) != 0 && enabled == 0;
    private PluginCatalog _catalog;

    private void Toast(string text, ToastKind kind = ToastKind.Info, string? retryLabel = null, Action? retry = null) =>
        toastHostField?.Show(text, kind, retryLabel, retry);

    private void Save()
    {
        _settings.Save();
        if (_settings.Warning is { } warning) _notice.Text = warning;
        else { _notice.Text = ""; Toast("已保存", ToastKind.Success); }
    }

    private readonly Grid _surface = new();
    private ToastHost? toastHostField;
    private static readonly RadialGradientBrush Halo = new()
    {
        Center = new RelativePoint(.72, .21, RelativeUnit.Relative),
        GradientOrigin = new RelativePoint(.72, .21, RelativeUnit.Relative),
        GradientStops = { new GradientStop(Color.Parse("#177769E8"), 0), new GradientStop(Colors.Transparent, 1) }
    };

    public MainWindow()
    {
        var bundled = Path.Combine(AppContext.BaseDirectory, "plugins");
        // Keep every portable read/write inside the launch directory, next to settings/.
        var user = Path.Combine(AppContext.BaseDirectory, "data", "plugins");
        bool isolated = Environment.GetEnvironmentVariable("SAYNEXTOR_BUNDLED_ONLY") == "1";
        _catalog = isolated ? new PluginCatalog(bundled) : new PluginCatalog(bundled, user);
        FontFamily = new FontFamily("Segoe UI, Microsoft YaHei");
        FontSize = 13;
        UseLayoutRounding = false;
        Title = "Saynextor";
        using (var image = typeof(MainWindow).Assembly.GetManifestResourceStream(
            OperatingSystem.IsWindows() ? "Assets/Saynextor.ico" : "Assets/Saynextor.png"))
            Icon = new WindowIcon(image!);
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape && _mcpDraft is not null)
            {
                e.Handled = true;
                _mcpDraft = null;
                Navigate(PageMcp);
                return;
            }
            if (e.Key != Key.Q || e.KeyModifiers != KeyModifiers.Control) return;
            e.Handled = true;
            RequestExit();
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        Width = 880;
        Height = 610;
        MinWidth = 620;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        AutomationProperties.SetName(this, "Saynextor");
        WindowDecorations = WindowDecorations.None;
        ExtendClientAreaToDecorationsHint = false;
        ExtendClientAreaTitleBarHeightHint = 0;
        TransparencyLevelHint = [WindowTransparencyLevel.AcrylicBlur, WindowTransparencyLevel.Blur, WindowTransparencyLevel.None];
        Grid settings = new();
        var menu = new StackPanel { Spacing = 5, Margin = new Thickness(6, 40, 6, 8) };
        for (int i = 0; i < Titles.Length; i++)
        {
            int page = i;
            var entry = new Button
            {
                Background = Brushes.Transparent, BorderThickness = default,
                MinHeight = 0,
                Height = 32,
                Padding = new Thickness(11, 0),
                CornerRadius = Compact,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left

            };
            AutomationProperties.SetName(entry, Titles[i]);
            entry.Click += (_, _) => Navigate(page);
            var marker = new Border
            {
                CornerRadius = Compact, BorderThickness = new Thickness(2, 0, 0, 0), IsHitTestVisible = false
            };
            marker.Background = new LinearGradientBrush
            {
                EndPoint = new RelativePoint(1, .17, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Color.Parse("#E2484169"), 0), new GradientStop(Selected.Color, 1) }
            };
            marker.BorderBrush = Lavender;
            _nav[i] = marker;
            var item = new Grid { Children = { marker, entry } };
            if (i == PageMcp) _mcpNavItem = item;
            if (page == Titles.Length - 1) settings = item;
            else menu.Children.Add(item);
        }

        settings.Margin = new Thickness(6, 0, 6, 8);
        Grid.SetRow(settings, 1);
        var rail = new Border
        {
            Background = new LinearGradientBrush
            {
                EndPoint = new RelativePoint(.78, .95, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Color.Parse("#4B3C3B55"), 0), new GradientStop(Rail.Color, .35) }
            }, BorderBrush = Rule, BorderThickness = new Thickness(0, 0, 1, 0),
            Child = new Grid { RowDefinitions = new RowDefinitions("*,Auto"), Children = { menu, settings } }
        };
        _surface.Children.Add(_body);
        _mcpOverlay = new Border
        {
            IsVisible = false,
            Background = new SolidColorBrush(Color.Parse("#A60E1119")),
            ClipToBounds = true
        };
        _surface.Children.Add(_mcpOverlay);
        // Toast layer sits above page content but below the window chrome.
        var toastHost = new ToastHost(() => _still) { IsHitTestVisible = true };
        Grid.SetRowSpan(toastHost, 2);
        toastHostField = toastHost;
        var main = Columns("150,*", rail, _surface);
        var footer = new Border
        {
            Background = StatusBar, BorderBrush = Rule, BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(12, 0, 18, 0),
            Child = Columns("Auto,*", Copy("v" + typeof(MainWindow).Assembly.GetName().Version!.ToString(3), 12, Muted), _notice)
        };
        _notice.Foreground = Lavender;
        _notice.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetRow(footer, 1);
        Background = Brushes.Transparent;
        var sheen = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, .18, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, .82, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Color.Parse("#17EEF1FA"), 0),
                new GradientStop(Color.Parse("#00EEF1FA"), .24), new GradientStop(Color.Parse("#00EEF1FA"), .54),
                new GradientStop(Color.Parse("#0AEEF1FA"), .66), new GradientStop(Color.Parse("#00EEF1FA"), .663) }
        };
        var frame = new Border { Margin = new Thickness(3), BoxShadow = BoxShadows.Parse("0 0 0 1 #340E1119, inset 0 0 8 #09CBD2E5"), CornerRadius = new CornerRadius(5),
            BorderThickness = new Thickness(1), BorderBrush = new SolidColorBrush(Color.Parse("#42EEF1FA")), IsHitTestVisible = false };
        Grid.SetRowSpan(frame, 2);
        var shell = new Grid
        {
            Background = sheen, Margin = new Thickness(1),
            RowDefinitions = new RowDefinitions("*,24"),
            Children = { main, footer, frame, toastHost }
        };
        var rim = new Border
        {
            IsHitTestVisible = false, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1),
            BorderBrush = new LinearGradientBrush
            {
                EndPoint = new RelativePoint(.35, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Color.Parse("#ADEEF1FA"), 0),
                    new GradientStop(Color.Parse("#76CBD2E5"), .55), new GradientStop(Color.Parse("#83BAA9FF"), 1) }
            }
        };
        InstallChrome(shell, frame, rim);
        Opened += (_, _) =>
        {
            if (!_still && Content is Control root) Enter(root, 180, 5, 0, .992);
        };
        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty && WindowState == WindowState.Minimized) StopTest();
        };
        _notice.PropertyChanged += (_, e) =>
        {
            if (!_still && e.Property == TextBlock.TextProperty && IsVisible) Enter(_notice, 110, 2, 0, 1);
        };
        RefreshMcpNavigation();
        BindVoice();
        Navigate(PageOverview);
    }

    private void Navigate(int page)
    {
        if (_closing) return;
        if (page == PageProvider) StartupCrash.Stage = "provider-navigation";
        else if (StartupCrash.Stage.StartsWith("provider-", StringComparison.Ordinal)) StartupCrash.Stage = "opened";
        if (page == PageMcp && !McpAvailable) page = PageTools;
        for (int i = 0; i < _nav.Length; i++)
        {
            _nav[i].IsVisible = i == page;
            var item = (Grid)_nav[i].Parent!;
            var button = (Button)item.Children[1];
            button.Opacity = i == page ? 1 : .98;
            var color = i == page ? new SolidColorBrush(Color.Parse("#D5CAFF")) : Ink;
            button.Content = Columns("28,Auto", new Border { Width = 18, HorizontalAlignment = HorizontalAlignment.Left,
                Child = Glyph(Symbols[i], 18, color) }, new TextBlock { Text = Titles[i], Foreground = color,
                    FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
        }
        StopTest();
        _wakeLabel = null;
        _testButton = null;
        _wakeHalo = null;
        _wakeWasTesting = false;
        _wakeTestDone = null;
        _rememberForm?.Invoke();
        _rememberForm = null;
        bool changed = page != _page;
        _page = page;
        if (page != PageMcp) { _mcpDraft = null; _mcpPendingDelete = []; _mcpLoaded = false; _mcpSelecting = false; _mcpSelected.Clear(); }
        _generation++;
        _meter = null;
        _surface.Background = page switch
        {
            PageOverview => Halo,
            PageUsage => new LinearGradientBrush
            {
                EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Color.Parse("#30121620"), 0), new GradientStop(Color.Parse("#73121620"), 1) }
            },
            _ => Brushes.Transparent
        };
        _body.Margin = new Thickness(16, page == PageOverview ? 0 : 34, 16, page == PageUsage ? 6 : 12);
        _notice.Text = _settings.Warning ?? (_catalog.Issues.Count == 0 ? "" : $"隔离 {_catalog.Issues.Count} 项（详见设置）");
        Control view = page switch
        {
            PageOverview => Overview(),
            PageProvider => Provider(),
            PageTools => Tools(),
            PageMcp => McpSettings(),
            PageAnimation => AnimationPage(),
            PageUsage => Usage(),
            _ => Settings()
        };
        var title = Copy(Titles[page], 16);
        title.FontWeight = FontWeight.Bold;
        Control headerAction = Copy(typeof(MainWindow).Assembly.GetName().Version!.ToString(3) + "　/　本地设置", 12, Muted);
        if (page == PageTools)
        {
            var refresh = IconAction(IconRefresh, _reloadingTools ? "正在刷新工具插件…" : "刷新工具插件",
                () => _ = ReloadToolPluginsAsync());
            refresh.IsEnabled = !_reloadingTools;
            headerAction = _reloadingTools ? Columns("Auto,Auto", Copy("刷新中…", 12, Muted), refresh) : refresh;
        }
        if (page == PageMcp) headerAction = McpHeaderActions();
        if (page == PageSettings)
        {
            var exit = new Button
            {
                Content = "完全退出　Ctrl+Q", VerticalAlignment = VerticalAlignment.Center,
                Padding = new Thickness(12, 4), CornerRadius = Compact
            };
            AutomationProperties.SetName(exit, "完全退出");
            exit.Click += (_, _) => RequestExit();
            headerAction = exit;
        }
        var header = new Border
        {
            Height = 41, BorderBrush = Rule, BorderThickness = new Thickness(0, 0, 0, 1),
            Child = Columns("*,Auto", title, headerAction)
        };
        header.Margin = new Thickness(0, 0, 0, 2);
        var content = page is PageOverview or PageUsage ? view : Stack(header, view);
        if (page == PageProvider) StartupCrash.Stage = "provider-attach";
        _body.Content = content;
        if (!_still && changed)
        {
            Enter(content, 160, 4, .25, 1);
            foreach (var ring in content.GetVisualDescendants().OfType<SoundRing>()) Enter(ring, 210, 0, .4, .97);
        }
        _body.Offset = default;
        UpdateMcpOverlay();
        if (page == PageProvider) StartupCrash.Stage = "provider-page";
    }

    // 点击/状态切换的弹性脉冲：先鼓起到 1+amplitude，再回落收稳，全程 ms 毫秒。
    // 用 sin 包络保证首尾都恰好为 1，不残留形变；控件离场即停。
    private static void Pulse(ScaleTransform zoom, int ms, double amplitude)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        bool Tick()
        {
            double u = Math.Min(1, clock.Elapsed.TotalMilliseconds / ms);
            double bump = 1 + amplitude * Math.Sin(u * Math.PI) * (1 - u * .35);
            zoom.ScaleX = zoom.ScaleY = u >= 1 ? 1 : bump;
            return u < 1;
        }
        Avalonia.Threading.DispatcherTimer.Run(Tick, TimeSpan.FromMilliseconds(16));
    }

    private static void Enter(Control view, int ms, double distance, double opacity, double scale)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var move = new TranslateTransform();
        var zoom = new ScaleTransform();
        view.RenderTransform = new TransformGroup { Children = { zoom, move } };
        bool Tick()
        {
            double remaining = Math.Pow(Math.Max(0, 1 - clock.Elapsed.TotalMilliseconds / ms), 3);
            view.Opacity = 1 - (1 - opacity) * remaining;
            move.Y = distance * remaining;
            zoom.ScaleX = zoom.ScaleY = 1 - (1 - scale) * remaining;
            return remaining > 0 && view.IsAttachedToVisualTree();
        }
        Tick();
        Avalonia.Threading.DispatcherTimer.Run(Tick, TimeSpan.FromMilliseconds(16));
    }

}
