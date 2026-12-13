using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using WhiteboardPro.Core.Calculator;

namespace WhiteboardPro.App.Calculator;

/// <summary>
/// calc-panel.tsx: the shared calculator, docked as the right quarter of the window or floating bottom-left
/// (360 wide). The whole key layout is scaled to fit; nothing scrolls.
/// </summary>
internal sealed class CalcPanel : Grid
{
    private readonly SharedCalculator _calc;
    private readonly Viewbox _fit = new() { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
    private readonly Button _dock, _min;
    private readonly Grid _layout = new();
    private bool _minimised;

    public CalcPanel(SharedCalculator calc, string title)
    {
        _calc = calc;
        _layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _layout.RowDefinitions.Add(new RowDefinition());
        var head = new Grid { Padding = new Thickness(4) };
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var name = Theme.Text(title, 14, bold: true);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        ToolTipService.SetToolTip(name, title);
        head.Children.Add(Ui.Row(8, Theme.Glyph(Glyphs.Calculator, 15, Theme.Primary), name));
        _dock = Ui.Icon(Glyphs.Split, "Split calculator · 25%", () => { _minimised = false; _calc.ToggleDock(); }, 28, 13);
        _min = Ui.Icon(Glyphs.ChevronDown, "Hide calculator", () => { _minimised = !_minimised; Rebuild(); }, 28, 13);
        var buttons = Ui.Row(0, _dock, _min, Ui.Icon(Glyphs.Close, "Close calculator", _calc.Close, 28, 13));
        Grid.SetColumn(buttons, 1);
        head.Children.Add(buttons);
        _layout.Children.Add(head);
        Grid.SetRow(_fit, 1);
        _layout.Children.Add(_fit);

        Children.Add(_layout);
        Background = Theme.Brush(Windows.UI.Color.FromArgb(242, 255, 255, 255));
        BorderBrush = Theme.Brush(Theme.Border);
        Padding = new Thickness(8);
        Shadow = new ThemeShadow();
        Translation = new System.Numerics.Vector3(0, 0, 32);
        IsTabStop = true;
        // Don't let pointer input fall through to the canvas underneath.
        PointerPressed += (_, e) => e.Handled = true;
        KeyDown += OnKey;
        CharacterReceived += OnChar;
        _calc.Changed += Rebuild;
        Unloaded += (_, _) => _calc.Changed -= Rebuild;
        Rebuild();
    }

    private void Press(string id) { _calc.Press(id); Focus(FocusState.Programmatic); }

    private void OnKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.OriginalSource is TextBox) return;
        if (CasioView.Keyboard.TryGetValue(e.Key, out var id)) { e.Handled = true; _calc.Press(id); }
    }

    private void OnChar(UIElement sender, CharacterReceivedRoutedEventArgs e)
    {
        // Typed characters follow the keyboard layout. Numpad operators arrive as keys above, so skip their echo.
        if (CasioView.FromChar(e.Character) is not { } id) return;
        if (e.Character is '+' or '-' or '*' or '/' or '.' && NumpadDown()) return;
        e.Handled = true;
        _calc.Press(id);
    }

    private static bool NumpadDown()
    {
        var src = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread;
        foreach (var k in new[] { Windows.System.VirtualKey.Add, Windows.System.VirtualKey.Subtract, Windows.System.VirtualKey.Multiply, Windows.System.VirtualKey.Divide, Windows.System.VirtualKey.Decimal })
            if (src(k).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down)) return true;
        return false;
    }

    private void Rebuild()
    {
        bool docked = _calc.Docked;
        bool expanded = !_minimised || docked;
        CornerRadius = new CornerRadius(docked ? 0 : 24);
        BorderThickness = new Thickness(docked ? 1 : 1, docked ? 0 : 1, docked ? 0 : 1, docked ? 0 : 1);
        HorizontalAlignment = docked ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
        VerticalAlignment = docked ? VerticalAlignment.Stretch : VerticalAlignment.Bottom;
        Width = docked ? double.NaN : 360;
        Margin = docked ? new Thickness(0) : new Thickness(16);
        MaxHeight = docked ? double.PositiveInfinity : 850;
        _layout.RowDefinitions[1].Height = expanded ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        Height = !docked && expanded && XamlRoot is { } r ? Math.Min(850, r.Size.Height - 32) : double.NaN;
        _min.Visibility = docked ? Visibility.Collapsed : Visibility.Visible;
        var dockLabel = docked ? "Float calculator" : "Split calculator · 25%";
        ToolTipService.SetToolTip(_dock, dockLabel);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_dock, dockLabel);
        ((FontIcon)_dock.Content).Glyph = docked ? Glyphs.Float : Glyphs.Split;
        ((FontIcon)_min.Content).Glyph = _minimised ? Glyphs.ChevronUp : Glyphs.ChevronDown;
        ToolTipService.SetToolTip(_min, _minimised ? "Show calculator" : "Hide calculator");
        _fit.Child = expanded ? CasioView.Build(_calc.State, _calc.Engine, Press) : null;
    }
}
