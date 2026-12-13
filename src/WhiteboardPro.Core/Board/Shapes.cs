using static WhiteboardPro.Core.Ink.PerfectFreehand;

namespace WhiteboardPro.Core.Board;

/// <summary>core.ts shape recognition and hold-to-straighten.</summary>
public static class Shapes
{
    /// <summary>How long the pen must stay still before a wobbly line snaps straight (ms).</summary>
    public const int HoldMs = 600;
    /// <summary>Movement (page px) that still counts as holding.</summary>
    public const double HoldTolerance = 3;

    private static List<(double X, double Y)> Dp(List<(double X, double Y)> pts, double eps)
    {
        if (pts.Count < 3) return pts;
        double max = 0; int idx = 0;
        var (a, b) = (pts[0], pts[^1]);
        for (int i = 1; i < pts.Count - 1; i++)
        {
            double d = Geometry.DistSeg(pts[i].X, pts[i].Y, a.X, a.Y, b.X, b.Y);
            if (d > max) { max = d; idx = i; }
        }
        if (max <= eps) return [a, b];
        var left = Dp(pts.GetRange(0, idx + 1), eps);
        var right = Dp(pts.GetRange(idx, pts.Count - idx), eps);
        left.RemoveAt(left.Count - 1);
        left.AddRange(right);
        return left;
    }

    /// <summary>A straight two-point line if the stroke is roughly straight, otherwise null.</summary>
    public static List<Pt>? StraightLine(IReadOnlyList<Pt> pts)
    {
        if (pts.Count < 2) return null;
        var (a, b) = (pts[0], pts[^1]);
        double len = Hypot(b.X - a.X, b.Y - a.Y);
        if (len < 25) return null;
        double max = 0;
        foreach (var p in pts) max = Math.Max(max, Geometry.DistSeg(p.X, p.Y, a.X, a.Y, b.X, b.Y));
        if (max > Math.Max(6, len * 0.1)) return null;
        double sum = 0;
        foreach (var p in pts) sum += p.P ?? 0.5;
        double pr = sum / pts.Count;
        return [new Pt(a.X, a.Y, pr), new Pt(b.X, b.Y, pr)];
    }

    public static Obj? Recognize(IReadOnlyList<Pt> pts, string color, double width, string page, double z)
    {
        if (pts.Count < 4) return null;
        double x0 = pts.Min(p => p.X), y0 = pts.Min(p => p.Y), x1 = pts.Max(p => p.X), y1 = pts.Max(p => p.Y);
        double w = x1 - x0, h = y1 - y0, diag = Hypot(w, h);
        if (diag < 12) return null;
        Obj Make(string shape, double x, double y, double ww, double hh, List<double[]>? poly = null) => new()
        {
            Id = Ids.New("s"), Page = page, Z = z, Kind = ObjKind.Shape, Color = color, Width = width,
            Shape = shape, X = x, Y = y, W = ww, H = hh, Poly = poly,
        };
        var (first, last) = (pts[0], pts[^1]);
        bool closed = Hypot(first.X - last.X, first.Y - last.Y) < diag * 0.22;
        var xy = pts.Select(p => (p.X, p.Y)).ToList();
        if (!closed)
        {
            var simp = Dp(xy, diag * 0.06);
            if (simp.Count == 2) return Make(ShapeKind.Line, first.X, first.Y, last.X - first.X, last.Y - first.Y);
            double total = 0;
            var segs = new List<double>();
            for (int i = 1; i < simp.Count; i++) { double l = Hypot(simp[i].X - simp[i - 1].X, simp[i].Y - simp[i - 1].Y); segs.Add(l); total += l; }
            if (segs[0] > total * 0.6 && simp.Count <= 5) return Make(ShapeKind.Arrow, simp[0].X, simp[0].Y, simp[1].X - simp[0].X, simp[1].Y - simp[0].Y);
            double straightness = Hypot(last.X - first.X, last.Y - first.Y) / total;
            if (straightness > 0.92) return Make(ShapeKind.Line, first.X, first.Y, last.X - first.X, last.Y - first.Y);
            return null;
        }
        double cx = (x0 + x1) / 2, cy = (y0 + y1) / 2;
        double hw = w / 2 != 0 ? w / 2 : 1, hh2 = h / 2 != 0 ? h / 2 : 1;
        var rs = pts.Select(p => Hypot((p.X - cx) / hw, (p.Y - cy) / hh2)).ToList();
        double mean = rs.Sum() / rs.Count;
        double sd = Math.Sqrt(rs.Sum(r => Math.Pow(r - mean, 2)) / rs.Count);
        var ring = new List<(double X, double Y)>(xy) { xy[0] };
        var s2 = Dp(ring, diag * 0.09);
        if (s2.Count > 2 && Hypot(s2[0].X - s2[^1].X, s2[0].Y - s2[^1].Y) < diag * 0.15) s2.RemoveAt(s2.Count - 1);
        bool square = Math.Abs(w - h) < Math.Max(w, h) * 0.18;
        if (s2.Count == 3)
        {
            double ww = w != 0 ? w : 1, hhh = h != 0 ? h : 1;
            return Make(ShapeKind.Triangle, x0, y0, w, h, s2.Select(p => new[] { (p.X - x0) / ww, (p.Y - y0) / hhh }).ToList());
        }
        if (sd / mean < 0.13 || s2.Count > 5)
        {
            double s = square ? Math.Max(w, h) : 0;
            return square ? Make(ShapeKind.Ellipse, cx - s / 2, cy - s / 2, s, s) : Make(ShapeKind.Ellipse, x0, y0, w, h);
        }
        if (s2.Count is 4 or 5)
        {
            double s = Math.Max(w, h);
            return square ? Make(ShapeKind.Rect, cx - s / 2, cy - s / 2, s, s) : Make(ShapeKind.Rect, x0, y0, w, h);
        }
        return null;
    }
}
