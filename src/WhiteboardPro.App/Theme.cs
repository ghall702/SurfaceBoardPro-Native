using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace WhiteboardPro.App;

/// <summary>The website's whiteboard look (its Tailwind theme tokens), as native colours.</summary>
public static class Theme
{
    public static readonly Color Primary = Rgb(0x25, 0x63, 0xeb);           // hsl(221 83% 53%)
    public static readonly Color PrimarySoft = Color.FromArgb(26, 0x25, 0x63, 0xeb); // primary/10
    public static readonly Color Workspace = Rgb(0xee, 0xf1, 0xf4);         // body background
    public static readonly Color Background = Rgb(0xef, 0xf2, 0xf5);        // hsl(210 20% 95%)
    public static readonly Color Card = Colors.White;
    public static readonly Color Foreground = Rgb(0x0f, 0x17, 0x2a);        // hsl(222 47% 11%)
    public static readonly Color Muted = Rgb(0xf1, 0xf5, 0xf9);             // hsl(210 40% 96%)
    public static readonly Color MutedForeground = Rgb(0x64, 0x74, 0x8b);   // hsl(215 16% 47%)
    public static readonly Color Border = Rgb(0xe2, 0xe8, 0xf0);            // hsl(214 32% 89%)
    public static readonly Color Destructive = Rgb(0xdc, 0x26, 0x26);       // hsl(0 72% 51%)
    public static readonly Color Amber50 = Rgb(0xff, 0xfb, 0xeb), Amber100 = Rgb(0xfe, 0xf3, 0xc7), Amber900 = Rgb(0x78, 0x35, 0x0f), Amber200 = Rgb(0xfd, 0xe6, 0x8a);
    public static readonly Color Sky50 = Rgb(0xf0, 0xf9, 0xff), Sky900 = Rgb(0x0c, 0x4a, 0x6e);
    public static readonly Color Emerald500 = Rgb(0x10, 0xb9, 0x81), Emerald600 = Rgb(0x05, 0x96, 0x69), Emerald50 = Rgb(0xec, 0xfd, 0xf5), Emerald700 = Rgb(0x04, 0x78, 0x57);
    public static readonly Color Amber500 = Rgb(0xf5, 0x9e, 0x0b), Red500 = Rgb(0xef, 0x44, 0x44), Red50 = Rgb(0xfe, 0xf2, 0xf2), Red600 = Rgb(0xdc, 0x26, 0x26), Red700 = Rgb(0xb9, 0x1c, 0x1c);
    public static readonly Color Slate300 = Rgb(0xcb, 0xd5, 0xe1), Slate900 = Rgb(0x0f, 0x17, 0x2a);

    /// <summary>The website's font, bundled (Assets/Fonts, SIL Open Font License), falling back to the Windows UI font.</summary>
    public static readonly string FontFamilyName =
        $"{System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts", "Figtree.ttf")}#Figtree, Segoe UI Variable Text, Segoe UI";
    public static readonly FontFamily Font = new(FontFamilyName);
    public const string IconFont = "Segoe Fluent Icons, Segoe MDL2 Assets";
    public static readonly FontFamily Icons = new(IconFont);

    public static bool ReduceMotion { get; private set; }

    public static Color Rgb(byte r, byte g, byte b) => Color.FromArgb(255, r, g, b);
    public static SolidColorBrush Brush(Color c) => new(c);

    public static Color Parse(string hex)
    {
        if (hex.Length == 7 && hex[0] == '#' && uint.TryParse(hex.AsSpan(1), System.Globalization.NumberStyles.HexNumber, null, out var v))
            return Color.FromArgb(255, (byte)(v >> 16), (byte)(v >> 8), (byte)v);
        return Foreground;
    }

    public static void Install(ResourceDictionary resources)
    {
        try { ReduceMotion = !new Windows.UI.ViewManagement.UISettings().AnimationsEnabled; } catch { }
        resources["OverlayCornerRadius"] = new CornerRadius(16);
        resources["ControlCornerRadius"] = new CornerRadius(8);
        resources["AccentFillColorDefaultBrush"] = Brush(Primary);
        resources["SystemAccentColor"] = Primary;
        resources["ContentControlThemeFontFamily"] = Font;
    }

    public static TextBlock Text(string text, double size = 14, bool bold = false, Color? color = null, bool wrap = false) => new()
    {
        Text = text,
        FontSize = size,
        FontFamily = Font,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        Foreground = Brush(color ?? Foreground),
        TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
        TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center,
    };

    public static FontIcon Glyph(string glyph, double size = 18, Color? color = null) => new()
    {
        Glyph = glyph, FontFamily = Icons, FontSize = size, Foreground = Brush(color ?? Foreground),
    };
}

/// <summary>Segoe Fluent Icons code points used across the board (closest matches to the website's lucide icons).</summary>
public static class Glyphs
{
    public const string Pen = "", Highlighter = "", Eraser = "", Line = "", Shapes = "", Text = "";
    public const string Blinder = "", Laser = "", Lasso = "", Protractor = "", Straighten = "", Ruler = "";
    public const string SelectAll = "", Image = "", Pdf = "", Undo = "", Redo = "", Copy = "", Paste = "";
    public const string AddPage = "", Delete = "", Palette = "", Close = "", ZoomIn = "", ZoomOut = "";
    public const string Users = "", WifiOff = "", Cloud = "", Heart = "", Settings = "", Sliders = "";
    public const string Eye = "", EyeOff = "", Split = "", Game = "", Calculator = "", Lock = "", Unlock = "";
    public const string Bold = "", Italic = "", Rotate = "", Back = "", Upload = "", Edit = "", Check = "";
    public const string Rect = "", Ellipse = "", Triangle = "", Arrow = "", Fit = "", Phone = "", Key = "";
    public const string ChevronUp = "", ChevronDown = "", Dock = "", Float = "", Add = "";
}
