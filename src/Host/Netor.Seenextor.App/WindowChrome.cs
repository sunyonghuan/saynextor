using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using static Netor.Seenextor.App.Ui;

namespace Netor.Seenextor.App;

internal sealed partial class MainWindow
{
    private void InstallChrome(Grid shell, Border frame, Border rim)
    {
        void Maximize() => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        Button SystemButton(string path, string name, Action action, bool close = false)
        {
            var button = IconAction(path, name, action);
            button.Content = Glyph(path, 15);
            button.Width = 44;
            button.Height = 34;
            button.CornerRadius = default;
            button.BorderThickness = default;
            button.Background = Brushes.Transparent;
            button.Resources["ButtonBackgroundPointerOver"] = new SolidColorBrush(Color.Parse(close ? "#C42B36" : "#19FFFFFF"));
            return button;
        }
        var drag = new Border { Background = Brushes.Transparent };
        drag.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(drag).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            if (e.ClickCount == 2) Maximize();
            else BeginMoveDrag(e);
        };
        const string square = "M4 4h16v16H4z";
        var maximize = SystemButton(square, "最大化", Maximize);
        var bar = Columns("*,44,44,44", drag,
            SystemButton("M4 12h16", "最小化", () => WindowState = WindowState.Minimized), maximize,
            SystemButton("M5 5l14 14M19 5L5 19", "关闭", Close, true));
        bar.VerticalAlignment = VerticalAlignment.Top;
        shell.Children.Add(bar);
        var root = new Border { ClipToBounds = true, Child = new Grid { Children = { shell, rim } } };
        var grips = new Panel();
        void Grip(WindowEdge edge, StandardCursorType cursor, HorizontalAlignment x, VerticalAlignment y)
        {
            var grip = new Border
            {
                Background = Brushes.Transparent, Cursor = new Cursor(cursor),
                HorizontalAlignment = x, VerticalAlignment = y,
                Width = x == HorizontalAlignment.Stretch ? double.NaN : 4,
                Height = y == VerticalAlignment.Stretch ? double.NaN : 4
            };
            grip.PointerPressed += (_, e) =>
            {
                if (e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed) BeginResizeDrag(edge, e);
            };
            grips.Children.Add(grip);
        }
        Grip(WindowEdge.North, StandardCursorType.SizeNorthSouth, HorizontalAlignment.Stretch, VerticalAlignment.Top);
        Grip(WindowEdge.South, StandardCursorType.SizeNorthSouth, HorizontalAlignment.Stretch, VerticalAlignment.Bottom);
        Grip(WindowEdge.West, StandardCursorType.SizeWestEast, HorizontalAlignment.Left, VerticalAlignment.Stretch);
        Grip(WindowEdge.East, StandardCursorType.SizeWestEast, HorizontalAlignment.Right, VerticalAlignment.Stretch);
        Grip(WindowEdge.NorthWest, StandardCursorType.TopLeftCorner, HorizontalAlignment.Left, VerticalAlignment.Top);
        Grip(WindowEdge.NorthEast, StandardCursorType.TopRightCorner, HorizontalAlignment.Right, VerticalAlignment.Top);
        Grip(WindowEdge.SouthWest, StandardCursorType.BottomLeftCorner, HorizontalAlignment.Left, VerticalAlignment.Bottom);
        Grip(WindowEdge.SouthEast, StandardCursorType.BottomRightCorner, HorizontalAlignment.Right, VerticalAlignment.Bottom);
        Content = new Panel { Children = { root, grips } };
        void Sync()
        {
            bool full = WindowState == WindowState.Maximized;
            frame.IsVisible = rim.IsVisible = grips.IsVisible = !full;
            shell.Margin = new Thickness(full ? 0 : 1);
            root.CornerRadius = new CornerRadius(full ? 0 : 8);
            maximize.Content = Glyph(full ? "M4 8h12v12H4zM8 8V4h12v12h-4" : square, 15);
            AutomationProperties.SetName(maximize, full ? "还原" : "最大化");
            ToolTip.SetTip(maximize, full ? "还原" : "最大化");
            root.Background = ActualTransparencyLevel == WindowTransparencyLevel.None ? CanvasColor :
                new SolidColorBrush(Color.Parse("#6A18181E"));
        }
        Sync();
        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty || e.Property == ActualTransparencyLevelProperty) Sync();
        };
    }
}
