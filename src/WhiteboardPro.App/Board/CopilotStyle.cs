using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.UI;

namespace WhiteboardPro.App.Board;

/// <summary>
/// The website's .copilot-glow look: the rainbow gradient (110°: #48cba3 → #248af8 → #bd30dc) with white text.
/// The Copilot mark is Assets/copilot-logo.png when present; otherwise a plain sparkle stands in.
/// </summary>
internal static class CopilotStyle
{
    public static Brush Glow() => new LinearGradientBrush
    {
        StartPoint = new Windows.Foundation.Point(0, 0.32), EndPoint = new Windows.Foundation.Point(1, 0.68),
        GradientStops =
        {
            new GradientStop { Color = Color.FromArgb(255, 0x48, 0xcb, 0xa3), Offset = 0 },
            new GradientStop { Color = Color.FromArgb(255, 0x24, 0x8a, 0xf8), Offset = 0.48 },
            new GradientStop { Color = Color.FromArgb(255, 0xbd, 0x30, 0xdc), Offset = 1 },
        },
    };

    public static FrameworkElement Logo(double size)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Assets", "copilot-logo.png");
        if (File.Exists(path)) return new Image { Source = new BitmapImage(new Uri(path)), Width = size, Height = size };
        return Theme.Glyph("", size * 0.9, Theme.Primary); // stand-in sparkle
    }

    /// <summary>Restyles a button as the glowing Copilot button (logo in a white circle, white bold text).</summary>
    public static void Apply(Button b)
    {
        var text = b.Content is TextBlock t ? t.Text : b.Content?.ToString() ?? "";
        var dot = new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(12), Background = Theme.Brush(Microsoft.UI.Colors.White), Child = Logo(16) };
        b.Content = Ui.Row(8, dot, Theme.Text(text, 14, bold: true, color: Microsoft.UI.Colors.White));
        b.Background = Glow();
        b.BorderThickness = new Thickness(0);
        b.CornerRadius = new CornerRadius(999);
        b.HorizontalContentAlignment = HorizontalAlignment.Center;
    }

    /// <summary>The white "Worksheets" chip with the Copilot mark (top-right of the board).</summary>
    public static Button Chip(string text, Action onClick)
    {
        var b = new Button
        {
            Content = Ui.Row(6, Logo(16), Theme.Text(text, 12, bold: true)),
            CornerRadius = new CornerRadius(999), Padding = new Thickness(12, 6, 12, 6),
            Background = Theme.Brush(Microsoft.UI.Colors.White), BorderBrush = Theme.Brush(Theme.Border), BorderThickness = new Thickness(1),
        };
        ToolTipService.SetToolTip(b, "Copilot worksheets");
        b.Click += (_, _) => onClick();
        return b;
    }
}
