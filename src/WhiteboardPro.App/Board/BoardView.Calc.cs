using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WhiteboardPro.App.Calculator;

namespace WhiteboardPro.App.Board;

/// <summary>The shared calculator (docked as the right quarter, or floating) and the Copilot worksheets drawer.</summary>
internal sealed partial class BoardView
{
    private CalcPanel? _calcPanel;
    private WorksheetPanel? _worksheets;

    private bool CalcOn => _s.Calc.On;

    private void ToggleCalculator() => _s.Calc.Toggle();

    /// <summary>Show, hide or re-dock the calculator. Docked, the board itself narrows to 75% like the website.</summary>
    private void OnCalcChanged()
    {
        if (_s.Calc.On && _calcPanel is null)
        {
            _calcPanel = new CalcPanel(_s.Calc, "Calculator · pupils see this");
            Children.Add(_calcPanel);
        }
        else if (!_s.Calc.On && _calcPanel is not null)
        {
            Children.Remove(_calcPanel);
            _calcPanel = null;
        }
        bool docked = _s.Calc.On && _s.Calc.Docked;
        ColumnDefinitions[1].Width = docked ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        if (_calcPanel is not null)
        {
            Grid.SetColumn(_calcPanel, docked ? 1 : 0);
            Microsoft.UI.Xaml.Controls.Canvas.SetZIndex(_calcPanel, 40);
        }
        if (_calcButton is not null) SetChipOn(_calcButton, CalcOn);
        ScrollToCurrentSoon();
    }

    /// <summary>The Copilot worksheets drawer on the right edge. With a path, uploads that PDF straight away.</summary>
    private void OpenWorksheets(string? path)
    {
        if (_worksheets is null)
        {
            _worksheets = new WorksheetPanel(this, _s);
            _worksheets.Closed += () => { Children.Remove(_worksheets); _worksheets = null; };
            Microsoft.UI.Xaml.Controls.Canvas.SetZIndex(_worksheets, 50);
            Children.Add(_worksheets);
        }
        if (path is not null) _ = _worksheets.UploadAsync(path);
    }
}
