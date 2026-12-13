using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;

namespace WhiteboardPro.App;

/// <summary>Small builders for the code-only UI (rounded "pill" toolbars like the website's).</summary>
internal static class Ui
{
    public static Border Pill(UIElement child, double padding = 4) => new()
    {
        Child = child,
        Background = Theme.Brush(Microsoft.UI.Colors.White),
        BorderBrush = Theme.Brush(Theme.Border),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(999),
        Padding = new Thickness(padding),
        Shadow = new ThemeShadow(),
        Translation = new System.Numerics.Vector3(0, 0, 12),
    };

    public static StackPanel Row(double spacing = 2, params UIElement[] children)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Spacing = spacing, VerticalAlignment = VerticalAlignment.Center };
        foreach (var c in children) p.Children.Add(c);
        return p;
    }

    public static StackPanel Column(double spacing = 2, params UIElement[] children)
    {
        var p = new StackPanel { Orientation = Orientation.Vertical, Spacing = spacing };
        foreach (var c in children) p.Children.Add(c);
        return p;
    }

    public static Rectangle Divider(bool vertical = true) => vertical
        ? new Rectangle { Width = 1, Height = 22, Fill = Theme.Brush(Theme.Border), Margin = new Thickness(4, 0, 4, 0) }
        : new Rectangle { Height = 1, Fill = Theme.Brush(Theme.Border), Margin = new Thickness(0, 4, 0, 4) };

    /// <summary>A round icon button (h-9 w-9), highlighted when active.</summary>
    public static Button Icon(string glyph, string label, Action onClick, double size = 36, double glyphSize = 16)
    {
        var b = new Button
        {
            Content = Theme.Glyph(glyph, glyphSize),
            Width = size, Height = size, Padding = new Thickness(0),
            CornerRadius = new CornerRadius(999),
            Background = Theme.Brush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
        };
        AutomationProperties.SetName(b, label);
        ToolTipService.SetToolTip(b, label);
        b.Click += (_, _) => onClick();
        return b;
    }

    public static void SetActive(Button b, bool on)
    {
        b.Background = Theme.Brush(on ? Theme.Primary : Microsoft.UI.Colors.Transparent);
        if (b.Content is FontIcon f) f.Foreground = Theme.Brush(on ? Microsoft.UI.Colors.White : Theme.Foreground);
        if (b.Content is TextBlock t) t.Foreground = Theme.Brush(on ? Microsoft.UI.Colors.White : Theme.Foreground);
    }

    public static Button TextButton(string text, Action onClick, bool primary = false, bool danger = false)
    {
        var b = new Button
        {
            Content = new TextBlock { Text = text, FontFamily = Theme.Font, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 13 },
            CornerRadius = new CornerRadius(999), Padding = new Thickness(14, 7, 14, 7), BorderThickness = new Thickness(0),
            Background = Theme.Brush(primary ? Theme.Primary : danger ? Theme.Destructive : Microsoft.UI.Colors.Transparent),
            Foreground = Theme.Brush(primary || danger ? Microsoft.UI.Colors.White : Theme.Foreground),
        };
        b.Click += (_, _) => onClick();
        return b;
    }

    /// <summary>A round colour swatch (h-6 w-6), ringed when selected.</summary>
    public static Button Swatch(Brush fill, string label, Action onClick, double size = 24)
    {
        var dot = new Ellipse { Width = size, Height = size, Fill = fill, Stroke = Theme.Brush(Color.FromArgb(25, 0, 0, 0)), StrokeThickness = 1 };
        var b = new Button
        {
            Content = dot, Padding = new Thickness(2), Width = size + 8, Height = size + 8,
            CornerRadius = new CornerRadius(999), Background = Theme.Brush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(2), BorderBrush = Theme.Brush(Microsoft.UI.Colors.Transparent),
        };
        AutomationProperties.SetName(b, label);
        ToolTipService.SetToolTip(b, label);
        b.Click += (_, _) => onClick();
        return b;
    }

    public static void SetSelected(Button swatch, bool on) =>
        swatch.BorderBrush = Theme.Brush(on ? Theme.Primary : Microsoft.UI.Colors.Transparent);

    public static Brush PatternBrush(Core.Ink.PatternPen pen)
    {
        var g = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(1, 1) };
        for (int i = 0; i < pen.Stops.Length; i++) g.GradientStops.Add(new GradientStop { Color = Theme.Parse(pen.Stops[i]), Offset = (double)i / (pen.Stops.Length - 1) });
        return g;
    }
}
