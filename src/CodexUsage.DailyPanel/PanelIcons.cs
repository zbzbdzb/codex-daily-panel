using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;

namespace CodexUsage.DailyPanel;

internal static class PanelIcons
{
    internal const string Chart = "M3,3V17H18 M7,13V9 M11,13V4 M15,13V7";
    // A common 20 DIP coordinate space keeps the actions legible at fractional scaling.
    internal const string Copy = "M7,6H15Q17,6 17,8V16Q17,18 15,18H8Q6,18 6,16V7Q6,6 7,6 M3,13V4Q3,2 5,2H12";
    internal const string Folder = "M2,15V5Q2,3.5 3.5,3.5H8L10,6H15Q17,6 17,8 M2,15L4.5,8.5H18.5L16,16.5H3.5Q2,16.5 2,15Z";
    internal const string Refresh = "M16.8,8A7,7 0 1 0 16.2,13 M12.5,8H17V3.5";
    internal const string Exit = "M10,2V10 M5.5,5A7,7 0 1 0 14.5,5";
    internal const string Close = "M5,5L15,15 M15,5L5,15";
    internal const string Pause = "M7,4.5V15.5 M13,4.5V15.5";
    internal const string Resume = "M5.5,3.5L16,10 5.5,16.5Z";
    internal const string Mark = "M5,17.5V4A1.5,1.5 0 0 1 6.5,2.5H13.5A1.5,1.5 0 0 1 15,4V17.5L10,14Z";
    internal const string Input = "M5,5L15,15 M6,15H15V6";
    internal const string Output = "M5,15L15,5 M6,5H15V14";
    internal const string Speed = "M3.5,15.5A8,8 0 1 1 16.5,15.5 M10,12L14,7.5 M9,12A1,1 0 1 1 11,12A1,1 0 1 1 9,12";
    internal const string Time = "M2.5,10A7.5,7.5 0 1 1 17.5,10A7.5,7.5 0 1 1 2.5,10 M10,5.5V10L13,12";
    internal const string Calendar = "M4,4.5H16Q17.5,4.5 17.5,6V16Q17.5,17.5 16,17.5H4Q2.5,17.5 2.5,16V6Q2.5,4.5 4,4.5Z M6,2V6 M14,2V6 M3,8.5H17";

    internal static FrameworkElement Brand()
    {
        var bars = new Path
        {
            Data = Geometry.Parse("M0,7H3.5V15H0Z M6,0H9.5V15H6Z M12,4H15.5V15H12Z"),
            Fill = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        return new Border
        {
            Child = bars, CornerRadius = new CornerRadius(7), Width = 26, Height = 26,
            Background = new SolidColorBrush(Color.FromRgb(35, 97, 205)), Margin = new Thickness(0, 0, 9, 0)
        };
    }

    internal static FrameworkElement Glyph(string geometry, double size = 18, string? color = null)
    {
        var drawing = new Path
        {
            Data = Geometry.Parse(geometry),
            StrokeThickness = geometry == Pause ? 2.7 : 1.75,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round
        };
        if (color is not null) drawing.SetResourceReference(Shape.StrokeProperty, color);
        else drawing.SetBinding(Shape.StrokeProperty, new Binding(nameof(Button.Foreground))
        {
            RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(Button), 1)
        });
        var bounds = new Canvas { Width = 20, Height = 20 };
        bounds.Children.Add(drawing);
        return new Viewbox { Width = size, Height = size, Child = bounds, IsHitTestVisible = false };
    }
}
