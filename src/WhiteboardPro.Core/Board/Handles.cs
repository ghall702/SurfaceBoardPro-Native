namespace WhiteboardPro.Core.Board;

/// <summary>
/// The selection handles' maths from pro-board.tsx (SelectionBox and MultiBox): resize in the object's own
/// rotated frame, rotate with a 15° snap, move a line's ends, and scale a group from its top-left.
/// Deltas are in page units.
/// </summary>
public static class Handles
{
    /// <summary>The eight resize handles, clockwise from top-left, as (hx, hy) in −1..1.</summary>
    public static readonly (int X, int Y)[] Resize8 = [(-1, -1), (0, -1), (1, -1), (1, 0), (1, 1), (0, 1), (-1, 1), (-1, 0)];

    public static bool IsLine(Obj o) => o.Kind == ObjKind.Shape && o.Shape is ShapeKind.Line or ShapeKind.Arrow;

    /// <summary>Strokes and locked pictures only get a dashed outline, no handles.</summary>
    public static bool HasHandles(Obj o) => !o.IsStroke && !(o.Kind == ObjKind.Image && o.Locked == true);

    public static Obj Resize(Obj orig, int hx, int hy, double dx, double dy, bool keepAspect)
    {
        var ob = Geometry.BBox(orig);
        double cx = ob.X + ob.W / 2, cy = ob.Y + ob.H / 2;
        double r = orig.RotV, c = Math.Cos(-r), s = Math.Sin(-r);
        double lx = dx * c - dy * s, ly = dx * s + dy * c;
        double w = Math.Max(10, ob.W + hx * lx), h = Math.Max(10, ob.H + hy * ly);
        if (keepAspect && hx != 0 && hy != 0) { var k = Math.Max(w / ob.W, h / ob.H); w = ob.W * k; h = ob.H * k; }
        else if (keepAspect && hx != 0) h = ob.H * (w / ob.W);
        else if (keepAspect && hy != 0) w = ob.W * (h / ob.H);
        double sx = hx * (w - ob.W) / 2, sy = hy * (h - ob.H) / 2;
        double gx = sx * Math.Cos(r) - sy * Math.Sin(r), gy = sx * Math.Sin(r) + sy * Math.Cos(r);
        var next = orig.Clone();
        next.X = cx + gx - w / 2; next.Y = cy + gy - h / 2; next.W = w; next.H = h;
        return next;
    }

    /// <summary>Rotation so the handle above the box points at (px, py) on the page; snaps to 15° when within ~3°.</summary>
    public static Obj Rotate(Obj orig, double px, double py)
    {
        var ob = Geometry.BBox(orig);
        double a = Math.Atan2(py - (ob.Y + ob.H / 2), px - (ob.X + ob.W / 2)) + Math.PI / 2;
        double step = Math.PI / 12, snap = Math.Round(a / step, MidpointRounding.AwayFromZero) * step;
        if (Math.Abs(a - snap) < 0.05) a = snap;
        var next = orig.Clone();
        next.Rot = a;
        return next;
    }

    /// <summary>Drags one end of a line or arrow (hx &lt; 0 is the start).</summary>
    public static Obj MoveLineEnd(Obj orig, int hx, double dx, double dy)
    {
        var next = orig.Clone();
        if (hx < 0) { next.X = orig.Xv + dx; next.Y = orig.Yv + dy; next.W = orig.Wv - dx; next.H = orig.Hv - dy; }
        else { next.W = orig.Wv + dx; next.H = orig.Hv + dy; }
        return next;
    }

    /// <summary>The group's bounds (MultiBox).</summary>
    public static Box GroupBox(IEnumerable<Obj> objs) => Box.Union(objs.Select(Geometry.BBox));

    /// <summary>Drag the group's bottom-right corner: everything scales from the top-left by the diagonal's growth (at least 0.1).</summary>
    public static List<Obj> ScaleGroup(IReadOnlyList<Obj> objs, double dx, double dy)
    {
        var b = GroupBox(objs);
        double d0 = Math.Sqrt(b.W * b.W + b.H * b.H);
        if (d0 == 0) d0 = 1;
        double k = Math.Max(0.1, Math.Sqrt((b.W + dx) * (b.W + dx) + (b.H + dy) * (b.H + dy)) / d0);
        return objs.Select(o => Geometry.Scale(o, b.X, b.Y, k)).ToList();
    }

    /// <summary>The text editor grows the box to fit its lines (never shrinks it).</summary>
    public static double TextHeight(Obj t, string text) =>
        Math.Max(t.Hv, text.Split('\n').Length * (t.Size ?? 24) * 1.25 + 8);
}
