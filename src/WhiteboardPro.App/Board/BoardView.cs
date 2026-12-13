using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using WhiteboardPro.App.Shell;
using WhiteboardPro.Core.Board;
using WhiteboardPro.Core.Ink;

namespace WhiteboardPro.App.Board;

/// <summary>
/// The lesson screen: the canvas with the website's floating controls around it (top tool bar, left page
/// controls, bottom zoom). Further panels (students, worksheets, split, calculator…) attach here.
/// </summary>
internal sealed partial class BoardView : Grid, IDisposable
{
    public static readonly string[] Colors = ["#111827", "#2563eb", "#dc2626", "#16a34a", "#9333ea", "#ea580c", "#0d9488", "#facc15"];
    public static readonly string[] HlColors = ["#fde047", "#86efac", "#93c5fd", "#f9a8d4", "#fdba74"];

    private readonly BoardSession _s;
    private readonly Dictionary<Tool, Button> _toolButtons = new();
    private readonly List<(Button B, string Color)> _swatches = new();
    private readonly StackPanel _swatchRow = Ui.Row(0);
    private readonly Slider _width = new() { Minimum = 1, Maximum = 16, StepFrequency = 1, Width = 110, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _undo, _redo, _straighten, _protractor, _ruler, _copy, _paste;
    private readonly TextBlock _zoomText = Theme.Text("100%", 12, bold: true);
    private readonly TextBlock _pageText = Theme.Text("1 / 1", 12, bold: true);
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _relayout;

    public BoardView(BoardSession session)
    {
        _s = session;
        // Column 1 holds the docked calculator (a quarter of the window); everything else lives in column 0.
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0) });
        Children.Add(session.Canvas);
        Children.Add(session.Overlay);

        // ---- top tool bar ----
        var tools = Ui.Row(2);
        void AddTool(Tool t, string glyph, string label) { var b = Ui.Icon(glyph, label, () => SetTool(t)); _toolButtons[t] = b; tools.Children.Add(b); }
        AddTool(Tool.Pen, Glyphs.Pen, "Pen");
        AddTool(Tool.Highlighter, Glyphs.Highlighter, "Highlighter");
        AddTool(Tool.Eraser, Glyphs.Eraser, "Eraser");
        AddTool(Tool.Line, Glyphs.Line, "Straight line");
        AddTool(Tool.Shapes, Glyphs.Shapes, "Shapes");
        AddTool(Tool.Text, Glyphs.Text, "Text");
        AddTool(Tool.Blinder, Glyphs.Blinder, "Blinder (cover part of the page)");
        AddTool(Tool.Laser, Glyphs.Laser, "Laser pointer");
        AddTool(Tool.Select, Glyphs.Lasso, "Select / lasso");
        _toolButtons[Tool.Shapes].Click += (_, _) => ShowShapeMenu();
        tools.Children.Add(Ui.Divider());
        _protractor = Ui.Icon(Glyphs.Protractor, "Protractor", () => ToggleMeasure(ruler: false));
        _straighten = Ui.Icon(Glyphs.Straighten, "Hold to straighten", ToggleStraighten);
        _ruler = Ui.Icon(Glyphs.Ruler, "Ruler", () => ToggleMeasure(ruler: true));
        tools.Children.Add(_protractor);
        tools.Children.Add(_straighten);
        tools.Children.Add(_ruler);
        tools.Children.Add(Ui.Icon(Glyphs.SelectAll, "Select everything on this page", SelectAll));
        tools.Children.Add(Ui.Icon(Glyphs.Image, "Image", () => _ = PickImageAsync()));
        tools.Children.Add(Ui.Icon(Glyphs.Pdf, "PDF", () => _ = PickPdfAsync()));
        tools.Children.Add(Ui.Divider());
        _undo = Ui.Icon(Glyphs.Undo, "Undo (Ctrl+Z)", () => _s.Model.Undo());
        _redo = Ui.Icon(Glyphs.Redo, "Redo (Ctrl+Shift+Z)", () => _s.Model.Redo());
        _copy = Ui.Icon(Glyphs.Copy, "Copy (Ctrl+C)", () => CopySelected());
        _paste = Ui.Icon(Glyphs.Paste, "Paste (Ctrl+V)", () => PasteClip());
        tools.Children.Add(_undo);
        tools.Children.Add(_redo);
        tools.Children.Add(_copy);
        tools.Children.Add(_paste);
        tools.Children.Add(Ui.Divider());
        tools.Children.Add(_swatchRow);
        tools.Children.Add(Ui.Divider());
        tools.Children.Add(_width);
        _width.Value = 4;
        _width.ValueChanged += (_, e) => _s.Editor.Width = e.NewValue;
        ToolTipService.SetToolTip(_width, "Thickness");
        var top = Ui.Pill(tools);
        top.HorizontalAlignment = HorizontalAlignment.Center;
        top.VerticalAlignment = VerticalAlignment.Top;
        top.Margin = new Thickness(0, 12, 0, 0);
        Children.Add(top);

        // ---- left page controls ----
        var pages = Ui.Column(2,
            Ui.Icon(Glyphs.AddPage, "Add page", () => { _s.Model.AddPage(); ScrollToCurrentSoon(); }),
            Ui.Icon(Glyphs.Copy, "Duplicate page", () => { _s.Model.DuplicatePage(); ScrollToCurrentSoon(); }),
            Ui.Icon(Glyphs.Delete, "Delete page", () => _ = DeletePageAsync()),
            Ui.Divider(vertical: false),
            Ui.Icon(Glyphs.ChevronDown, "Next page", () => Step(+1)));
        pages.Children.Insert(0, Ui.Icon(Glyphs.ChevronUp, "Previous page", () => Step(-1)));
        _bgButton = Ui.Icon(Glyphs.Palette, "Page background", () => ShowBackgrounds(_bgButton!));
        pages.Children.Insert(4, _bgButton);
        pages.Children.Add(_pageText);
        _pageText.HorizontalAlignment = HorizontalAlignment.Center;
        var left = new Border
        {
            Child = pages, Background = Theme.Brush(Microsoft.UI.Colors.White), BorderBrush = Theme.Brush(Theme.Border), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(20), Padding = new Thickness(4, 6, 4, 8), HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0),
        };
        Children.Add(left);

        // ---- bottom zoom ----
        var zoom = Ui.Pill(Ui.Row(2,
            Ui.Icon(Glyphs.ZoomOut, "Zoom out", () => _s.Canvas.ZoomBy(1 / 1.25)),
            new Button { Content = _zoomText, Background = Theme.Brush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(999), MinWidth = 56 },
            Ui.Icon(Glyphs.ZoomIn, "Zoom in", () => _s.Canvas.ZoomBy(1.25)),
            _fitUndo = Ui.TextButton("", UnfitPages)));
        ((Button)((StackPanel)zoom.Child).Children[1]).Click += (_, _) => _s.Canvas.ZoomTo(1, _s.Canvas.ActualWidth / 2, _s.Canvas.ActualHeight / 2);
        zoom.HorizontalAlignment = HorizontalAlignment.Left;
        zoom.VerticalAlignment = VerticalAlignment.Bottom;
        zoom.Margin = new Thickness(12, 0, 0, 12);
        Children.Add(zoom);

        _relayout = DispatcherQueue.CreateTimer();
        _relayout.Interval = TimeSpan.FromMilliseconds(60);
        _relayout.IsRepeating = false;
        _relayout.Tick += (_, _) => _s.Canvas.ScrollToPage(_s.Model.CurrentPage);

        _s.Model.HistoryChanged += UpdateHistory;
        _s.Model.CurrentPageChanged += _ => UpdatePageText();
        _s.Model.PagesChanged += UpdatePageText;
        _s.Canvas.ViewChanged += () => _zoomText.Text = $"{Math.Round(_s.Canvas.Layout.Zoom * 100)}%";
        _s.Editor.ToolChanged += _ => RefreshTools();

        BuildStatus();
        _s.Calc.Changed += OnCalcChanged;
        EnableDrop();
        UpdateClipButtons();
        KeyDown += OnKey;
        SetTool(Tool.Pen);
        UpdateHistory();
        UpdatePageText();
        Ui.SetActive(_straighten, _s.Editor.Straighten);
    }

    public BoardSession Session => _s;

    private void SetTool(Tool t)
    {
        _s.Editor.Tool = t;
        if (t != Tool.Select) _s.Editor.Select([]);
        RefreshTools();
    }

    private void RefreshTools()
    {
        foreach (var (t, b) in _toolButtons) Ui.SetActive(b, t == _s.Editor.Tool);
        BuildSwatches();
    }

    private void BuildSwatches()
    {
        _swatchRow.Children.Clear();
        _swatches.Clear();
        bool hl = _s.Editor.Tool == Tool.Highlighter;
        foreach (var c in hl ? HlColors : Colors)
        {
            var b = Ui.Swatch(Theme.Brush(Theme.Parse(c)), c, () => PickColor(c, hl));
            _swatches.Add((b, c));
            _swatchRow.Children.Add(b);
        }
        if (!hl && _s.Editor.Tool is Tool.Pen)
            foreach (var pen in Patterns.Pens)
            {
                var id = "pattern:" + pen.Id;
                var b = Ui.Swatch(Ui.PatternBrush(pen), pen.Label, () => PickColor(id, false));
                _swatches.Add((b, id));
                _swatchRow.Children.Add(b);
            }
        var current = hl ? _s.Editor.HlColor : _s.Editor.Color;
        foreach (var (b, c) in _swatches) Ui.SetSelected(b, c == current);
    }

    private void PickColor(string c, bool hl)
    {
        if (hl) _s.Editor.HlColor = c; else _s.Editor.Color = c;
        if (_s.Editor.Tool == Tool.Select && _s.Editor.Selected.Count > 0)
            UpdateSelected(o => { if (o.Color is not null) o.Color = c; return o; });
        foreach (var (b, x) in _swatches) Ui.SetSelected(b, x == c);
    }

    private void ToggleStraighten()
    {
        _s.Editor.Straighten = !_s.Editor.Straighten;
        Ui.SetActive(_straighten, _s.Editor.Straighten);
        _s.SaveToolSettings();
    }

    private void UpdateHistory()
    {
        _undo.IsEnabled = _s.Model.CanUndo;
        _redo.IsEnabled = _s.Model.CanRedo;
    }

    private void UpdatePageText()
    {
        int i = _s.Model.Pages.ToList().FindIndex(p => p.Id == _s.Model.CurrentPage);
        _pageText.Text = $"{i + 1} / {_s.Model.Pages.Count}";
    }

    private void Step(int d)
    {
        var pages = _s.Model.Pages;
        int i = pages.ToList().FindIndex(p => p.Id == _s.Model.CurrentPage);
        int j = Math.Clamp(i + d, 0, pages.Count - 1);
        if (j == i) return;
        _s.Model.GoTo(pages[j].Id);
        _s.Canvas.ScrollToPage(pages[j].Id);
    }

    private void ScrollToCurrentSoon() { _relayout.Stop(); _relayout.Start(); }

    private async Task DeletePageAsync()
    {
        if (_s.Model.Pages.Count <= 1) return;
        if (!await _s.Window.ConfirmAsync("Delete page", "Delete this page and everything on it?", "Delete", danger: true)) return;
        _s.Model.DeletePage();
        ScrollToCurrentSoon();
    }

    private void OnKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.OriginalSource is TextBox or PasswordBox) return;
        bool ctrl = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        bool shift = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        bool alt = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        switch (e.Key)
        {
            case VirtualKey.Z when ctrl: if (shift) _s.Model.Redo(); else _s.Model.Undo(); e.Handled = true; break;
            case VirtualKey.Y when ctrl: _s.Model.Redo(); e.Handled = true; break;
            case VirtualKey.C when ctrl && !shift: if (CopySelected()) e.Handled = true; break;
            case VirtualKey.V when ctrl: _ = PasteAsync(); e.Handled = true; break;
            case VirtualKey.C when shift && !ctrl && !alt: _ = ConfirmClearAsync(); e.Handled = true; break;
            case VirtualKey.Delete or VirtualKey.Back when _s.Editor.Selected.Count > 0: DeleteSelected(); e.Handled = true; break;
            case VirtualKey.Escape: _s.Editor.Select([]); e.Handled = true; break;
        }
    }

    public void Dispose()
    {
        _statusTick?.Stop();
        _s.Calc.Changed -= OnCalcChanged;
        _s.StatusChanged -= UpdateStatus;
        _s.Dispose();
    }
}
