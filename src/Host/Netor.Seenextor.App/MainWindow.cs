using Netor.Seenextor.Core;
using Netor.Seenextor.PluginRuntime;
using Avalonia;
using Avalonia.VisualTree;
using Avalonia.Automation;
using Avalonia.Controls;
using Arc = TKCode.Arc;
using Button = TKCode.Arc.Button;
using Avalonia.Layout;
using Avalonia.Media;
using static Netor.Seenextor.App.Ui;

namespace Netor.Seenextor.App;

internal sealed partial class MainWindow : Arc.ArcWindow
{
    private static readonly string[] Titles = ["概述", "语音供应商", "工具插件", "动画表现", "设置"];
    private readonly Border[] _nav = new Border[Titles.Length];
    private readonly ScrollViewer _body = new() { Margin = new Thickness(16, 34, 16, 0) };
    private readonly TextBlock _notice = Copy("", 12, Muted);
    private VoicePose _pose;
    private readonly LocalSettings _settings = new();
    private Preferences Prefs => _settings.Value;
    private bool _still => Prefs.PauseMotion;
    private readonly PluginCatalog _catalog;

    private void Save()
    {
        _settings.Save();
        _notice.Text = _settings.Warning ?? "偏好已保存";
    }

    private readonly Grid _surface = new();
    private static readonly RadialGradientBrush Halo = new()
    {
        Center = new RelativePoint(.72, .12, RelativeUnit.Relative),
        GradientOrigin = new RelativePoint(.72, .12, RelativeUnit.Relative),
        GradientStops = { new GradientStop(Color.Parse("#302957"), 0), new GradientStop(CanvasColor.Color, 1) }
    };

    public MainWindow()
    {
        var bundled = Path.Combine(AppContext.BaseDirectory, "plugins");
        // User-installed plugins remain independent of portable preferences.
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        _catalog = Path.IsPathFullyQualified(local)
            ? new PluginCatalog(bundled, Path.Combine(local, "Seenextor", "plugins"))
            : new PluginCatalog(bundled);
        Title = "Seenextor";
        Width = 880;
        Height = 610;
        MinWidth = 620;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ExtendClientAreaToDecorationsHint = true;
        ExtendClientAreaTitleBarHeightHint = 34;
        TitleBar = new Arc.TitleBar
        {
            Title = string.Empty,
            Height = 34,
            MinHeight = 0,
            Background = Brushes.Transparent,
            CaptionButtons = Arc.TitleBarCaptionButtons.Drawn,
            ShowTopmostButton = true,
            BorderThickness = default
        };
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        Grid settings = new();
        var menu = new StackPanel { Spacing = 5, Margin = new Thickness(6, 40, 6, 8) };
        for (int i = 0; i < Titles.Length; i++)
        {
            int page = i;
            var entry = new Button
            {
                Content = Across(Glyph(Symbols[i], 18), Copy(Titles[i])),
                Size = Arc.ControlSize.Small,
                Variant = Arc.ButtonVariant.Ghost,
                MinHeight = 0,
                Height = 32,
                Padding = new Thickness(10, 0),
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
            marker.Background = Selected;
            marker.BorderBrush = Lavender;
            _nav[i] = marker;
            var item = new Grid { Children = { marker, entry } };
            if (page == Titles.Length - 1) settings = item;
            else menu.Children.Add(item);
        }

        settings.Margin = new Thickness(6, 0, 6, 8);
        Grid.SetRow(settings, 1);
        var rail = new Border
        {
            Background = Rail, BorderBrush = Rule, BorderThickness = new Thickness(0, 0, 1, 0),
            Child = new Grid { RowDefinitions = new RowDefinitions("*,Auto"), Children = { menu, settings } }
        };
        _surface.Children.Add(_body);
        var main = Columns("150,*", rail, _surface);
        var footer = new Border
        {
            Background = StatusBar, BorderBrush = Rule, BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(12, 0),
            Child = Columns("Auto,*", Copy("Seenextor   0.0.1     ·     本地设置", 12, Muted), _notice)
        };
        _notice.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetRow(footer, 1);
        Background = CanvasColor;
        // Reclaim the title presenter's slot for the backgrounds only.
        Content = new Grid
        {
            Margin = new Thickness(0, -34, 0, 0),
            RowDefinitions = new RowDefinitions("*,24"),
            Children = { main, footer }
        };
        Opened += (_, _) =>
        {
            if (TitleBar.GetVisualParent() is Control presenter) presenter.ZIndex = 1;
            CaptionHints();
        };
        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty && WindowState == WindowState.Minimized) StopTest();
            if (e.Property == TopmostProperty || e.Property == WindowStateProperty) CaptionHints();
        };
        BindVoice();
        Navigate(0);
    }

    private void Navigate(int page)
    {
        for (int i = 0; i < _nav.Length; i++)
            _nav[i].IsVisible = i == page;
        StopTest();
        _wakeLabel = null;
        _testButton = null;
        _page = page;
        _generation++;
        _meter = null;
        _surface.Background = page == 0 ? Halo : CanvasColor;
        _notice.Text = _settings.Warning ?? $"隔离 {_catalog.Issues.Count} 项（详见设置）";
        Control view = page switch
        {
            0 => Overview(),
            1 => Provider(),
            2 => Tools(),
            3 => AnimationPage(),
            _ => Settings()
        };
        var title = Copy(Titles[page], 16);
        title.FontWeight = FontWeight.SemiBold;
        var header = new Border
        {
            Height = 38, BorderBrush = Rule, BorderThickness = new Thickness(0, 0, 0, 1),
            Child = title
        };
        var content = page == 0 ? view : Stack(header, view);
        _body.Content = content;
        if (!_still)
        {
            content.Opacity = .25;
            content.Transitions = new Avalonia.Animation.Transitions
            {
                new Avalonia.Animation.DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(160) }
            };
            content.Opacity = 1;
        }
        _body.Offset = default;
    }

    private void CaptionHints()
    {
        if (TitleBar is null) return;
        foreach (var part in TitleBar.GetVisualDescendants().OfType<Control>())
        {
            string? tip = part.Name switch
            {
                "PART_TopmostButton" => Topmost ? "取消置顶" : "窗口置顶",
                "PART_MaximizeButton" => WindowState == WindowState.Maximized ? "还原" : "最大化",
                "PART_MinimizeButton" => "最小化",
                "PART_CloseButton" => "关闭",
                _ => null
            };
            if (tip == null) continue;
            ToolTip.SetTip(part, tip);
            ToolTip.SetShowDelay(part, 400);
            AutomationProperties.SetName(part, tip);
        }
    }
}
