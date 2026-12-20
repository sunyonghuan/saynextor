using TKCode.Arc.DesignTokens;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Arc = TKCode.Arc;
using Button = TKCode.Arc.Button;
using Token = TKCode.Arc.DesignTokens.ArcDesignTokenKind;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using static Netor.Seenextor.App.Ui;

namespace Netor.Seenextor.App;

internal static class Ui
{
    private static SolidColorBrush Paint(string hex) => new(Color.Parse(hex));
    internal static readonly SolidColorBrush CanvasColor = Paint("#171A23"), Rail = Paint("#12151E"),
        StatusBar = Paint("#1E222E"), Selected = Paint("#383251"), Lavender = Paint("#BAA9FF"),
        PanelFill = Paint("#1C202C"), Rule = Paint("#303543"), Well = Paint("#121620"),
        Ink = Paint("#EEF1FA"), Secondary = Paint("#A8B1C5"), Success = Paint("#80E2CA");

    internal const Token Muted = Token.TextSecondary;
    internal const Token Mint = Token.Success;
    internal static readonly CornerRadius Compact = new(3);

    internal const string Mic = "M9 5 A3 3 0 0 1 15 5 V12 A3 3 0 0 1 9 12 Z M5 11 V12 A7 7 0 0 0 19 12 V11 M12 19 V22";
    internal const string Stop = "M5 5 H19 V19 H5 Z";
    internal const string Next = "M8 5 L15 12 L8 19";
    internal static readonly string[] Symbols =
    [
        "M3 3 H10 V10 H3 Z M14 3 H21 V10 H14 Z M3 14 H10 V21 H3 Z M14 14 H21 V21 H14 Z",
        Mic,
        "M4 9 H20 V13 Q20 19 12 19 Q4 19 4 13 Z M8 9 V3 M16 9 V3 M12 19 V23",
        "M2 12 H6 L9 4 L14 20 L17 12 H22",
        "M3 7 H7 M11 7 H21 M7 4 V10 H11 V4 Z M3 17 H13 M17 17 H21 M13 14 V20 H17 V14 Z"
    ];

    internal static Control Glyph(string path, int size = 16)
    {
        var icon = new Viewbox
        {
            Width = size,
            Height = size,
            Child = new Avalonia.Controls.Shapes.Path
            {
                Width = 24,
                Height = 24,
                Data = StreamGeometry.Parse(path),
                StrokeThickness = 2
            }
        };
        ((Avalonia.Controls.Shapes.Path)icon.Child!).Stroke = Lavender;
        return icon;
    }

    internal static TextBlock Copy(string text, double size = 13, Token color = Token.Foreground)
    {
        var block = new TextBlock
        {
            Text = text,
            FontSize = size,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        block.Foreground = color == Mint ? Success : color == Muted ? Secondary : Ink;
        return block;
    }

    internal static StackPanel Stack(params Control[] items)
    {
        var panel = new StackPanel { Spacing = 8 };
        foreach (var item in items) panel.Children.Add(item);
        return panel;
    }

    internal static StackPanel Across(params Control[] items)
    {
        var panel = Stack(items);
        panel.Orientation = Orientation.Horizontal;
        return panel;
    }

    internal static Grid Columns(string widths, params Control[] items)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(widths) };
        for (int i = 0; i < items.Length; i++)
        {
            Grid.SetColumn(items[i], i);
            grid.Children.Add(items[i]);
        }
        return grid;
    }

    internal static Border Card(params Control[] rows)
    {
        var group = new StackPanel();
        foreach (var row in rows)
        {
            if (group.Children.Count > 0) group.Children.Add(new Border { Height = 1, Background = Rule });
            group.Children.Add(row);
        }
        return new Border
        {
            Background = PanelFill, BorderBrush = Rule, BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 1), CornerRadius = Compact, Child = group
        };
    }

    internal static Border Line(string label, Control value, Control? action = null)
    {
        if (action != null) action.Margin = new Thickness(8, 0, 0, 0);
        return new Border
        {
            MinHeight = 38, Padding = new Thickness(0, 5),
            Child = Columns("98,*,Auto", Copy(label), value, action ?? new Border())
        };
    }

    internal static Arc.Select SelectField(string label, string[] items, int index)
    {
        var box = new Arc.Select { Size = Arc.ControlSize.Small, ItemsSource = items, SelectedIndex = index };
        CompactField(box);
        AutomationProperties.SetName(box, label);
        return box;
    }

    // Keep Arc's pseudo-class bindings intact, including the lazily created menu.
    internal static void CompactField(Avalonia.Controls.Primitives.TemplatedControl field)
    {
        field.HorizontalAlignment = HorizontalAlignment.Stretch;
        field.MinWidth = 140;
        field.FontSize = 13;
        field.CornerRadius = Compact;
        field.Height = field.MinHeight = field.MaxHeight = 28;
        var theme = field.Resources;
        theme[Token.Surface] = Well.Color;
        theme[Token.SurfaceRaised] = PanelFill.Color;
        theme[Token.SurfaceMuted] = Selected.Color;
        theme[Token.Foreground] = Ink.Color;
        theme[Token.TextMuted] = Secondary.Color;
        theme[Token.Border] = Rule.Color;
        theme[Token.BorderStrong] = Lavender.Color;
        theme[Token.Accent] = Lavender.Color;
        if (field is Arc.Select)
        {
            theme[SelectTokens.Key(SelectTokenKind.OptionHeight)] = 28d;
            theme[SelectTokens.Key(SelectTokenKind.MenuCornerRadius)] = Compact;
            theme[SelectTokens.Key(SelectTokenKind.OptionCornerRadius)] = Compact;
        }
        field.TemplateApplied += (_, e) =>
        {
            if (e.NameScope.Find(field is Arc.Select ? Arc.Select.TriggerPart : "PART_Frame") is Control frame)
            {
                frame.Height = frame.MinHeight = frame.MaxHeight = 28;
                if (frame is Border border) border.CornerRadius = Compact;
            }
        };
    }

    internal static Button IconAction(string path, string label, Action click)
    {
        var button = new Button
        {
            Width = 28,
            Height = 28,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            Content = Glyph(path),
            CornerRadius = Compact,
            Size = Arc.ControlSize.Small,
            Variant = Arc.ButtonVariant.Secondary,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(button, label);
        ToolTip.SetTip(button, label);
        ToolTip.SetShowDelay(button, 400);
        button.GotFocus += (_, e) =>
        {
            if (e.NavigationMethod == NavigationMethod.Tab) ToolTip.SetIsOpen(button, true);
        };
        button.LostFocus += (_, _) => ToolTip.SetIsOpen(button, false);
        button.KeyDown += (_, e) => { if (e.Key == Key.Escape) ToolTip.SetIsOpen(button, false); };
        button.Click += (_, _) => { ToolTip.SetIsOpen(button, false); click(); };
        return button;
    }
}
