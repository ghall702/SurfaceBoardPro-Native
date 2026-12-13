using System.Text.Json.Nodes;
using WhiteboardPro.Core.Ink;

namespace WhiteboardPro.Core.Board;

public enum Tool { Pen, Highlighter, Eraser, Line, Shapes, Text, Select, Laser, Blinder }

/// <summary>How a stroke was started: the selected tool, or the pen's eraser end / barrel button.</summary>
public enum StrokeIntent { ActiveTool, Eraser, Lasso }

/// <summary>
/// The teacher's drawing tools in page coordinates, ported from pro-board.tsx's input handler. Works on
/// timestamps given by the caller (no timers inside), so it can be tested: call <see cref="Tick"/>
/// regularly (every ~15 ms) while <see cref="NeedsTicks"/> is true to flush live ink to pupils every
/// 30 ms and to snap held lines straight after 600 ms.
/// </summary>
public sealed class BoardEditor
{
    public const double InkFlushMs = 30;
    public const double DragSendMs = 50;
    public const double EraserTolerance = 10;
    public const string DefaultBlinder = "#0f172a";

    private readonly BoardModel _model;
    private readonly LiveStore _live;
    private readonly LaserStore _laser;
    private readonly HashSet<string> _erasedLive = new();

    private sealed class InkState
    {
        public required string Id;
        public required string Page;
        public List<Pt> Pts = new();
        public List<Pt> Buf = new();
        public bool Hl;
        public bool Shapes;
        public Pt Anchor;
        public double HoldDeadline = double.PositiveInfinity;
        public bool Straight;
        public bool Reset;
        public double LastFlush;
        public required string Color;
        public required double Width;
    }

    private InkState? _ink;
    private List<Obj>? _erased;
    private string? _erasePage;
    private (string Page, double X, double Y)? _lineStart, _blinderStart;
    private string? _laserPage;
    private (string Page, double SX, double SY, double LX, double LY, List<Obj> Orig)? _drag;
    private double _lastDragSend = double.NegativeInfinity;
    private (string Page, List<(double X, double Y)> Poly, Obj? TapImage)? _lasso;

    public BoardEditor(BoardModel model, LiveStore live, LaserStore laser, Patterns.Continuation? patterns = null)
    {
        _model = model;
        _live = live;
        _laser = laser;
        PatternNext = patterns ?? new Patterns.Continuation();
    }

    public Tool Tool { get; set; } = Tool.Pen;
    public string Color { get; set; } = "#111827";
    public string HlColor { get; set; } = "#fde047";
    public double Width { get; set; } = 4;
    public bool Straighten { get; set; } = true;
    public Patterns.Continuation PatternNext { get; }

    public IReadOnlyList<string> Selected { get; private set; } = [];
    public bool KeepAspect { get; private set; }
    /// <summary>A line or blinder being dragged out (drawn on the wet layer).</summary>
    public Obj? Draft { get; private set; }
    /// <summary>The lasso being drawn, in page units.</summary>
    public (string Page, IReadOnlyList<(double X, double Y)> Poly)? LassoPath => _lasso is { } l ? (l.Page, l.Poly) : null;
    public bool IsBusy => _ink is not null || _erased is not null || _lineStart is not null || _blinderStart is not null || _laserPage is not null || _drag is not null || _lasso is not null;
    public bool NeedsTicks => _ink is not null;

    public event Action? SelectionChanged;
    /// <summary>A new text box was placed: open the text editor on it.</summary>
    public event Action<Obj>? EditText;
    /// <summary>Something on the wet layer changed (draft, lasso, live ink).</summary>
    public event Action? WetChanged;
    /// <summary>The tool switched by itself (text → select).</summary>
    public event Action<Tool>? ToolChanged;

    public void Select(IEnumerable<string> ids, bool keepAspect = false)
    {
        Selected = ids.ToList();
        KeepAspect = keepAspect;
        SelectionChanged?.Invoke();
    }

    private (string Color, double Width, bool Hl) Style(Tool t) => t == Tool.Highlighter
        ? (HlColor, Width * 5, true)
        : (PatternNext.StrokeColor(Color), Width, false);

    private JsonObject InkMessage(InkState k, IEnumerable<Pt> pts, bool end, bool reset, bool discard)
    {
        var m = new JsonObject
        {
            ["t"] = "ink", ["id"] = k.Id, ["page"] = k.Page,
            ["pts"] = new JsonArray(pts.Select(p => (JsonNode)new JsonArray(p.X, p.Y, p.Pressure)).ToArray()),
            ["end"] = end,
        };
        if (reset) m["reset"] = true;
        if (discard) m["discard"] = true;
        m["owner"] = "pro";
        m["color"] = k.Color; m["width"] = k.Width; m["hl"] = k.Hl;
        return m;
    }

    private void Flush(double now, bool end = false)
    {
        if (_ink is not { } k) return;
        if (k.Buf.Count > 0 || end) _model.Sync.Broadcast(InkMessage(k, k.Buf, end, k.Reset, false));
        k.Buf = new();
        k.Reset = false;
        k.LastFlush = now;
    }

    private void SetInk(List<Pt> pts)
    {
        if (_ink is not { } k) return;
        k.Pts = pts;
        k.Buf = new(pts);
        k.Reset = true;
        _live.Remove(k.Id);
        _live.Add(k.Id, k.Page, pts, k.Color, k.Width, k.Hl, "pro");
    }

    private void Snap()
    {
        if (_ink is not { } k || k.Straight || !Straighten || k.Shapes) return;
        var line = Shapes.StraightLine(k.Pts);
        if (line is null) return;
        k.Straight = true;
        SetInk(line);
        WetChanged?.Invoke();
    }

    /// <summary>Call regularly while <see cref="NeedsTicks"/>: flushes ink to pupils and applies hold-to-straighten.</summary>
    public void Tick(double now)
    {
        if (_ink is not { } k) return;
        if (now >= k.HoldDeadline) { k.HoldDeadline = double.PositiveInfinity; Snap(); }
        if (_ink is not null && now - k.LastFlush >= InkFlushMs) Flush(now);
    }

    private void EraseAt(string page, double x, double y)
    {
        var hits = _model.ForPage(page).Where(o => o.Kind != ObjKind.Image && Geometry.HitTest(o, x, y, EraserTolerance) && !_erased!.Any(e => e.Id == o.Id)).ToList();
        if (hits.Count > 0)
        {
            _erased!.AddRange(hits);
            _model.ApplyLocal(hits.Select(h => new Change(h.Id, null)));
        }
        // Pupils' strokes still being drawn are not objects yet: rub those out too.
        foreach (var li in _live.ForPage(page).ToList())
        {
            if (li.Owner == "pro" || _erasedLive.Contains(li.Id)) continue;
            var probe = new Obj { Id = li.Id, Page = page, Kind = ObjKind.Stroke, Pts = li.Pts, Width = li.Width, Color = li.Color };
            if (!Geometry.HitTest(probe, x, y, EraserTolerance)) continue;
            _erasedLive.Add(li.Id);
            _live.Remove(li.Id);
            _model.Sync.Broadcast(new JsonObject { ["t"] = "del", ["ids"] = new JsonArray(li.Id) });
            _model.Sync.DeleteObjects([li.Id]);
        }
    }

    /// <summary>True when a pupil's live stroke was rubbed out by the teacher before it landed (drop it when it arrives).</summary>
    public bool WasErasedLive(string id) => _erasedLive.Contains(id);
    public void ForgetErasedLive(string id) => _erasedLive.Remove(id);

    public void Down(string page, double x, double y, double p, double now, StrokeIntent intent = StrokeIntent.ActiveTool)
    {
        var t = intent switch { StrokeIntent.Eraser => Tool.Eraser, StrokeIntent.Lasso => Tool.Select, _ => Tool };
        _model.GoTo(page);

        if (t is Tool.Pen or Tool.Highlighter or Tool.Shapes)
        {
            var (color, width, hl) = Style(t);
            var pt = new Pt(x, y, p);
            _ink = new InkState { Id = Ids.New("k"), Page = page, Hl = hl, Shapes = t == Tool.Shapes, Anchor = pt, Color = color, Width = width, LastFlush = now, HoldDeadline = now + Shapes.HoldMs };
            _ink.Pts.Add(pt);
            _ink.Buf.Add(pt);
            _live.Add(_ink.Id, page, [pt], color, width, hl, "pro");
        }
        else if (t == Tool.Eraser) { _erased = new(); _erasePage = page; EraseAt(page, x, y); }
        else if (t == Tool.Line) _lineStart = (page, x, y);
        else if (t == Tool.Blinder) _blinderStart = (page, x, y);
        else if (t == Tool.Laser)
        {
            _laserPage = page;
            _laser.Add("pro", page, Color, [(x, y)]);
            _model.Sync.Broadcast(new JsonObject { ["t"] = "laser", ["page"] = page, ["pts"] = new JsonArray(new JsonArray(x, y)), ["color"] = Color });
        }
        else if (t == Tool.Text)
        {
            var o = new Obj { Kind = ObjKind.Text, Id = Ids.New("t"), Page = page, Z = NowZ(), X = x, Y = y - 12, W = 320, H = 40, Text = "", Size = 24, Color = PlainColor };
            _model.ApplyLocal([new Change(o.Id, o)]);
            Tool = Tool.Select;
            ToolChanged?.Invoke(Tool);
            Select([o.Id]);
            EditText?.Invoke(o);
        }
        else if (t == Tool.Select)
        {
            var onPage = _model.ForPage(page);
            if (intent != StrokeIntent.Lasso)
            {
                bool onSel = onPage.Where(o => Selected.Contains(o.Id)).Any(o => Geometry.HitTest(o, x, y, 6));
                if (onSel)
                {
                    var movable = onPage.Where(o => Selected.Contains(o.Id) && !(o.Kind == ObjKind.Image && o.Locked == true)).ToList();
                    if (movable.Count > 0) _drag = (page, x, y, x, y, movable);
                    return;
                }
                var top = onPage.Reverse().FirstOrDefault(o => Geometry.HitTest(o, x, y, 6));
                if (top is not null && top.Kind != ObjKind.Image)
                {
                    Select([top.Id], false);
                    _drag = (page, x, y, x, y, [top]);
                    return;
                }
                // Starting on a picture draws a lasso; a plain tap still selects the picture.
                Select([]);
                _lasso = (page, [(x, y)], top);
            }
            else
            {
                Select([]);
                _lasso = (page, [(x, y)], null);
            }
            WetChanged?.Invoke();
        }
    }

    /// <summary>Text, lines and shapes can't use pattern pens: they get the fallback colour.</summary>
    private string PlainColor => Patterns.IsPattern(Color) ? InkStyle.PatternFallback : Color;

    public void Move(IReadOnlyList<Pt> pts, double now)
    {
        if (pts.Count == 0) return;
        var last = pts[^1];
        if (_ink is { } k)
        {
            if (k.Straight) SetInk([k.Pts[0], new Pt(last.X, last.Y, k.Pts[0].P)]);
            else
            {
                k.Pts.AddRange(pts);
                k.Buf.AddRange(pts);
                _live.Add(k.Id, k.Page, pts, k.Color, k.Width, k.Hl, "pro");
                if (PerfectFreehand.Hypot(last.X - k.Anchor.X, last.Y - k.Anchor.Y) > Shapes.HoldTolerance)
                {
                    k.Anchor = last;
                    k.HoldDeadline = now + Shapes.HoldMs;
                }
            }
            Tick(now);
        }
        else if (_erased is not null) foreach (var q in pts) EraseAt(_erasePage!, q.X, q.Y);
        else if (_laserPage is { } lp)
        {
            var xy = pts.Select(q => (q.X, q.Y)).ToList();
            _laser.Add("pro", lp, Color, xy);
            _model.Sync.Broadcast(new JsonObject { ["t"] = "laser", ["page"] = lp, ["pts"] = new JsonArray(xy.Select(q => (JsonNode)new JsonArray(q.X, q.Y)).ToArray()), ["color"] = Color });
        }
        else if (_blinderStart is { } bs)
        {
            Draft = new Obj { Kind = ObjKind.Blinder, Id = "draft", Page = bs.Page, Z = NowZ(), X = bs.X, Y = bs.Y, W = last.X - bs.X, H = last.Y - bs.Y, Color = DefaultBlinder };
            WetChanged?.Invoke();
        }
        else if (_lineStart is { } ls)
        {
            Draft = new Obj { Kind = ObjKind.Shape, Shape = ShapeKind.Line, Id = "draft", Page = ls.Page, Z = NowZ(), X = ls.X, Y = ls.Y, W = last.X - ls.X, H = last.Y - ls.Y, Color = PlainColor, Width = Width };
            WetChanged?.Invoke();
        }
        else if (_drag is { } d)
        {
            _drag = d with { LX = last.X, LY = last.Y };
            double dx = last.X - d.SX, dy = last.Y - d.SY;
            var moved = d.Orig.Select(o => Geometry.Translate(o, dx, dy)).ToList();
            _model.ApplyLocal(moved.Select(o => new Change(o.Id, o)));
            if (now - _lastDragSend > DragSendMs)
            {
                _lastDragSend = now;
                _model.Sync.Broadcast(new JsonObject { ["t"] = "obj", ["objs"] = new JsonArray(moved.Select(o => (JsonNode)o.StripForWire().ToNode()).ToArray()) });
            }
        }
        else if (_lasso is { } l)
        {
            l.Poly.AddRange(pts.Select(q => (q.X, q.Y)));
            WetChanged?.Invoke();
        }
    }

    public void Up(double now)
    {
        if (_ink is { } k)
        {
            _ink = null;
            var obj = new Obj
            {
                Kind = ObjKind.Stroke, Id = k.Id, Page = k.Page, Pts = k.Pts.Select(p => Obj.Round(p.X, p.Y, p.Pressure)).ToList(),
                Color = k.Color, Width = k.Width, Hl = k.Hl ? true : null, Z = NowZ(), Owner = "pro",
            };
            var shape = k.Shapes ? Shapes.Recognize(k.Pts, PlainColor, Width, k.Page, NowZ()) : null;
            if (shape is not null) obj = shape; else PatternNext.Advance(k.Color, k.Pts);
            var final = new InkState { Id = k.Id, Page = k.Page, Hl = k.Hl, Color = k.Color, Width = k.Width };
            _model.Sync.Broadcast(InkMessage(final, k.Straight ? k.Pts : k.Buf, true, k.Straight || k.Reset, shape is not null));
            _live.Remove(k.Id);
            _model.Commit([new Change(obj.Id, obj)]);
        }
        else if (_erased is { } e)
        {
            _erased = null;
            if (e.Count > 0) _model.Commit(e.Select(o => new Change(o.Id, null)).ToList(), true, e.Select(o => new Change(o.Id, o)).ToList());
        }
        else if (_laserPage is not null) _laserPage = null;
        else if (_blinderStart is not null)
        {
            _blinderStart = null;
            var d = Draft; Draft = null;
            if (d is not null && PerfectFreehand.Hypot(d.Wv, d.Hv) > 10) { d.Id = Ids.New("bl"); _model.Commit([new Change(d.Id, d)]); }
            WetChanged?.Invoke();
        }
        else if (_lineStart is not null)
        {
            _lineStart = null;
            var d = Draft; Draft = null;
            if (d is not null && PerfectFreehand.Hypot(d.Wv, d.Hv) > 4) { d.Id = Ids.New("s"); _model.Commit([new Change(d.Id, d)]); }
            WetChanged?.Invoke();
        }
        else if (_drag is { } dr)
        {
            _drag = null;
            double dx = dr.LX - dr.SX, dy = dr.LY - dr.SY;
            if (dx != 0 || dy != 0)
                _model.Commit(dr.Orig.Select(o => new Change(o.Id, Geometry.Translate(o, dx, dy))).ToList(), true, dr.Orig.Select(o => new Change(o.Id, o)).ToList());
        }
        else if (_lasso is { } l)
        {
            _lasso = null;
            var poly = l.Poly;
            double w = poly.Max(q => q.X) - poly.Min(q => q.X), h = poly.Max(q => q.Y) - poly.Min(q => q.Y);
            bool tiny = w < 8 && h < 8;
            if (tiny) { if (l.TapImage is { } img) Select([img.Id], true); }
            else if (poly.Count > 3) Select(_model.ForPage(l.Page).Where(o => Geometry.InLasso(o, poly)).Select(o => o.Id).ToList());
            WetChanged?.Invoke();
        }
    }

    /// <summary>Abandons whatever is in progress without committing (e.g. the lesson ended).</summary>
    public void Cancel()
    {
        if (_ink is { } k) _live.Remove(k.Id);
        _ink = null; _erased = null; _lineStart = null; _blinderStart = null; _laserPage = null; _drag = null; _lasso = null; Draft = null;
        WetChanged?.Invoke();
    }

    /// <summary>Deletes the selection (one undo step).</summary>
    public void DeleteSelected()
    {
        var objs = Selected.Select(_model.Get).Where(o => o is not null).Select(o => o!).ToList();
        if (objs.Count == 0) return;
        _model.Commit(objs.Select(o => new Change(o.Id, null)).ToList(), true, objs.Select(o => new Change(o.Id, o)).ToList());
        Select([]);
    }

    private static double _lastZ;

    /// <summary>Date.now() for z order, strictly increasing so objects made in the same millisecond keep their order.</summary>
    public static double NowZ()
    {
        double z = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (z <= _lastZ) z = _lastZ + 1;
        _lastZ = z;
        return z;
    }
}
