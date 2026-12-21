using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using static Netor.Saynextor.App.Ui;

namespace Netor.Saynextor.App;

internal enum ToastKind { Info, Success, Error }

// Bottom-right glass notifications. Non-error toasts never take the pointer, so they
// cannot block the controls underneath; errors carry a close button and optional retry.
internal sealed class ToastHost : Panel
{
    private readonly Func<bool> still;
    private readonly StackPanel list = new() { Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right };

    public ToastHost(Func<bool> still)
    {
        this.still = still;
        VerticalAlignment = VerticalAlignment.Bottom;
        HorizontalAlignment = HorizontalAlignment.Right;
        Margin = new Thickness(0, 0, 12, 30);
        Children.Add(list);
    }

    public void Show(string text, ToastKind kind, string? retryLabel = null, Action? retry = null)
    {
        var border = new Border
        {
            CornerRadius = Compact, BorderThickness = new Thickness(1), Padding = new Thickness(12, 8),
            MaxWidth = 360,
            Background = new LinearGradientBrush
            {
                StartPoint = RelativePoint.TopLeft, EndPoint = RelativePoint.BottomRight,
                GradientStops = { new GradientStop(Color.Parse("#E6242A3A"), 0), new GradientStop(Color.Parse("#E61C2230"), 1) }
            },
            BorderBrush = kind switch
            {
                ToastKind.Error => new SolidColorBrush(Color.Parse("#D9C42B36")),
                ToastKind.Success => new SolidColorBrush(Color.Parse("#9967EBBF")),
                _ => new SolidColorBrush(Color.Parse("#99BAA9FF"))
            },
            BoxShadow = BoxShadows.Parse("0 6 18 #66060812")
        };
        border.Child = BuildContent(text, kind, retryLabel, retry, () => Remove(border));
        Avalonia.Automation.AutomationProperties.SetName(border, text);
        // Errors stay clickable (close / retry); other toasts let clicks pass through.
        border.IsHitTestVisible = kind == ToastKind.Error;
        var lifetime = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(kind == ToastKind.Error ? 9000 : 3200) };
        lifetime.Tick += (_, _) => { lifetime.Stop(); Remove(border); };
        border.AttachedToVisualTree += (_, _) =>
        {
            lifetime.Start();
            if (still()) return;
            border.Opacity = 0;
            var slide = new TranslateTransform(0, 8);
            border.RenderTransform = slide;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var enter = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
            enter.Tick += (_, _) =>
            {
                double t = watch.Elapsed.TotalMilliseconds / 160;
                if (t >= 1) { enter.Stop(); border.Opacity = 1; border.RenderTransform = null; return; }
                border.Opacity = t; slide.Y = 8 * (1 - t);
            };
            enter.Start();
        };
        border.DetachedFromVisualTree += (_, _) => lifetime.Stop();
        border.PointerEntered += (_, _) => lifetime.Stop();
        border.PointerExited += (_, _) => { if (list.Children.Contains(border)) lifetime.Start(); };
        list.Children.Add(border);
        // Keep the stack short so a burst of messages cannot cover the page.
        while (list.Children.Count > 4) list.Children.RemoveAt(0);
    }

    private void Remove(Border border)
    {
        if (still() || !list.Children.Contains(border)) { list.Children.Remove(border); return; }
        var fade = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        var watch = System.Diagnostics.Stopwatch.StartNew();
        fade.Tick += (_, _) =>
        {
            double t = watch.Elapsed.TotalMilliseconds / 140;
            if (t >= 1) { fade.Stop(); list.Children.Remove(border); return; }
            border.Opacity = 1 - t;
        };
        fade.Start();
    }

    private Control BuildContent(string text, ToastKind kind, string? retryLabel, Action? retry, Action dismiss)
    {
        var icon = kind switch
        {
            ToastKind.Error => Glyph("M12 3 L22 20 H2 Z M12 9 V14 M12 17 V17.5", 16, new SolidColorBrush(Color.Parse("#FF8E96"))),
            ToastKind.Success => Glyph("M4 12l5 5L20 6", 16, new SolidColorBrush(Color.Parse("#80E2CA"))),
            _ => Glyph("M12 3a9 9 0 1 1 0 18a9 9 0 1 1 0-18M12 8v5M12 16v.5", 16, Lavender)
        };
        icon.VerticalAlignment = VerticalAlignment.Center;
        var content = Across(icon, Copy(text, 12));
        if (retry != null)
        {
            var again = new Button
            {
                Content = new TextBlock { Text = retryLabel ?? "重试", FontSize = 12, Foreground = Lavender },
                Padding = new Thickness(8, 2), MinHeight = 0, Height = 24, Background = Brushes.Transparent, BorderThickness = default
            };
            ToolTip.SetTip(again, retryLabel ?? "重试");
            Avalonia.Automation.AutomationProperties.SetName(again, retryLabel ?? "重试");
            again.Click += (_, _) => { dismiss(); retry(); };
            content.Children.Add(again);
        }
        var close = IconAction("M5 5l14 14M19 5L5 19", "关闭提示", () => dismiss());
        content.Children.Add(close);
        content.Spacing = 8;
        content.VerticalAlignment = VerticalAlignment.Center;
        return content;
    }
}
