using static WhiteboardPro.Core.Ink.PerfectFreehand;

namespace WhiteboardPro.Core.Board;

public readonly record struct Box(double X, double Y, double W, double H)
{
    public double CX => X + W / 2;
    public double CY => Y + H / 2;
    public double Right => X + W;
    public double Bottom => Y + H;
    public bool Intersects(Box o) => X <= o.Right && o.X <= Right && Y <= o.Bottom && o.Y <= Bottom;
    public static Box Union(IEnumerable<Box> boxes)
    {
        double a = double.PositiveInfinity, b = double.PositiveInfinity, c = double.NegativeInfinity, d = double.NegativeInfinity;
        foreach (var x in boxes) { a = Math.Min(a, x.X); b = Math.Min(b, x.Y); c = Math.Max(c, x.Right); d = Math.Max(d, x.Bottom); }
        return double.IsInfinity(a) ? default : new Box(a, b, c - a, d - b);
    }
}

/// <summary>core.ts geometry: bounding boxes, hit testing, lasso, move and scale.</summary>
public static class Geometry
{
    public static Box BBox(Obj o)
    {
        if (o.IsStroke)
        {
            double a = double.PositiveInfinity, b = double.PositiveInfinity, c = double.NegativeInfinity, d = double.NegativeInfinity;
            foreach (var p in o.Pts ?? []) { a = Math.Min(a, p.X); b = Math.Min(b, p.Y); c = Math.Max(c, p.X); d = Math.Max(d, p.Y); }
            double pad = o.Wd / 2;
            return new Box(a - pad, b - pad, c - a + pad * 2, d - b + pad * 2);
        }
        double x = Math.Min(o.Xv, o.Xv + o.Wv), y = Math.Min(o.Yv, o.Yv + o.Hv);
        return new Box(x, y, Math.Abs(o.Wv), Math.Abs(o.Hv));
    }

    public static double DistSeg(double px, double py, double ax, double ay, double bx, double by)
    {
        double dx = bx - ax, dy = by - ay;
        double l = dx * dx + dy * dy;
        double t = l != 0 ? ((px - ax) * dx + (py - ay) * dy) / l : 0;
        t = Math.Max(0, Math.Min(1, t));
        return Hypot(px - ax - t * dx, py - ay - t * dy);
    }

    public static (double X, double Y) Unrotate(Obj o, double x, double y)
    {
        var b = BBox(o);
        double r = -o.RotV;
        if (r == 0) return (x, y);
        double cx = b.CX, cy = b.CY, c = Math.Cos(r), s = Math.Sin(r);
        return (cx + (x - cx) * c - (y - cy) * s, cy + (x - cx) * s + (y - cy) * c);
    }

    public static bool HitTest(Obj o, double x, double y, double tol = 8)
    {
        if (o.IsStroke)
        {
            var pts = o.Pts ?? [];
            double t = tol + o.Wd / 2;
            if (pts.Count == 1) return Hypot(pts[0].X - x, pts[0].Y - y) < t;
            for (int i = 1; i < pts.Count; i++) if (DistSeg(x, y, pts[i - 1].X, pts[i - 1].Y, pts[i].X, pts[i].Y) < t) return true;
            return false;
        }
        if (o.Kind == ObjKind.Shape && o.Shape is ShapeKind.Line or ShapeKind.Arrow)
            return DistSeg(x, y, o.Xv, o.Yv, o.Xv + o.Wv, o.Yv + o.Hv) < tol + o.Wd;
        var (ux, uy) = Unrotate(o, x, y);
        var bb = BBox(o);
        return ux >= bb.X - tol && ux <= bb.Right + tol && uy >= bb.Y - tol && uy <= bb.Bottom + tol;
    }

    public static bool PointInPoly(double x, double y, IReadOnlyList<(double X, double Y)> poly)
    {
        bool inside = false;
        for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
        {
            var (xi, yi) = poly[i];
            var (xj, yj) = poly[j];
            if ((yi > y) != (yj > y) && x < (xj - xi) * (y - yi) / (yj - yi) + xi) inside = !inside;
        }
        return inside;
    }

    /// <summary>Strokes count when ≥40% of sampled points are inside (or some are and the middle is); others by centre. Locked images never.</summary>
    public static bool InLasso(Obj o, IReadOnlyList<(double X, double Y)> poly)
    {
        if (o.Kind == ObjKind.Image && o.Locked == true) return false;
        if (o.IsStroke)
        {
            var pts = o.Pts ?? [];
            if (pts.Count == 0) return false;
            int step = Math.Max(1, pts.Count / 24);
            int n = 0, hit = 0;
            for (int i = 0; i < pts.Count; i += step) { n++; if (PointInPoly(pts[i].X, pts[i].Y, poly)) hit++; }
            if ((double)hit / n >= 0.4) return true;
            var sb = BBox(o);
            return hit > 0 && PointInPoly(sb.CX, sb.CY, poly);
        }
        var b = BBox(o);
        return PointInPoly(b.CX, b.CY, poly);
    }

    public static Obj Translate(Obj o, double dx, double dy)
    {
        var c = o.Clone();
        if (o.IsStroke) c.Pts = o.Pts!.Select(p => new Pt(p.X + dx, p.Y + dy, p.P ?? 0.5)).ToList();
        else { c.X = o.Xv + dx; c.Y = o.Yv + dy; }
        return c;
    }

    public static Obj Scale(Obj o, double ax, double ay, double k)
    {
        var c = o.Clone();
        if (o.IsStroke)
        {
            c.Pts = o.Pts!.Select(p => new Pt(ax + (p.X - ax) * k, ay + (p.Y - ay) * k, p.P ?? 0.5)).ToList();
            c.Width = Math.Max(1, o.Wd * k);
            return c;
        }
        c.X = ax + (o.Xv - ax) * k; c.Y = ay + (o.Yv - ay) * k; c.W = o.Wv * k; c.H = o.Hv * k;
        if (o.Width is { } w) c.Width = Math.Max(1, w * k);
        return c;
    }
}
