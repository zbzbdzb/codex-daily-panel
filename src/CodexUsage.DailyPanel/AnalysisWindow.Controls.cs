using System;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using CodexUsage.Daily;

namespace CodexUsage.DailyPanel;

internal sealed partial class AnalysisWindow
{
    private bool Zh => _strings.Language == LanguagePreference.ZhCN;
    private string T(string zh, string en) => Zh ? zh : en;
    private static string Exact(long? value) => value?.ToString("N0", CultureInfo.InvariantCulture) ?? "—";
    private static string Rate(double? ratio) => ratio switch
    {
        null => "—",
        > 0 and < 0.00005 => "<0.01%",
        < 1 and >= 0.99995 => ">99.99%",
        _ => (ratio.Value * 100).ToString("0.00", CultureInfo.InvariantCulture) + "%"
    };

    private string Compact(long? value)
    {
        if (!Zh || value is null || value >= 1_000_000_000_000) return DailyFormatting.Tokens(value);
        if (value >= 100_000_000) return (value / 100_000_000d)?.ToString("0.##", _strings.Culture) + " 亿";
        if (value >= 10_000) return (value / 10_000d)?.ToString("0.##", _strings.Culture) + " 万";
        return Exact(value);
    }

    private static void Identify(DependencyObject element, string id, string? name = null)
    {
        AutomationProperties.SetAutomationId(element, id);
        if (name is not null) AutomationProperties.SetName(element, name);
    }

    private static TextBlock Text(string value, double size = 13, string color = "Text", bool strong = false,
        string? id = null, bool wrap = false)
    {
        var text = new TextBlock
        {
            Text = value,
            FontSize = size,
            FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal,
            TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        text.SetResourceReference(TextBlock.ForegroundProperty, "Panel." + color);
        if (id is not null) Identify(text, id);
        return text;
    }

    private static FrameworkElement Fit(UIElement value) => new Viewbox
    {
        Child = value,
        StretchDirection = StretchDirection.DownOnly,
        Stretch = Stretch.Uniform,
        HorizontalAlignment = HorizontalAlignment.Left
    };

    private static Button Btn(string id, object content, Action click, string? help = null, bool flat = false)
    {
        var button = new Button
        {
            Content = content,
            Cursor = System.Windows.Input.Cursors.Hand,
            FontSize = 13,
            Padding = new Thickness(11, 5, 11, 5),
            MinHeight = 32
        };
        Identify(button, id, help ?? content as string);
        if (flat)
        {
            button.BorderThickness = new Thickness(0);
            button.Background = Brushes.Transparent;
        }
        button.Click += (_, _) => click();
        if (help is not null) button.ToolTip = help;
        return button;
    }

    private static Button Choice(string id, string label, bool selected, Action action)
    {
        var button = Btn(id, label, action, flat: true);
        button.Padding = new Thickness(12, 4, 12, 4);
        button.MinHeight = 28;
        button.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
        button.SetResourceReference(ForegroundProperty, selected ? "Panel.Accent" : "Panel.Secondary");
        if (selected) button.SetResourceReference(BackgroundProperty, "Panel.AccentFill");
        return button;
    }

    private static Border Surface(UIElement child, string key = "Elevated", double radius = 12, double padding = 0)
    {
        var card = new Border { Child = child, CornerRadius = new CornerRadius(radius), Padding = new Thickness(padding) };
        card.SetResourceReference(Border.BackgroundProperty, "Panel." + key);
        return card;
    }

    private static StackPanel Row(params UIElement[] children)
    {
        var stack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var child in children) stack.Children.Add(child);
        return stack;
    }

    private static DockPanel Ends(UIElement left, UIElement right)
    {
        var row = new DockPanel();
        DockPanel.SetDock(right, Dock.Right);
        row.Children.Add(right); row.Children.Add(left);
        return row;
    }

    private static Border Dot(string color, double size = 8)
    {
        var dot = new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 7, 0)
        };
        dot.SetResourceReference(Border.BackgroundProperty, "Panel." + color);
        return dot;
    }

    private static Grid Columns(params double[] widths)
    {
        var grid = new Grid();
        foreach (var width in widths)
            grid.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = width == 0 ? GridLength.Auto :
                width < 0 ? new GridLength(-width, GridUnitType.Star) : new GridLength(width)
            });
        return grid;
    }

    private static void Put(Grid row, int column, UIElement child)
    {
        Grid.SetColumn(child, column);
        row.Children.Add(child);
    }

    private static Border Bar(double? fraction, string fill = "Cache", string rest = "Track", double height = 7)
    {
        var line = new Grid { Height = height, ClipToBounds = true };
        double share = Math.Clamp(fraction ?? 0, 0, 1);
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(share, GridUnitType.Star) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - share, GridUnitType.Star) });
        Put(line, 0, Surface(new Grid(), fill, 0));
        Put(line, 1, Surface(new Grid(), fraction.HasValue ? rest : "Track", 0));
        line.SizeChanged += (_, _) => line.Clip = new RectangleGeometry(new Rect(line.RenderSize), height / 2, height / 2);
        return new Border { Child = line, VerticalAlignment = VerticalAlignment.Center };
    }

    private static TextBox Input(string id, string name, string text = "")
    {
        var field = new TextBox
        {
            Text = text,
            Padding = new Thickness(9, 4, 9, 4),
            FontSize = 13,
            VerticalContentAlignment = VerticalAlignment.Center,
            MinHeight = 32,
            BorderThickness = new Thickness(1)
        };
        Identify(field, id, name);
        field.SetResourceReference(BackgroundProperty, "Panel.Surface");
        field.SetResourceReference(ForegroundProperty, "Panel.Text");
        field.SetResourceReference(BorderBrushProperty, "Panel.Border");
        field.SetResourceReference(TextBox.CaretBrushProperty, "Panel.Text");
        field.SetResourceReference(TextBox.SelectionBrushProperty, "Panel.Accent");
        return field;
    }
}
