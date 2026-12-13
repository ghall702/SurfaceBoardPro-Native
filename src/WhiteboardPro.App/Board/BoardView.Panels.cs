using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using WhiteboardPro.App.Shell;
using WhiteboardPro.Core.Board;
using WhiteboardPro.Core.Ink;
using WhiteboardPro.Core.Realtime;
using WhiteboardPro.Core.Sync;

using Page = WhiteboardPro.Core.Board.Page;
using Geometry = WhiteboardPro.Core.Board.Geometry;

namespace WhiteboardPro.App.Board;

/// <summary>Everything around the canvas on the right and bottom of the web board.</summary>
internal sealed partial class BoardView
{
    public static readonly string[] PageColors = ["#ffffff", "#fffdf5", "#f4fbf8", "#f5f8ff", "#fff7f2", "#f8f5ff"];

    private readonly StackPanel _netBar = Ui.Row(12);
    private readonly StackPanel _joinStack = new() { Spacing = 8, Width = 320 };
    private readonly Border _partsPanel = new() { Visibility = Visibility.Collapsed, Width = 384, MaxHeight = 640 };
    private readonly StackPanel _partsList = new() { Spacing = 0 };
    private readonly TextBlock _partsTitle = Theme.Text("Participants (0)", 15, bold: true);
    private readonly TextBlock _partsCount = Theme.Text("0", 14, bold: true);
    private readonly Border _selBar = new() { Visibility = Visibility.Collapsed };
    private readonly StackPanel _badges = new() { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly StackPanel _cards = new() { Spacing = 8, Width = 288, HorizontalAlignment = HorizontalAlignment.Right };
    private Button _eyes = null!, _split = null!, _calcButton = null!, _fitUndo;
    private readonly TextBlock _splitLeftLabel = Theme.Text("", 12, bold: true, color: Theme.MutedForeground);
    private readonly TextBlock _splitRightLabel = Theme.Text("Current page", 12, bold: true, color: Theme.MutedForeground);
    private readonly Border _hangmanHost = new() { Visibility = Visibility.Collapsed };
    private readonly HashSet<string> _dismissedFit = new(), _dismissedPortrait = new();
    private (string Pid, double Aspect, double W, double H)? _fit;
    private Button? _bgButton;

    private static Button Chip(string glyph, string text, Action onClick)
    {
        var b = new Button
        {
            Content = Ui.Row(6, Theme.Glyph(glyph, 13), Theme.Text(text, 12, bold: true)),
            CornerRadius = new CornerRadius(999), Padding = new Thickness(12, 6, 12, 6),
            Background = Theme.Brush(Microsoft.UI.Colors.White), BorderBrush = Theme.Brush(Theme.Border), BorderThickness = new Thickness(1),
        };
        b.Click += (_, _) => onClick();
        return b;
    }

    private static void SetChipOn(Button b, bool on)
    {
        b.Background = Theme.Brush(on ? Theme.Primary : Microsoft.UI.Colors.White);
        b.Foreground = Theme.Brush(on ? Microsoft.UI.Colors.White : Theme.Foreground);
        if (b.Content is StackPanel sp) foreach (var c in sp.Children)
        {
            if (c is TextBlock t) t.Foreground = b.Foreground;
            if (c is FontIcon f) f.Foreground = b.Foreground;
        }
    }

    private static Border Card(UIElement child, Color? bg = null, Color? border = null) => new()
    {
        Child = child, Background = Theme.Brush(bg ?? Microsoft.UI.Colors.White), BorderBrush = Theme.Brush(border ?? Theme.Border),
        BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(16), Padding = new Thickness(16),
        Shadow = new ThemeShadow(), Translation = new System.Numerics.Vector3(0, 0, 16),
    };

    private void BuildPanels(StackPanel rightRow)
    {
        // ---- right of the status pills ----
        rightRow.Children.Add(CopilotStyle.Chip("Worksheets", () => OpenWorksheets(null)));
        var toolsChip = Chip(Glyphs.Sliders, "Student tools", () => { });
        toolsChip.Click += (_, _) => ShowStudentTools(toolsChip);
        rightRow.Children.Add(toolsChip);
        _calcButton = Chip(Glyphs.Calculator, "Calculator", ToggleCalculator);
        rightRow.Children.Add(_calcButton);
        _eyes = Chip(Glyphs.Eye, "Eyes on me", () => _s.Controls.ToggleEyesOnMe());
        rightRow.Children.Add(_eyes);
        _split = Chip(Glyphs.Split, "Split", () => { });
        _split.Click += (_, _) => ShowSplitPicker(_split);
        rightRow.Children.Add(_split);
        rightRow.Children.Add(Ui.Icon(Glyphs.Settings, "Settings", () => _ = SettingsDialog.ShowAsync(_s.Window, _s)));

        var under = Ui.Column(8, _badges, _cards);
        under.HorizontalAlignment = HorizontalAlignment.Right;
        under.VerticalAlignment = VerticalAlignment.Top;
        under.Margin = new Thickness(0, 120, 16, 0);
        Children.Add(under);

        // ---- bottom right: participants + end ----
        var partsButton = new Button
        {
            Content = Ui.Row(8, Theme.Glyph(Glyphs.Users, 15), _partsCount), CornerRadius = new CornerRadius(999), Padding = new Thickness(16, 10, 16, 10),
            Background = Theme.Brush(Microsoft.UI.Colors.White), BorderBrush = Theme.Brush(Theme.Border), BorderThickness = new Thickness(1),
        };
        partsButton.Click += (_, _) => { _partsPanel.Visibility = _partsPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible; RebuildParticipants(); };
        var end = new Button
        {
            Content = Theme.Text("End session", 14, bold: true, color: Theme.Red600), CornerRadius = new CornerRadius(999), Padding = new Thickness(16, 10, 16, 10),
            Background = Theme.Brush(Microsoft.UI.Colors.White), BorderBrush = Theme.Brush(Theme.Rgb(0xfe, 0xca, 0xca)), BorderThickness = new Thickness(1),
        };
        end.Click += (_, _) => _ = EndSessionAsync();
        var br = Ui.Row(8, partsButton, end);
        br.HorizontalAlignment = HorizontalAlignment.Right;
        br.VerticalAlignment = VerticalAlignment.Bottom;
        br.Margin = new Thickness(0, 0, 16, 16);
        Children.Add(br);

        // ---- join requests and the participants panel (above the buttons) ----
        _joinStack.HorizontalAlignment = HorizontalAlignment.Right;
        _joinStack.VerticalAlignment = VerticalAlignment.Bottom;
        _joinStack.Margin = new Thickness(0, 0, 16, 80);
        Children.Add(_joinStack);
        var close = Ui.Icon(Glyphs.Close, "Close", () => _partsPanel.Visibility = Visibility.Collapsed, 28, 12);
        var head = new Grid();
        head.Children.Add(_partsTitle);
        close.HorizontalAlignment = HorizontalAlignment.Right;
        head.Children.Add(close);
        var lockAll = Ui.TextButton("Lock all students", () => _s.Controls.LockAll(true));
        var enableAll = Ui.TextButton("Enable all students", () => _s.Controls.LockAll(false));
        foreach (var b in new[] { lockAll, enableAll }) { b.BorderThickness = new Thickness(1); b.BorderBrush = Theme.Brush(Theme.Border); }
        var all = new Grid { ColumnSpacing = 8 };
        all.ColumnDefinitions.Add(new ColumnDefinition());
        all.ColumnDefinitions.Add(new ColumnDefinition());
        lockAll.HorizontalAlignment = enableAll.HorizontalAlignment = HorizontalAlignment.Stretch;
        Grid.SetColumn(enableAll, 1);
        all.Children.Add(lockAll);
        all.Children.Add(enableAll);
        _lockAllButton = lockAll;
        var inner = Ui.Column(12, head, all, new ScrollViewer { Content = _partsList, MaxHeight = 520 });
        var card = Card(inner);
        _partsPanel.Child = card;
        _partsPanel.HorizontalAlignment = HorizontalAlignment.Right;
        _partsPanel.VerticalAlignment = VerticalAlignment.Bottom;
        _partsPanel.Margin = new Thickness(0, 0, 16, 80);
        Children.Add(_partsPanel);

        // ---- bottom centre: selection bar and the net bar ----
        _selBar.HorizontalAlignment = HorizontalAlignment.Center;
        _selBar.VerticalAlignment = VerticalAlignment.Bottom;
        _selBar.Margin = new Thickness(0, 0, 0, 80);
        Children.Add(_selBar);
        var net = new Border
        {
            Child = _netBar, Background = Theme.Brush(Color.FromArgb(230, 255, 255, 255)), CornerRadius = new CornerRadius(999), Height = 22,
            Padding = new Thickness(12, 0, 12, 0), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 8), IsHitTestVisible = false,
        };
        Children.Add(net);

        // ---- split view labels and the hangman board ----
        _splitLeftLabel.HorizontalAlignment = _splitRightLabel.HorizontalAlignment = HorizontalAlignment.Center;
        var labels = new Grid { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, BoardLayout.SplitTop, 0, 0), IsHitTestVisible = false };
        labels.ColumnDefinitions.Add(new ColumnDefinition());
        labels.ColumnDefinitions.Add(new ColumnDefinition());
        labels.Children.Add(_splitLeftLabel);
        Grid.SetColumn(_splitRightLabel, 1);
        labels.Children.Add(_splitRightLabel);
        _splitLabels = labels;
        Children.Add(labels);
        _hangmanHost.HorizontalAlignment = HorizontalAlignment.Left;
        _hangmanHost.VerticalAlignment = VerticalAlignment.Top;
        Children.Add(_hangmanHost);

        _fitUndo.Visibility = Visibility.Collapsed;
        _fitUndo.Background = Theme.Brush(Theme.PrimarySoft);
        _fitUndo.Foreground = Theme.Brush(Theme.Primary);

        _s.Classroom.ParticipantsChanged += RefreshPanels;
        _s.Controls.Changed += RefreshPanels;
        _s.Editor.SelectionChanged += () => { RebuildSelectionBar(); UpdateClipButtons(); };
        _s.Model.Changed += _ => { if (_s.Editor.Selected.Count > 0) RebuildSelectionBar(); };
        _s.Model.CurrentPageChanged += _ => RefreshPanels();
        _s.Model.PagesChanged += RefreshPanels;
        _s.Canvas.ContextMenuRequested += OnContextMenu;
        _s.Canvas.ViewChanged += PlaceHangman;
        SizeChanged += (_, _) => PlaceHangman();
        RefreshPanels();
        RebuildSelectionBar();
    }

    private Button? _lockAllButton;
    private Grid? _splitLabels;

    /// <summary>Called on a 1 s tick (with the status pills) and whenever pupils change.</summary>
    private void RefreshPanels()
    {
        var accepted = _s.Classroom.Accepted.ToList();
        _partsCount.Text = accepted.Count.ToString();
        _partsTitle.Text = $"Participants ({accepted.Count})";
        SetChipOn(_eyes, _s.Controls.EyesOnMe);
        if (_eyes.Content is StackPanel ep && ep.Children[0] is FontIcon ei) ei.Glyph = _s.Controls.EyesOnMe ? Glyphs.EyeOff : Glyphs.Eye;
        SetChipOn(_split, _s.Controls.SplitOn);
        SetChipOn(_calcButton, CalcOn);
        if (_lockAllButton is not null)
        {
            _lockAllButton.Background = Theme.Brush(_s.Controls.AllLocked ? Theme.Red50 : Microsoft.UI.Colors.Transparent);
            _lockAllButton.Foreground = Theme.Brush(_s.Controls.AllLocked ? Theme.Red700 : Theme.Foreground);
        }
        RebuildJoinRequests();
        if (_partsPanel.Visibility == Visibility.Visible) RebuildParticipants();
        RebuildBadgesAndCards(accepted);
        RebuildNetBar(accepted);
        ApplySplitLayout();
    }

    // ---- join requests ----

    private string _joinKey = "";

    private void RebuildJoinRequests()
    {
        var pending = _s.Classroom.Participants.Where(p => p.Status == "pending").ToList();
        var key = string.Join("|", pending.Select(p => $"{p.Id}:{p.Name}:{p.Mbps}:{p.RttMs}"));
        if (key == _joinKey) return;
        _joinKey = key;
        _joinStack.Children.Clear();
        foreach (var p in pending)
        {
            var detail = p.Device + (p.Mbps is { } m ? $" · {m} Mbps" : "") + (p.RttMs is { } r ? $" · {r} ms" : "");
            var accept = Ui.TextButton("Accept", () => _s.Controls.Accept(p.Id), primary: true);
            var decline = Ui.TextButton("Decline", () => _s.Controls.Decline(p.Id));
            decline.BorderThickness = new Thickness(1); decline.BorderBrush = Theme.Brush(Theme.Border);
            var buttons = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 12, 0, 0) };
            buttons.ColumnDefinitions.Add(new ColumnDefinition());
            buttons.ColumnDefinitions.Add(new ColumnDefinition());
            accept.HorizontalAlignment = decline.HorizontalAlignment = HorizontalAlignment.Stretch;
            Grid.SetColumn(decline, 1);
            buttons.Children.Add(accept);
            buttons.Children.Add(decline);
            _joinStack.Children.Add(Card(Ui.Column(2,
                Theme.Text(p.Name is { Length: > 0 } n ? $"{n} is trying to join the whiteboard." : "Someone is trying to join the whiteboard.", 14, bold: true, wrap: true),
                Theme.Text(detail, 12, color: Theme.MutedForeground),
                buttons)));
        }
        _joinStack.Visibility = _partsPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
    }

    // ---- participants panel ----

    private void RebuildParticipants()
    {
        _joinStack.Visibility = _partsPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        _partsList.Children.Clear();
        var accepted = _s.Classroom.Accepted.ToList();
        if (accepted.Count == 0) { _partsList.Children.Add(Theme.Text("No students connected yet.", 13, color: Theme.MutedForeground)); return; }
        for (int i = 0; i < accepted.Count; i++)
        {
            var p = accepted[i];
            var q = StatusText.Pupil(p.LocalRtt, DateTime.UtcNow);
            var head = new Grid();
            head.Children.Add(Theme.Text($"{(string.IsNullOrWhiteSpace(p.Name) ? $"Student {i + 1}" : p.Name)} · {p.Device} · {(p.Portrait ? "Portrait" : "Landscape")}", 13, bold: true));
            var ql = Ui.Row(6, new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 8, Height = 8, Fill = Theme.Brush(Dot(q)) }, Theme.Text(q.ToString(), 12));
            ql.HorizontalAlignment = HorizontalAlignment.Right;
            head.Children.Add(ql);

            var colours = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 28, ItemHeight = 28, Margin = new Thickness(0, 8, 0, 0) };
            foreach (var c in Colors)
            {
                var sw = Ui.Swatch(Theme.Brush(Theme.Parse(c)), $"Student colour {c}", () => _s.Controls.Patch(p.Id, new() { ["color"] = c }));
                Ui.SetSelected(sw, p.Color == c);
                colours.Children.Add(sw);
            }
            foreach (var pen in Patterns.Pens)
            {
                var id = "pattern:" + pen.Id;
                var sw = Ui.Swatch(Ui.PatternBrush(pen), $"Student {pen.Label}", () => _s.Controls.Patch(p.Id, new() { ["color"] = id }));
                Ui.SetSelected(sw, p.Color == id);
                colours.Children.Add(sw);
            }

            var width = new Slider { Minimum = 1, Maximum = 16, StepFrequency = 1, Value = p.Width, Width = 220 };
            var wv = Theme.Text(p.Width.ToString("0"), 12);
            width.ValueChanged += (_, e) => wv.Text = e.NewValue.ToString("0");
            width.PointerCaptureLost += (_, _) => { if (Math.Abs(width.Value - p.Width) > 0.01) _s.Controls.Patch(p.Id, new() { ["width"] = width.Value }); };
            width.KeyUp += (_, _) => { if (Math.Abs(width.Value - p.Width) > 0.01) _s.Controls.Patch(p.Id, new() { ["width"] = width.Value }); };
            var widthRow = Ui.Row(8, Theme.Text("Thickness", 12), width, wv);

            var toggles = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
            if (_s.Controls.PupilTools.TryGetValue(p.Id, out var st))
            {
                if (st.Lasso) toggles.Children.Add(Badge("Using lasso"));
                if (st.Protractor is not null) toggles.Children.Add(Badge("Using protractor"));
                if (st.Ruler is not null) toggles.Children.Add(Badge("Using ruler"));
            }
            toggles.Children.Add(Toggle(p.CanDraw ? "Drawing on" : "Drawing off", p.CanDraw ? Theme.Emerald50 : Theme.Red50, p.CanDraw ? Theme.Emerald700 : Theme.Red700,
                () => _s.Controls.Patch(p.Id, new() { ["canDraw"] = !p.CanDraw })));
            toggles.Children.Add(Toggle(p.CanErase ? "Eraser allowed" : "Eraser off", p.CanErase ? Theme.Emerald50 : Theme.Muted, p.CanErase ? Theme.Emerald700 : Theme.Foreground,
                () => _s.Controls.Patch(p.Id, new() { ["canErase"] = !p.CanErase })));
            toggles.Children.Add(Toggle("Remove", Microsoft.UI.Colors.White, Theme.Red600, async () =>
            {
                if (await _s.Window.ConfirmAsync("Remove student", "Remove this student?", "Remove", danger: true)) _s.Controls.Remove(p.Id);
            }));

            _partsList.Children.Add(new Border
            {
                BorderBrush = Theme.Brush(Theme.Border), BorderThickness = new Thickness(0, i == 0 ? 0 : 1, 0, 0), Padding = new Thickness(0, 12, 0, 12),
                Child = Ui.Column(4, head, colours, widthRow, toggles),
            });
        }
    }

    private static Color Dot(NetQuality q) => q switch { NetQuality.Good => Theme.Emerald500, NetQuality.Fair => Theme.Amber500, _ => Theme.Red500 };

    private static Border Badge(string text) => new()
    {
        Child = Theme.Text(text, 12, bold: true, color: Theme.Primary), Background = Theme.Brush(Theme.PrimarySoft),
        CornerRadius = new CornerRadius(999), Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 6, 6),
    };

    private static Button Toggle(string text, Color bg, Color fg, Action onClick)
    {
        var b = new Button
        {
            Content = Theme.Text(text, 12, color: fg), Background = Theme.Brush(bg), BorderBrush = Theme.Brush(Theme.Border), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(999), Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 6, 6),
        };
        b.Click += (_, _) => onClick();
        return b;
    }

    // ---- student tool badges, screen-shape and portrait cards ----

    private string _cardsKey = "";

    private void RebuildBadgesAndCards(List<Participant> accepted)
    {
        var labels = accepted.SelectMany((p, i) => _s.Controls.PupilTools.TryGetValue(p.Id, out var st)
            ? new[] { st.Lasso ? "lasso" : null, st.Protractor is not null ? "protractor" : null, st.Ruler is not null ? "ruler" : null }.OfType<string>().Select(n => $"Student {i + 1}: {n}")
            : []).ToList();

        var page = _s.Model.CurrentPageObj;
        double pageAspect = (page?.Width ?? Page.DefaultW) / (page?.Height ?? Page.DefaultH);
        var portrait = accepted.Where(p => p.Portrait && !_dismissedPortrait.Contains(p.Id)).ToList();
        var fitCandidate = _fit is not null ? null : accepted.FirstOrDefault(p => p.Screen is { } z && z.H <= z.W && !_dismissedFit.Contains(p.Id)
            && Math.Abs(Math.Log(z.W / z.H / pageAspect)) > Math.Log(1.2));

        var key = string.Join(",", labels) + "|" + string.Join(",", portrait.Select(p => p.Id)) + "|" + fitCandidate?.Id + "|" + _fit?.Pid;
        if (key == _cardsKey) return;
        _cardsKey = key;
        _badges.Children.Clear();
        foreach (var l in labels) _badges.Children.Add(Badge(l));
        _cards.Children.Clear();
        int Num(Participant p) => accepted.FindIndex(a => a.Id == p.Id) + 1;
        if (portrait.Count > 0)
        {
            var names = string.Join(", ", portrait.Select(p => $"Student {Num(p)}"));
            var dismiss = Ui.TextButton("Dismiss and continue", () => { foreach (var p in portrait) _dismissedPortrait.Add(p.Id); _cardsKey = ""; RefreshPanels(); });
            dismiss.HorizontalAlignment = HorizontalAlignment.Stretch;
            dismiss.BorderThickness = new Thickness(1); dismiss.BorderBrush = Theme.Brush(Theme.Rgb(0xfc, 0xd3, 0x4d));
            _cards.Children.Add(Card(Ui.Column(8,
                Ui.Row(10, Theme.Glyph(Glyphs.Phone, 18, Theme.Rgb(0xb4, 0x53, 0x09)), Theme.Text("Device in portrait", 14, bold: true, color: Theme.Rgb(0x45, 0x1a, 0x03))),
                Theme.Text($"{names} need{(portrait.Count == 1 ? "s" : "")} to turn their device sideways. You can still change pages.", 12, color: Theme.Amber900, wrap: true),
                dismiss), Theme.Amber50, Theme.Amber200));
        }
        else if (fitCandidate is { Screen: { } z } fc)
        {
            var resize = Ui.TextButton("Resize pages to fit", () =>
            {
                _s.Model.FitPages(z.W / z.H);
                _fit = (fc.Id, z.W / z.H, z.W, z.H);
                _s.Controls.LogScreen(true, z.W, z.H);
                UpdateFitButton();
                _cardsKey = "";
                RefreshPanels();
                ScrollToCurrentSoon();
            }, primary: true);
            var keep = Ui.TextButton("Keep whole page", () => { _dismissedFit.Add(fc.Id); _cardsKey = ""; RefreshPanels(); });
            keep.BorderThickness = new Thickness(1); keep.BorderBrush = Theme.Brush(Theme.Border);
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition());
            resize.HorizontalAlignment = keep.HorizontalAlignment = HorizontalAlignment.Stretch;
            Grid.SetColumn(keep, 1);
            row.Children.Add(resize);
            row.Children.Add(keep);
            _cards.Children.Add(Card(Ui.Column(8,
                Ui.Row(10, Theme.Glyph(Glyphs.Fit, 18, Theme.Primary), Theme.Text("Different screen shape", 14, bold: true)),
                Theme.Text($"Student {Num(fc)}'s {fc.Device} screen is a very different shape to the page, so they see empty space around it. Change the page size to match their screen?", 12, color: Theme.MutedForeground, wrap: true),
                row), null, Theme.Rgb(0xa8, 0xc1, 0xf7)));
        }
    }

    private void UpdateFitButton()
    {
        if (_fit is { } f)
        {
            int n = Math.Max(1, _s.Classroom.Accepted.ToList().FindIndex(a => a.Id == f.Pid) + 1);
            ((TextBlock)_fitUndo.Content).Text = $"Pages fitted to Student {n} · Undo";
            _fitUndo.Visibility = Visibility.Visible;
        }
        else _fitUndo.Visibility = Visibility.Collapsed;
    }

    private void UnfitPages()
    {
        if (_fit is not { } f) return;
        _s.Controls.LogScreen(false, f.W, f.H);
        _s.Model.FitPages(null);
        _fit = null;
        UpdateFitButton();
        _cardsKey = "";
        RefreshPanels();
        ScrollToCurrentSoon();
    }

    // ---- net bar ----

    private void RebuildNetBar(List<Participant> accepted)
    {
        _netBar.Children.Clear();
        void Item(string label, int? rtt, double? mbps)
        {
            var q = StatusText.NetBar(rtt, mbps);
            _netBar.Children.Add(Ui.Row(6,
                new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 8, Height = 8, Fill = Theme.Brush(q is { } v ? Dot(v) : Theme.Slate300) },
                Theme.Text(label, 11, bold: true, color: Theme.Rgb(0x33, 0x41, 0x55)),
                Theme.Text($"{(mbps is { } m ? $"{m} Mbps" : "— Mbps")} · {(rtt is { } r ? $"{r} ms" : "— ms")}", 11, color: Theme.MutedForeground)));
        }
        var now = DateTime.UtcNow;
        Item("You", _s.Online && _s.OwnPing is { } mine ? mine.Rtt : null, null);
        for (int i = 0; i < accepted.Count; i++)
        {
            var p = accepted[i];
            int? rtt = p.LocalRtt is { } lr && (now - lr.At).TotalSeconds < 10 ? lr.Rtt : null;
            Item($"S{i + 1} {p.Device}", rtt, p.Mbps);
        }
    }

    // ---- selection bar ----

    private void RebuildSelectionBar()
    {
        var sel = _s.Editor.Selected.Select(_s.Model.Get).OfType<Obj>().ToList();
        if (_s.Editor.Tool != Tool.Select || sel.Count == 0) { _selBar.Visibility = Visibility.Collapsed; return; }
        var single = sel.Count == 1 ? sel[0] : null;
        var row = Ui.Row(4);
        if (single is { Kind: ObjKind.Image or ObjKind.Shape or ObjKind.Text })
        {
            var ka = Ui.TextButton(_s.Overlay.KeepAspect ? "Keep ratio" : "Free stretch", () => { _s.Overlay.KeepAspect = !_s.Overlay.KeepAspect; RebuildSelectionBar(); });
            if (_s.Overlay.KeepAspect) { ka.Background = Theme.Brush(Theme.PrimarySoft); ((TextBlock)ka.Content).Foreground = Theme.Brush(Theme.Primary); }
            row.Children.Add(ka);
        }
        if (single?.Kind == ObjKind.Text)
        {
            row.Children.Add(Ui.TextButton("A−", () => UpdateSelected(o => { o.Size = Math.Max(10, (o.Size ?? 24) - 4); return o; })));
            row.Children.Add(Ui.TextButton("A+", () => UpdateSelected(o => { o.Size = Math.Min(120, (o.Size ?? 24) + 4); return o; })));
            var bold = Ui.Icon(Glyphs.Bold, "Bold", () => UpdateSelected(o => { o.Bold = !(o.Bold ?? false); return o; }));
            var italic = Ui.Icon(Glyphs.Italic, "Italic", () => UpdateSelected(o => { o.Italic = !(o.Italic ?? false); return o; }));
            Ui.SetActive(bold, single.Bold == true);
            Ui.SetActive(italic, single.Italic == true);
            row.Children.Add(bold);
            row.Children.Add(italic);
            row.Children.Add(Ui.TextButton("Edit", () => _s.Overlay.BeginEdit(single.Id)));
        }
        if (single?.Kind == ObjKind.Image)
            row.Children.Add(Ui.Icon(single.Locked == true ? Glyphs.Lock : Glyphs.Unlock, single.Locked == true ? "Unlock" : "Lock",
                () => UpdateSelected(o => { o.Locked = !(o.Locked ?? false); return o; })));
        if (single?.Kind == ObjKind.Blinder)
            row.Children.Add(Ui.TextButton("Reveal", DeleteSelected));
        var del = Ui.Icon(Glyphs.Delete, "Delete", DeleteSelected);
        del.Foreground = Theme.Brush(Theme.Red600);
        row.Children.Add(del);
        _selBar.Child = Card(row);
        ((Border)_selBar.Child).Padding = new Thickness(6);
        _selBar.Visibility = Visibility.Visible;
    }

    // ---- right-click on a picture or blinder ----

    private void OnContextMenu(string page, double x, double y, System.Numerics.Vector2 at)
    {
        var hit = _s.Model.ForPage(page).Reverse().FirstOrDefault(o => (o.Kind == ObjKind.Image || o.Kind == ObjKind.Blinder) && Geometry.HitTest(o, x, y, 0));
        if (hit is null) return;
        SelectObjects([hit.Id], keepAspect: true);
        var menu = new MenuFlyout();
        if (hit.Kind == ObjKind.Blinder)
        {
            var reveal = new MenuFlyoutItem { Text = "Reveal", Icon = new FontIcon { Glyph = Glyphs.Blinder } };
            reveal.Click += (_, _) => { _s.Model.Commit([new Change(hit.Id, null)], true, [new Change(hit.Id, hit)]); _s.Editor.Select([]); };
            menu.Items.Add(reveal);
        }
        else
        {
            bool locked = hit.Locked == true;
            var item = new MenuFlyoutItem { Text = locked ? "Unlock image" : "Lock image", Icon = new FontIcon { Glyph = locked ? Glyphs.Unlock : Glyphs.Lock } };
            item.Click += (_, _) => { var c = hit.Clone(); c.Locked = !locked; _s.Model.Commit([new Change(c.Id, c)]); SelectObjects([c.Id], true); };
            menu.Items.Add(item);
        }
        menu.ShowAt(_s.Canvas, new Windows.Foundation.Point(at.X, at.Y));
    }

    // ---- page background ----

    private void ShowBackgrounds(FrameworkElement anchor)
    {
        var page = _s.Model.CurrentPageObj;
        if (page is null || page.Img is not null) return;
        var flyout = new Flyout { Placement = FlyoutPlacementMode.Right };
        var kinds = Ui.Row(6);
        foreach (var (value, label) in new[] { ("big-grid", "Big squares"), ("small-grid", "Little squares"), ("plain", "Blank") })
        {
            bool on = page.Bg == value || (value == "small-grid" && page.Bg == "grid");
            var b = Ui.TextButton(label, () => { _s.Model.SetBackground(value); flyout.Hide(); });
            b.BorderThickness = new Thickness(1);
            b.BorderBrush = Theme.Brush(on ? Theme.Primary : Theme.Border);
            b.CornerRadius = new CornerRadius(8);
            if (on) b.Background = Theme.Brush(Theme.PrimarySoft);
            kinds.Children.Add(b);
        }
        var colours = Ui.Row(8);
        foreach (var c in PageColors)
        {
            var sw = Ui.Swatch(Theme.Brush(Theme.Parse(c)), $"Paper colour {c}", () => { _s.Model.SetPageColor(c); flyout.Hide(); }, 28);
            Ui.SetSelected(sw, (page.Color ?? "#ffffff") == c);
            colours.Children.Add(sw);
        }
        var custom = new ColorPicker { IsAlphaEnabled = false, IsMoreButtonVisible = false, IsColorSliderVisible = true, Width = 240, Color = Theme.Parse(page.Color ?? "#ffffff") };
        var apply = Ui.TextButton("Use custom colour", () =>
        {
            var col = custom.Color;
            _s.Model.SetPageColor($"#{col.R:x2}{col.G:x2}{col.B:x2}");
            flyout.Hide();
        });
        var more = new Expander { Header = "Custom paper colour", Content = Ui.Column(6, custom, apply), HorizontalAlignment = HorizontalAlignment.Stretch };
        flyout.Content = Ui.Column(8,
            Theme.Text("Page background", 12, bold: true, color: Theme.MutedForeground), kinds,
            Theme.Text("Paper colour", 12, bold: true, color: Theme.MutedForeground), colours, more);
        flyout.ShowAt(anchor);
    }

    // ---- student tools and split view ----

    private void ShowStudentTools(FrameworkElement anchor)
    {
        var t = _s.Controls.Tools;
        var col = Ui.Column(2);
        void Box(string label, bool value, Func<StudentTools, bool, StudentTools> set)
        {
            var cb = new CheckBox { Content = label, IsChecked = value, MinWidth = 200 };
            cb.Click += (_, _) => _s.Controls.SetTools(set(_s.Controls.Tools, cb.IsChecked == true));
            col.Children.Add(cb);
        }
        Box("Lasso select", t.Lasso, (x, v) => x with { Lasso = v });
        Box("Protractor", t.Protractor, (x, v) => x with { Protractor = v });
        Box("Ruler", t.Ruler, (x, v) => x with { Ruler = v });
        Box("Hangman typing", t.HangmanTyping, (x, v) => x with { HangmanTyping = v });
        Box("Pupils can zoom", t.Zoom, (x, v) => x with { Zoom = v });
        new Flyout { Content = col, Placement = FlyoutPlacementMode.Bottom }.ShowAt(anchor);
    }

    private void ShowSplitPicker(FrameworkElement anchor)
    {
        var flyout = new Flyout { Placement = FlyoutPlacementMode.Bottom };
        var col = Ui.Column(2);
        Button Item(string text, bool on, Action act, Color? fg = null)
        {
            var b = new Button
            {
                Content = Theme.Text(text, 12, bold: on || fg is not null, color: fg ?? (on ? Theme.Primary : Theme.Foreground)),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
                Background = Theme.Brush(on ? Theme.PrimarySoft : Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0), MinWidth = 200,
            };
            b.Click += (_, _) => { act(); flyout.Hide(); };
            return b;
        }
        var c = _s.Controls;
        if (c.SplitOn) col.Children.Add(Item("Turn off split view", false, () => c.ApplySplit(false, null, _s.Model.CurrentPage), Theme.Red600));
        col.Children.Add(Theme.Text("SHOW ON LEFT", 10, bold: true, color: Theme.MutedForeground));
        col.Children.Add(Item("Hangman", c.SplitSrc == "hangman", () => c.ApplySplit(true, "hangman", _s.Model.CurrentPage)));
        var pages = _s.Model.Pages;
        for (int i = 0; i < pages.Count; i++)
        {
            var id = pages[i].Id;
            col.Children.Add(Item($"Page {i + 1}", c.SplitSrc == id, () => c.ApplySplit(true, id, _s.Model.CurrentPage)));
        }
        flyout.Content = new ScrollViewer { Content = col, MaxHeight = 288 };
        flyout.ShowAt(anchor);
    }

    private string? _appliedSplit = "\0";

    private void ApplySplitLayout()
    {
        var c = _s.Controls;
        string? want = c.SplitOn ? c.SplitSrc ?? "" : null;
        bool hangman = want == "hangman";
        if (_splitLabels is not null) _splitLabels.Visibility = want is null ? Visibility.Collapsed : Visibility.Visible;
        _splitLeftLabel.Text = hangman ? "Hangman" : "Reference page (read-only)";
        _hangmanHost.Visibility = hangman ? Visibility.Visible : Visibility.Collapsed;
        if (hangman) RebuildHangman();
        if (want == _appliedSplit) return;
        _appliedSplit = want;
        _s.Overlay.EndEdit(commit: true);
        _s.Canvas.Layout.Split = want;
        _s.Canvas.Relayout();
        _s.Canvas.InvalidateDry();
        _s.Canvas.ScrollToPage(_s.Model.CurrentPage);
        _s.Overlay.Refresh();
        PlaceHangman();
    }

    private void PlaceHangman()
    {
        if (_hangmanHost.Visibility != Visibility.Visible) return;
        var half = _s.Canvas.Layout.SplitLeftHalf;
        _hangmanHost.Margin = new Thickness(half.X, half.Y, 0, 0);
        _hangmanHost.Width = half.W;
        _hangmanHost.MaxHeight = Math.Max(100, half.H);
    }

    private string _hmKey = "";

    private void RebuildHangman()
    {
        var c = _s.Controls;
        var key = $"{c.Hm?.ToJson().ToJsonString()}|{c.HmWord}";
        if (key == _hmKey && _hangmanHost.Child is not null) return;
        _hmKey = key;
        var input = new PasswordBox { PlaceholderText = c.Hm is null ? "Type the word (hidden from students)" : "New word…", MinWidth = 260 };
        void Start() { if (c.StartHangman(input.Password)) input.Password = ""; }
        input.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Enter) { e.Handled = true; Start(); } };
        var form = Ui.Row(8, input, Ui.TextButton(c.Hm is null ? "Start" : "New game", Start, primary: true));
        if (c.Hm is { Done: false }) form.Children.Add(Ui.TextButton("Reveal", c.RevealHangman));
        form.HorizontalAlignment = HorizontalAlignment.Center;
        var view = HangmanView.Build(c.Hm, canGuess: true, onGuess: c.GuessLetter, answer: c.HmWord.Length > 0 ? c.HmWord : null);
        view.HorizontalAlignment = HorizontalAlignment.Center;
        _hangmanHost.Child = new ScrollViewer { Content = Ui.Column(12, form, view) };
    }
}
