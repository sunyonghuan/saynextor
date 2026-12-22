using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using static Netor.Saynextor.App.Ui;

namespace Netor.Saynextor.App;

internal static class Ui
{
    private static SolidColorBrush Paint(string hex) => new(Color.Parse(hex));
    internal static readonly SolidColorBrush CanvasColor = Paint("#171A23"), Rail = Paint("#3D12151E"),
        StatusBar = Paint("#471E222E"), Selected = Paint("#CC383251"), Lavender = Paint("#BAA9FF"),
        PanelFill = Paint("#1C202C"), Rule = Paint("#32CBD2E5"), Well = Paint("#99232838"),
        Ink = Paint("#EEF1FA"), Secondary = Paint("#CBD2E5"), Success = Paint("#81E1CD"),
        Subtle = Paint("#8790AC");

    private static readonly SolidColorBrush FieldFill = Paint("#AC121620");
    private static readonly SolidColorBrush FieldEdge = Paint("#54CBD2E5");
    private static readonly SolidColorBrush HoverEdge = Paint("#96BAA9FF");
    private static readonly SolidColorBrush HoverFill = Paint("#AD30374E");
    private static readonly SolidColorBrush ActiveFill = Paint("#B82E2948");
    private static readonly SolidColorBrush DisabledFill = Paint("#70232838");

    internal enum Token { Foreground, TextSecondary, Success }
    internal const Token Muted = Token.TextSecondary;
    internal const Token Mint = Token.Success;
    internal static readonly CornerRadius Compact = new(3);

    internal const string Mic = "M9 5 A3 3 0 0 1 15 5 V12 A3 3 0 0 1 9 12 Z M5 11 V12 A7 7 0 0 0 19 12 V11 M12 19 V22";
    // 扳手：工具数量；标签：版本号。统一 24 网格描边，随 Glyph 尺寸缩放。
    internal const string Wrench = "M14.7 6.3a1 1 0 0 0 0 1.4l1.6 1.6a1 1 0 0 0 1.4 0l3.77-3.77a6 6 0 0 1-7.94 7.94l-6.91 6.91a2.12 2.12 0 0 1-3-3l6.91-6.91a6 6 0 0 1 7.94-7.94l-3.76 3.76z";
    internal const string TagIcon = "M20.59 13.41l-7.17 7.17a2 2 0 0 1-2.83 0L2 12V2h10l8.59 8.59a2 2 0 0 1 0 2.82z M7 7h.01";
    internal const string Stop = "M5 5 H19 V19 H5 Z";
    internal const string Next = "M8 5 L15 12 L8 19";
    // 导航图标按页索引：概述、语音、工具插件、MCP、动画、统计、设置。
    internal const int SymbolAnimation = 4;
    internal const string McpIcon = "M4 12 H9 M15 12 H20 M12 4 V9 M12 15 V20 M9 9 H15 V15 H9 Z";
    internal static readonly string[] Symbols =
    [
        "M3 3 H10 V10 H3 Z M14 3 H21 V10 H14 Z M3 14 H10 V21 H3 Z M14 14 H21 V21 H14 Z",
        Mic,
        "M4 3h6v7H4zM14 4h6v6h-6zM4 14h6v6H4zM14 17h6M17 14v6",
        McpIcon,
        "M3 10v4M7 6v12M12 2v20M17 7v10M21 10v4",
        "M3 3 V21 H22 M8 16 V10 M13 16 V5 M18 16 V8",
        "M3 7h4m4 0h10M3 17h10m4 0h4M7 5h4v4H7zM13 15h4v4h-4z"
    ];

    internal static Control Glyph(string path, int size = 16, IBrush? stroke = null)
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
                StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round, StrokeThickness = size == 15 ? 1.5 : 1.8
            }
        };
        ((Avalonia.Controls.Shapes.Path)icon.Child!).Stroke = stroke ?? Ink;
        return icon;
    }

    internal static TextBlock Copy(string text, double size = 13, Token color = Token.Foreground)
    {
        var block = new TextBlock
        {
            Text = text,
            FontSize = size,
            LineHeight = size * 1.45,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        block.Foreground = color == Mint ? Success : color == Muted ? Secondary : Ink;
        return block;
    }

    internal static TextBlock Heading(string label)
    {
        var heading = Copy(label, 13, Muted);
        heading.FontWeight = FontWeight.Bold;
        heading.Margin = new Thickness(0, 4, 0, -3);
        return heading;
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
            Background = new LinearGradientBrush
            {
                EndPoint = new RelativePoint(1, .45, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Color.Parse("#69555863"), 0),
                    new GradientStop(Color.Parse("#651D212B"), .36), new GradientStop(Color.Parse("#642E3044"), 1) }
            }, BorderBrush = Paint("#54CBD2E5"), BorderThickness = new Thickness(1),
            BoxShadow = BoxShadows.Parse("inset 0 1 0 #21EEF1FA, inset 0 -1 0 #330E1119, 0 5 16 #210E1119"),
            Padding = new Thickness(10, 0), CornerRadius = Compact, Child = group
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

    internal static void ApplyFormTheme(Application app)
    {
        var resources = app.Resources;
        foreach (var control in new[] { "TextControl", "ComboBox" })
        {
            resources[control + "Background"] = FieldFill;
            resources[control + "BackgroundPointerOver"] = HoverFill;
            resources[control + "BackgroundDisabled"] = DisabledFill;
            resources[control + "Foreground"] = Ink;
            resources[control + "ForegroundFocused"] = Ink;
            resources[control + "ForegroundDisabled"] = Secondary;
            resources[control + "BorderBrush"] = FieldEdge;
            resources[control + "BorderBrushPointerOver"] = HoverEdge;
            resources[control + "BorderBrushDisabled"] = Rule;
        }
        // 开关（待机监听唤醒词）用主题淡紫，避免默认 Fluent 蓝色与整页不搭。
        resources["ToggleSwitchFillOn"] = Paint("#AC98FF");
        resources["ToggleSwitchFillOnPointerOver"] = Paint("#C7BDFF");
        resources["ToggleSwitchFillOnPressed"] = Paint("#8E79E8");
        resources["ToggleSwitchFillOnDisabled"] = DisabledFill;
        resources["ToggleSwitchStrokeOn"] = Paint("#C7BDFF");
        resources["ToggleSwitchStrokeOnPointerOver"] = Paint("#DDD4FF");
        resources["ToggleSwitchStrokeOnPressed"] = Paint("#A38FEF");
        resources["ToggleSwitchStrokeOnDisabled"] = Rule;
        resources["ToggleSwitchFillOff"] = Well;
        resources["ToggleSwitchFillOffPointerOver"] = HoverFill;
        resources["ToggleSwitchFillOffPressed"] = ActiveFill;
        resources["ToggleSwitchFillOffDisabled"] = DisabledFill;
        resources["ToggleSwitchStrokeOff"] = FieldEdge;
        resources["ToggleSwitchStrokeOffPointerOver"] = HoverEdge;
        resources["ToggleSwitchStrokeOffPressed"] = Lavender;
        resources["ToggleSwitchStrokeOffDisabled"] = Rule;
        resources["ToggleSwitchKnobFillOn"] = Paint("#19152B");
        resources["ToggleSwitchKnobFillOnPointerOver"] = Paint("#19152B");
        resources["ToggleSwitchKnobFillOnPressed"] = Paint("#19152B");
        resources["ToggleSwitchKnobFillOnDisabled"] = Secondary;
        resources["ToggleSwitchKnobFillOff"] = Secondary;
        resources["ToggleSwitchKnobFillOffPointerOver"] = Ink;
        resources["ToggleSwitchKnobFillOffPressed"] = Ink;
        resources["ToggleSwitchKnobFillOffDisabled"] = Secondary;
        resources["TextControlPlaceholderOpacity"] = 1d;
        resources["TextControlPlaceholderForeground"] = Secondary;
        resources["ComboBoxPlaceHolderForeground"] = Secondary;
        resources["ComboBoxPlaceHolderForegroundFocusedPressed"] = Secondary;
        resources["TextControlForegroundPointerOver"] = Ink;
        resources["TextControlBackgroundFocused"] = ActiveFill;
        resources["TextControlBorderBrushFocused"] = Lavender;
        resources["ComboBoxBackgroundPressed"] = ActiveFill;
        resources["ComboBoxBorderBrushPressed"] = Lavender;
        resources["ComboBoxForegroundFocusedPressed"] = Ink;
        resources["ComboBoxBackgroundUnfocused"] = Brushes.Transparent; // focus overlay
        resources["ComboBoxBackgroundBorderBrushFocused"] = Lavender;
        resources["ComboBoxDropDownGlyphForeground"] = Secondary;
        resources["ComboBoxDropDownGlyphForegroundDisabled"] = Secondary;
        resources["ComboBoxDropDownGlyphForegroundFocused"] = Lavender;
        resources["ComboBoxDropDownGlyphForegroundFocusedPressed"] = Lavender;
        foreach (var state in new[] { ":focus", ":dropdownopen" })
            app.Styles.Add(new Style(s => s.OfType<ComboBox>().Class(state).Template().OfType<Border>().Name("Background"))
            {
                Setters = { new Setter(Border.BackgroundProperty, ActiveFill), new Setter(Border.BorderBrushProperty, Lavender) }
            });

        StyleDropDown(app);
        StyleHeaders(app);
    }

    private static void StyleDropDown(Application app)
    {
        var resources = app.Resources;
        var pressed = Paint("#534776");
        resources["ComboBoxDropDownBackground"] = PanelFill;
        resources["ComboBoxDropDownBorderBrush"] = HoverEdge;
        resources["ComboBoxDropdownContentMargin"] = default(Thickness);
        resources["ComboBoxDropdownBorderPadding"] = new Thickness(0, 3);
        resources["ComboBoxItemThemePadding"] = new Thickness(10, 6);
        resources["ComboBoxItemBackground"] = Brushes.Transparent;
        resources["ComboBoxItemBackgroundPointerOver"] = Selected;
        resources["ComboBoxItemBackgroundPressed"] = pressed;
        resources["ComboBoxItemBackgroundSelected"] = Paint("#383251");
        resources["ComboBoxItemBackgroundSelectedPointerOver"] = Paint("#494166");
        resources["ComboBoxItemBackgroundSelectedPressed"] = pressed;
        resources["ComboBoxItemBackgroundSelectedDisabled"] = DisabledFill;
        resources["ComboBoxItemBackgroundDisabled"] = Brushes.Transparent;
        foreach (var state in new[] { "", "PointerOver", "Pressed", "Selected", "SelectedPointerOver", "SelectedPressed" })
            resources["ComboBoxItemForeground" + state] = Ink;
        resources["ComboBoxItemForegroundDisabled"] = Secondary;
        resources["ComboBoxItemForegroundSelectedDisabled"] = Secondary;
        app.Styles.Add(new Style(s => s.OfType<ComboBoxItem>())
        {
            Setters =
            {
                new Setter(Layoutable.MinHeightProperty, 34d),
                new Setter(Layoutable.HorizontalAlignmentProperty, HorizontalAlignment.Stretch),
                new Setter(ContentControl.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch),
                new Setter(ContentControl.VerticalContentAlignmentProperty, VerticalAlignment.Center)
            }
        });
    }

    private static void StyleHeaders(Application app)
    {
        var resources = app.Resources;
        resources["ExpanderHeaderBackground"] = Well;
        resources["ExpanderHeaderBackgroundPointerOver"] = HoverFill;
        resources["ExpanderHeaderBackgroundPressed"] = Selected;
        resources["ExpanderHeaderBackgroundDisabled"] = DisabledFill;
        resources["ExpanderHeaderBorderBrush"] = FieldEdge;
        resources["ExpanderHeaderBorderBrushPointerOver"] = HoverEdge;
        resources["ExpanderHeaderBorderBrushPressed"] = Lavender;
        resources["ExpanderHeaderBorderBrushDisabled"] = Rule;
        foreach (var state in new[] { "", "PointerOver", "Pressed", "Disabled" })
        {
            resources["ExpanderChevronBackground" + state] = Brushes.Transparent;
            resources["ExpanderChevronBorderBrush" + state] = Brushes.Transparent;
            resources["ExpanderChevronForeground" + state] = state == "Disabled" ? Secondary : Lavender;
        }
        app.Styles.Add(new Style(s => s.OfType<Expander>().Class(":expanded").Template().OfType<ToggleButton>().Name("ExpanderHeader"))
        {
            Setters = { new Setter(TemplatedControl.BackgroundProperty, ActiveFill) }
        });
        app.Styles.Add(new Style(s => s.OfType<Expander>().Template().OfType<ToggleButton>().Name("ExpanderHeader")
            .Class(":focus").Template().OfType<Border>().Name("ToggleButtonBackground"))
        {
            Setters = { new Setter(Border.BorderBrushProperty, Lavender) }
        });
    }

    internal static ComboBox SelectField(string label, string[] items, int index)
    {
        var box = new ComboBox { ItemsSource = items, SelectedIndex = index };
        CompactField(box);
        AutomationProperties.SetName(box, label);
        return box;
    }

    internal static void CompactField(TemplatedControl field)
    {
        field.HorizontalAlignment = HorizontalAlignment.Stretch;
        field.MinWidth = 140;
        field.FontSize = 13;
        field.CornerRadius = Compact;
        bool multiline = field is TextBox { AcceptsReturn: true };
        // 多行输入（系统提示词等）固定为既定高度 64，内容超出后内部滚动，不再随文本撑高。
        if (multiline)
        {
            field.Height = field.MinHeight = 64;
            ScrollViewer.SetVerticalScrollBarVisibility(field, ScrollBarVisibility.Auto);
            ScrollViewer.SetHorizontalScrollBarVisibility(field, ScrollBarVisibility.Disabled);
        }
        else field.Height = field.MinHeight = 28;
        field.UseLayoutRounding = false;
        field.Padding = new Thickness(7, multiline ? 4 : 0);
        if (field is TextBox text)
        {
            text.VerticalContentAlignment = multiline ? VerticalAlignment.Top : VerticalAlignment.Center;
            text.CaretBrush = Lavender;
            text.SelectionBrush = Selected;
        }
        else if (field is ComboBox combo)
        {
            combo.VerticalContentAlignment = VerticalAlignment.Center;
            combo.MaxDropDownHeight = 224;
            ScrollViewer.SetHorizontalScrollBarVisibility(combo, ScrollBarVisibility.Disabled);
            combo.ItemTemplate = new FuncDataTemplate<string>((value, _) => new TextBlock
            {
                Text = value, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center
            });
            combo.SelectionBoxItemTemplate = new FuncDataTemplate<string>((value, _) => new TextBlock
            {
                Text = value, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center
            });
            // Fluent sizes the popup host, but its content can still shrink to the longest label.
            combo.TemplateApplied += (_, args) =>
            {
                var width = combo.GetObservable(Visual.BoundsProperty, bounds => bounds.Width);
                args.NameScope.Get<Popup>("PART_Popup").Bind(Layoutable.WidthProperty, width);
                args.NameScope.Get<Border>("PopupBorder").Bind(Layoutable.WidthProperty, width);
            };
        }
    }

    internal static Button IconAction(string path, string label, Action? click = null)
    {
        var button = new Button
        {
            Background = Well, BorderBrush = Paint("#54CBD2E5"), BorderThickness = new Thickness(1),
            Width = 28,
            Height = 28,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            Content = Glyph(path),
            CornerRadius = Compact,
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
        button.Click += (_, _) => { ToolTip.SetIsOpen(button, false); click?.Invoke(); };
        return button;
    }
}
