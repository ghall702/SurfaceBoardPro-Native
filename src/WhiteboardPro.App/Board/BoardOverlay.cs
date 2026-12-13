using System.Numerics;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using WhiteboardPro.Core.Board;
using Geometry = WhiteboardPro.Core.Board.Geometry;

namespace WhiteboardPro.App.Board;

/// <summary>A protractor or ruler on the current page (measure-overlays.tsx), in page units.</summary>
internal sealed class MeasureState
{
    public bool On;
    public double X, Y, Rot;
    public MeasureState(double x, double y) { X = x; Y = y; }
    public static MeasureState? From(JsonObject? o) => o is null ? null
        : new MeasureState(o["x"]?.GetValue<double>() ?? 0, o["y"]?.GetValue<double>() ?? 0) { On = true, Rot = o["rot"]?.GetValue<double>() ?? 0 };
}

/// <summary>
/// The interactive layer above the Win2D canvas, like the website's DOM overlays on each page: selection
/// handles (resize, rotate, line ends, group scale), the text editor, and the protractor and ruler.
/// Everything else passes straight through to the canvas.
/// </summary>
internal sealed class BoardOverlay : Canvas
{
    public const double ProtractorR = 85, RulerMm = 200, RulerH = 34, PxPerMm = 1123.0 / 297;

    private readonly BoardSession _s;
    private readonly List<Action> _place = new();
    private bool _dragging;
    private TextBox? _editor;
    private Obj? _editOriginal;

    public BoardOverlay(BoardSession s)
    {
        _s = s;
        Background = null;
        var m = s.Model;
        m.Changed += _ => Refresh();
        m.PagesChanged += Refresh;
        m.CurrentPageChanged += _ => Refresh();
        s.Editor.SelectionChanged += Refresh;
        s.Editor.ToolChanged += _ => Refresh();
        s.Editor.EditText += o => BeginEdit(o.Id);
        s.Canvas.ViewChanged += Reposition;
        s.Controls.Changed += Refresh;
        SizeChanged += (_, _) => Reposition();
    }

    public MeasureState Protractor { get; } = new(260, 180);
    public MeasureState Ruler { get; } = new(140, 420);
    public bool KeepAspect { get; set; } = true;
    public bool IsEditing => _editor is not null;

    private BoardLayout L => _s.Canvas.Layout;
    private double Scale => L.Scale;

    private Vector2 ToScreen(string page, double x, double y)
    {
        var (sx, sy) = L.ToScreen(page, x, y);
        return new Vector2((float)sx, (float)sy);
    }

    private void Reposition() { foreach (var p in _place) p(); }

    public void Refresh()
    {
        if (_dragging) { Reposition(); return; }
        if (_editor is not null && _s.Model.Get(_s.Canvas.EditingId ?? "") is null) EndEdit(commit: false);
        var keep = _editor;
        Children.Clear();
        _place.Clear();
        _s.Canvas.Relayout();
        var page = _s.Model.CurrentPage;

        if (_s.Editor.Tool == Tool.Select && keep is null)
        {
            var sel = _s.Editor.Selected.Select(_s.Model.Get).OfType<Obj>().ToList();
            if (sel.Count == 1 && Handles.HasHandles(sel[0]))
            {
                if (Handles.IsLine(sel[0])) { LineHandle(sel[0].Id, -1); LineHandle(sel[0].Id, 1); }
                else BoxHandles(sel[0].Id);
            }
            else if (sel.Count > 1 && sel.All(o => o.Page == sel[0].Page)) GroupHandle(sel.Select(o => o.Id).ToList());
        }
        foreach (var (state, ruler, readOnly) in MeasureStates())
            AddMeasure(page, state, ruler, readOnly);
        if (keep is not null) { Children.Add(keep); _place.Add(PlaceEditor); }
        Reposition();
    }

    private IEnumerable<(MeasureState, bool Ruler, bool ReadOnly)> MeasureStates()
    {
        if (Protractor.On) yield return (Protractor, false, false);
        if (Ruler.On) yield return (Ruler, true, false);
        foreach (var p in _s.Classroom.Accepted)
            if (_s.Controls.PupilTools.TryGetValue(p.Id, out var t))
            {
                if (MeasureState.From(t.Protractor) is { } pr) yield return (pr, false, true);
                if (MeasureState.From(t.Ruler) is { } ru) yield return (ru, true, true);
            }
    }

    // ---- handles ----

    private static Border Knob(double size, bool round = false) => new()
    {
        Width = size, Height = size,
        Background = Theme.Brush(Microsoft.UI.Colors.White),
        BorderBrush = Theme.Brush(Theme.Primary), BorderThickness = new Thickness(2),
        CornerRadius = new CornerRadius(round ? size / 2 : 3),
    };

    /// <summary>Wires a pointer drag on <paramref name="e"/>: move gets (start, now) in overlay pixels; up commits.</summary>
    private void Drag(FrameworkElement e, Func<object?> begin, Action<object?, Vector2, Vector2> move, Action<object?> end)
    {
        object? token = null;
        Vector2 start = default;
        bool active = false;
        e.PointerPressed += (_, a) =>
        {
            a.Handled = true;
            e.CapturePointer(a.Pointer);
            start = a.GetCurrentPoint(this).Position.ToVector2();
            token = begin();
            active = true;
            _dragging = true;
        };
        e.PointerMoved += (_, a) =>
        {
            if (!active) return;
            a.Handled = true;
            move(token, start, a.GetCurrentPoint(this).Position.ToVector2());
        };
        void Finish(PointerRoutedEventArgs a)
        {
            if (!active) return;
            active = false;
            a.Handled = true;
            e.ReleasePointerCaptures();
            _dragging = false;
            end(token);
            Refresh();
        }
        e.PointerReleased += (_, a) => Finish(a);
        e.PointerCanceled += (_, a) => Finish(a);
        e.PointerCaptureLost += (_, a) => Finish(a);
    }

    private void Live(Obj next, bool broadcast = true)
    {
        _s.Model.ApplyLocal([new Change(next.Id, next)]);
        if (broadcast) _s.Model.Sync.Broadcast(new JsonObject { ["t"] = "obj", ["objs"] = new JsonArray((JsonNode)next.StripForWire().ToNode()) });
    }

    private void Done(Obj before, Obj? after)
    {
        if (after is null) return;
        _s.Model.Commit([new Change(after.Id, after)], true, [new Change(before.Id, before)]);
    }

    private void BoxHandles(string id)
    {
        var frame = new Rectangle { Stroke = Theme.Brush(Theme.Primary), StrokeThickness = 2, IsHitTestVisible = false };
        Children.Add(frame);
        (Vector2 C, float W, float H, float Rot)? Geo()
        {
            if (_s.Model.Get(id) is not { } o) return null;
            var b = Geometry.BBox(o);
            var c = ToScreen(o.Page, b.CX, b.CY);
            return (c, (float)(b.W * Scale), (float)(b.H * Scale), (float)o.RotV);
        }
        Vector2 At(float lx, float ly, (Vector2 C, float W, float H, float Rot) g) =>
            g.C + Vector2.Transform(new Vector2(lx, ly), Matrix3x2.CreateRotation(g.Rot));

        _place.Add(() =>
        {
            if (Geo() is not { } g) return;
            frame.Width = g.W; frame.Height = g.H;
            SetLeft(frame, g.C.X - g.W / 2); SetTop(frame, g.C.Y - g.H / 2);
            frame.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
            frame.RenderTransform = new RotateTransform { Angle = g.Rot * 180 / Math.PI };
        });
        foreach (var (hx, hy) in Handles.Resize8)
        {
            var k = Knob(16);
            Children.Add(k);
            _place.Add(() => { if (Geo() is { } g) { var p = At(hx * g.W / 2, hy * g.H / 2, g); SetLeft(k, p.X - 8); SetTop(k, p.Y - 8); } });
            Obj? last = null;
            Drag(k, () => { last = null; return _s.Model.Get(id)?.Clone(); },
                (t, a, b) => { if (t is Obj orig) { var d = (b - a) / (float)Scale; last = Handles.Resize(orig, hx, hy, d.X, d.Y, KeepAspect); Live(last); } },
                t => { if (t is Obj orig) Done(orig, last); });
        }
        var rot = Knob(28, round: true);
        rot.Child = Theme.Glyph(Glyphs.Rotate, 13, Theme.Primary);
        ToolTipService.SetToolTip(rot, "Rotate");
        Children.Add(rot);
        _place.Add(() => { if (Geo() is { } g) { var p = At(0, -g.H / 2 - 26, g); SetLeft(rot, p.X - 14); SetTop(rot, p.Y - 14); } });
        Obj? lastRot = null;
        Drag(rot, () => { lastRot = null; return _s.Model.Get(id)?.Clone(); },
            (t, _, b) =>
            {
                if (t is not Obj orig) return;
                var (px, py) = L.ToPage(orig.Page, b.X, b.Y);
                lastRot = Handles.Rotate(orig, px, py);
                Live(lastRot);
            },
            t => { if (t is Obj orig) Done(orig, lastRot); });
        frame.DoubleTapped += (_, _) => { if (_s.Model.Get(id)?.Kind == ObjKind.Text) BeginEdit(id); };
    }

    private void LineHandle(string id, int hx)
    {
        var k = Knob(20, round: true);
        Children.Add(k);
        _place.Add(() =>
        {
            if (_s.Model.Get(id) is not { } o) return;
            var p = hx < 0 ? ToScreen(o.Page, o.Xv, o.Yv) : ToScreen(o.Page, o.Xv + o.Wv, o.Yv + o.Hv);
            SetLeft(k, p.X - 10); SetTop(k, p.Y - 10);
        });
        Obj? last = null;
        Drag(k, () => { last = null; return _s.Model.Get(id)?.Clone(); },
            (t, a, b) => { if (t is Obj orig) { var d = (b - a) / (float)Scale; last = Handles.MoveLineEnd(orig, hx, d.X, d.Y); Live(last); } },
            t => { if (t is Obj orig) Done(orig, last); });
    }

    private void GroupHandle(List<string> ids)
    {
        var frame = new Rectangle { Stroke = Theme.Brush(Theme.Primary), StrokeThickness = 2, StrokeDashArray = [4, 3], IsHitTestVisible = false, Opacity = 0.7 };
        var k = Knob(16);
        ToolTipService.SetToolTip(k, "Resize group");
        Children.Add(frame);
        Children.Add(k);
        _place.Add(() =>
        {
            var objs = ids.Select(_s.Model.Get).OfType<Obj>().ToList();
            if (objs.Count == 0) return;
            var b = Handles.GroupBox(objs);
            var tl = ToScreen(objs[0].Page, b.X, b.Y);
            frame.Width = b.W * Scale + 8; frame.Height = b.H * Scale + 8;
            SetLeft(frame, tl.X - 4); SetTop(frame, tl.Y - 4);
            SetLeft(k, tl.X + b.W * Scale - 4); SetTop(k, tl.Y + b.H * Scale - 4);
        });
        List<Obj>? last = null;
        Drag(k, () => { last = null; return ids.Select(_s.Model.Get).OfType<Obj>().Select(o => o.Clone()).ToList(); },
            (t, a, b) =>
            {
                if (t is not List<Obj> orig) return;
                var d = (b - a) / (float)Scale;
                last = Handles.ScaleGroup(orig, d.X, d.Y);
                _s.Model.ApplyLocal(last.Select(o => new Change(o.Id, o)));
            },
            t =>
            {
                if (t is List<Obj> orig && last is not null)
                    _s.Model.Commit(last.Select(o => new Change(o.Id, o)).ToList(), true, orig.Select(o => new Change(o.Id, o)).ToList());
            });
    }

    // ---- text editor ----

    public void BeginEdit(string id)
    {
        if (_s.Model.Get(id) is not { } o || o.Kind != ObjKind.Text) return;
        if (_editor is not null) EndEdit(commit: true);
        _editOriginal = o.Clone();
        _s.Canvas.EditingId = id;
        _s.Canvas.InvalidateDry();
        var tb = new TextBox
        {
            Text = o.Text ?? "", PlaceholderText = "Type…", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            FontFamily = Theme.Font, Padding = new Thickness(0), MinHeight = 0, MinWidth = 0,
            BorderBrush = Theme.Brush(Theme.Primary), BorderThickness = new Thickness(2),
            Background = Theme.Brush(Windows.UI.Color.FromArgb(230, 255, 255, 255)),
        };
        tb.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(2);
        tb.TextChanged += (_, _) =>
        {
            if (_s.Model.Get(id) is not { } cur) return;
            var next = cur.Clone();
            next.Text = tb.Text.Replace("\r\n", "\n").Replace('\r', '\n');
            next.H = Handles.TextHeight(cur, next.Text);
            _s.Model.ApplyLocal([new Change(id, next)]);
            PlaceEditor();
        };
        tb.LostFocus += (_, _) => EndEdit(commit: true);
        tb.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Escape) { e.Handled = true; EndEdit(commit: true); } };
        _editor = tb;
        Refresh();
        tb.Loaded += (_, _) => { tb.Focus(FocusState.Programmatic); tb.SelectionStart = tb.Text.Length; };
    }

    private void PlaceEditor()
    {
        if (_editor is null || _s.Model.Get(_s.Canvas.EditingId ?? "") is not { } o) return;
        var p = ToScreen(o.Page, o.Xv, o.Yv);
        _editor.Width = Math.Max(20, o.Wv * Scale);
        _editor.Height = Math.Max(20, o.Hv * Scale);
        _editor.FontSize = Math.Max(1, (o.Size ?? 24) * Scale);
        _editor.FontWeight = o.Bold == true ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Normal;
        _editor.FontStyle = o.Italic == true ? Windows.UI.Text.FontStyle.Italic : Windows.UI.Text.FontStyle.Normal;
        _editor.Foreground = Theme.Brush(Theme.Parse(o.Color ?? "#111827"));
        SetLeft(_editor, p.X); SetTop(_editor, p.Y);
        _editor.RenderTransform = new RotateTransform { Angle = o.RotV * 180 / Math.PI };
    }

    public void EndEdit(bool commit)
    {
        var tb = _editor;
        var id = _s.Canvas.EditingId;
        if (tb is null || id is null) return;
        _editor = null;
        _s.Canvas.EditingId = null;
        var before = _editOriginal;
        _editOriginal = null;
        if (commit && _s.Model.Get(id) is { } o)
        {
            bool wasNew = string.IsNullOrEmpty(before?.Text);
            if (string.IsNullOrWhiteSpace(o.Text))
            {
                // An empty box just goes away (and isn't an undo step), like the website.
                _s.Model.ApplyLocal([new Change(id, null)]);
                _s.Editor.Select([]);
                if (!wasNew) _s.Model.Persist([new Change(id, null)]);
            }
            else _s.Model.Commit([new Change(id, o)], true, [new Change(id, wasNew ? null : before)]);
        }
        _s.Canvas.InvalidateDry();
        Refresh();
    }

    // ---- protractor and ruler ----

    private void AddMeasure(string page, MeasureState st, bool ruler, bool readOnly)
    {
        var body = new Canvas { IsHitTestVisible = !readOnly, Opacity = readOnly ? 0.75 : 1 };
        var ink = Theme.Brush(Theme.Slate900);
        var edge = Theme.Brush(Windows.UI.Color.FromArgb(255, 0x33, 0x41, 0x55));
        var fill = Theme.Brush(Windows.UI.Color.FromArgb(89, 226, 232, 240));
        Shape shell;
        if (!ruler)
        {
            var g = new PathGeometry();
            var f = new PathFigure { StartPoint = new(-ProtractorR, 0), IsClosed = true };
            f.Segments.Add(new ArcSegment { Point = new(ProtractorR, 0), Size = new(ProtractorR, ProtractorR), SweepDirection = SweepDirection.Clockwise });
            g.Figures.Add(f);
            shell = new Microsoft.UI.Xaml.Shapes.Path { Data = g, Fill = fill, Stroke = edge, StrokeThickness = 1.4 };
            body.Children.Add(shell);
            for (int a = 0; a <= 180; a++)
            {
                bool major = a % 10 == 0;
                double rad = Math.PI * a / 180, rIn = major ? ProtractorR - 12 : ProtractorR - 6;
                body.Children.Add(new Line
                {
                    X1 = -ProtractorR * Math.Cos(rad), Y1 = -ProtractorR * Math.Sin(rad), X2 = -rIn * Math.Cos(rad), Y2 = -rIn * Math.Sin(rad),
                    Stroke = ink, StrokeThickness = major ? 1.3 : 0.6, IsHitTestVisible = false,
                });
                if (major) Label(body, a.ToString(), -(ProtractorR - 22) * Math.Cos(rad), -(ProtractorR - 22) * Math.Sin(rad), center: true);
            }
            body.Children.Add(new Ellipse { Width = 4.4, Height = 4.4, Fill = Theme.Brush(Theme.Primary), Margin = new Thickness(-2.2, -2.2, 0, 0), IsHitTestVisible = false });
        }
        else
        {
            double w = RulerMm * PxPerMm;
            shell = new Rectangle { Width = w, Height = RulerH, Fill = fill, Stroke = edge, StrokeThickness = 1.2 };
            body.Children.Add(shell);
            for (int mm = 0; mm <= RulerMm; mm++)
            {
                bool major = mm % 10 == 0, mid = mm % 5 == 0;
                double x = mm * PxPerMm, th = major ? RulerH * 0.55 : mid ? RulerH * 0.38 : RulerH * 0.22;
                body.Children.Add(new Line { X1 = x, Y1 = 0, X2 = x, Y2 = th, Stroke = ink, StrokeThickness = major ? 1.2 : 0.5, IsHitTestVisible = false });
                if (major) Label(body, (mm / 10).ToString(), x + 2, RulerH - 12, center: false);
            }
        }
        // Rotate handle: dashed stem and a blue knob above the protractor's centre / the ruler's right end.
        double hx = ruler ? RulerMm * PxPerMm : 0, hy = ruler ? RulerH / 2 : 0, r = ruler ? 0 : ProtractorR;
        body.Children.Add(new Line { X1 = hx, Y1 = hy, X2 = hx, Y2 = hy - r - 14, Stroke = edge, StrokeThickness = 1, StrokeDashArray = [3, 3], IsHitTestVisible = false });
        var knob = new Ellipse { Width = 14, Height = 14, Fill = Theme.Brush(Theme.Primary), Stroke = Theme.Brush(Microsoft.UI.Colors.White), StrokeThickness = 1.5 };
        Canvas.SetLeft(knob, hx - 7); Canvas.SetTop(knob, hy - r - 14 - 7);
        body.Children.Add(knob);
        Children.Add(body);

        _place.Add(() =>
        {
            var p = ToScreen(page, st.X, st.Y);
            SetLeft(body, p.X); SetTop(body, p.Y);
            var t = new CompositeTransform { ScaleX = Scale, ScaleY = Scale, Rotation = st.Rot * 180 / Math.PI };
            body.RenderTransform = t;
        });
        if (readOnly) return;
        Drag(shell, () => (st.X, st.Y), (t, a, b) =>
        {
            var (ox, oy) = ((double, double))t!;
            st.X = ox + (b.X - a.X) / Scale; st.Y = oy + (b.Y - a.Y) / Scale;
            Reposition();
        }, _ => { });
        Drag(knob, () =>
        {
            var c = ToScreen(page, st.X, st.Y);
            return (c, st.Rot);
        }, (t, a, b) =>
        {
            var (c, rot0) = ((Vector2, double))t!;
            double a0 = Math.Atan2(a.Y - c.Y, a.X - c.X), a1 = Math.Atan2(b.Y - c.Y, b.X - c.X);
            st.Rot = rot0 + (a1 - a0);
            Reposition();
        }, _ => { });
    }

    private static void Label(Canvas c, string text, double x, double y, bool center)
    {
        var t = new TextBlock { Text = text, FontSize = 7, Foreground = Theme.Brush(Theme.Slate900), IsHitTestVisible = false };
        if (center) { t.Width = 20; t.TextAlignment = TextAlignment.Center; SetLeft(t, x - 10); SetTop(t, y - 5); }
        else { SetLeft(t, x); SetTop(t, y); }
        c.Children.Add(t);
    }
}
