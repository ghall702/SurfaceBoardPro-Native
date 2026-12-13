using WhiteboardPro.Core.Board;
using static WhiteboardPro.Core.Ink.PerfectFreehand;

namespace WhiteboardPro.Core.Ink;

/// <summary>How the website turns a stroke's points into an outline (core.ts strokePath).</summary>
public static class InkStyle
{
    public const double HighlighterAlpha = 0.35;
    public const string PatternFallback = "#111827";

    public static bool HasPressure(IReadOnlyList<Pt> pts)
    {
        foreach (var p in pts) if (p.P is { } v && v != 0.5 && v > 0) return true;
        return false;
    }

    public static StrokeOptions OptionsFor(IReadOnlyList<Pt> pts, double width, bool hl, bool last = true)
    {
        // A two-point (straightened) line is always complete.
        if (pts.Count == 2) last = true;
        return new StrokeOptions
        {
            Size = width * (hl ? 1 : 1.6),
            Thinning = hl ? 0 : 0.55,
            Smoothing = 0.55,
            Streamline = 0.4,
            SimulatePressure = !HasPressure(pts) && !hl,
            Last = last,
            CapStart = true,
            CapEnd = true,
        };
    }

    public static List<Vec2> Outline(IReadOnlyList<Pt> pts, double width, bool hl, bool last = true)
    {
        var input = new InputPoint[pts.Count];
        for (int i = 0; i < pts.Count; i++) input[i] = new InputPoint(pts[i].X, pts[i].Y, pts[i].P);
        return GetStroke(input, OptionsFor(pts, width, hl, last));
    }

    /// <summary>
    /// The outline as the website draws it: move to the first point, then quadratic curves through each
    /// point to the midpoint of the next, then close. Calls (cx, cy, x, y) for every curve.
    /// </summary>
    public static void TracePath(List<Vec2> outline, Action<double, double> moveTo, Action<double, double, double, double> quadTo)
    {
        if (outline.Count == 0) return;
        moveTo(outline[0].X, outline[0].Y);
        for (int i = 1; i < outline.Count; i++)
        {
            var (a, b) = (outline[i - 1], outline[i]);
            quadTo(a.X, a.Y, (a.X + b.X) / 2, (a.Y + b.Y) / 2);
        }
    }
}

public sealed record PatternPen(string Id, string Label, double Period, bool Sparkle, string[] Stops);

/// <summary>core.ts pattern pens: colours run along the stroke and loop; "pattern:&lt;id&gt;@&lt;start&gt;".</summary>
public static class Patterns
{
    public static readonly PatternPen[] Pens =
    [
        new("rainbow", "Rainbow pen", 150, true, ["#dc2626", "#f97316", "#eab308", "#16a34a", "#0ea5e9", "#2563eb", "#7c3aed", "#db2777", "#dc2626"]),
        new("green", "Green pattern pen", 120, true, ["#065f46", "#16a34a", "#84cc16", "#16a34a", "#065f46"]),
        new("lavender", "Lavender galaxy pen", 170, true, ["#9d2f8f", "#5b4a8b", "#3f3d6e", "#5aa6b5", "#5b4a8b", "#9d2f8f"]),
        new("mint", "Mint galaxy pen", 170, true, ["#5fb3b8", "#9ad7c0", "#c9e8d8", "#9aa0b4", "#5fb3b8"]),
        new("galaxy", "Galaxy pen", 170, true, ["#1e1b4b", "#6d28d9", "#db2777", "#2563eb", "#1e1b4b"]),
        new("gold", "Gold pen", 120, true, ["#92400e", "#f59e0b", "#fde68a", "#f59e0b", "#92400e"]),
    ];

    public static (byte R, byte G, byte B) Hex(string c) =>
        (Convert.ToByte(c.Substring(1, 2), 16), Convert.ToByte(c.Substring(3, 2), 16), Convert.ToByte(c.Substring(5, 2), 16));

    /// <summary>Colour at distance d along the stroke (JS Math.round semantics).</summary>
    public static (byte R, byte G, byte B) ColorAt(PatternPen pen, double d)
    {
        double t = JsMod(JsMod(d, pen.Period) + pen.Period, pen.Period) / pen.Period * (pen.Stops.Length - 1);
        int i = (int)Math.Floor(t);
        double f = t - i;
        var a = Hex(pen.Stops[i]);
        var b = Hex(pen.Stops[Math.Min(i + 1, pen.Stops.Length - 1)]);
        static byte Mix(byte x, byte y, double f) => (byte)Math.Floor(x + (y - x) * f + 0.5);
        return (Mix(a.R, b.R, f), Mix(a.G, b.G, f), Mix(a.B, b.B, f));
    }

    private static double JsMod(double a, double b) => a % b; // C# % on doubles matches JS (sign of dividend)

    public static (PatternPen Pen, double Start)? Parse(string? color)
    {
        if (color is null || !color.StartsWith("pattern:", StringComparison.Ordinal)) return null;
        var rest = color[8..];
        var at = rest.IndexOf('@');
        var id = at < 0 ? rest : rest[..at];
        var pen = Pens.FirstOrDefault(p => p.Id == id);
        if (pen is null) return null;
        double start = 0;
        if (at >= 0 && double.TryParse(rest[(at + 1)..], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var s) && double.IsFinite(s)) start = s;
        return (pen, start);
    }

    public static string Base(string color) { var at = color.IndexOf('@'); return at < 0 ? color : color[..at]; }

    public static bool IsPattern(string? color) => color?.StartsWith("pattern:", StringComparison.Ordinal) == true;

    /// <summary>Remembers where this device's last stroke of each pattern pen ended (persisted in settings).</summary>
    public sealed class Continuation(Dictionary<string, double>? saved = null)
    {
        public Dictionary<string, double> Next { get; } = saved ?? new();

        public string StrokeColor(string color)
        {
            if (Parse(color) is null) return color;
            var b = Base(color);
            return $"{b}@{Math.Floor((Next.TryGetValue(b, out var d) ? d : 0) + 0.5).ToString(System.Globalization.CultureInfo.InvariantCulture)}";
        }

        public void Advance(string color, IReadOnlyList<Pt> pts)
        {
            if (Parse(color) is not { } pat) return;
            double d = pat.Start;
            for (int i = 1; i < pts.Count; i++) d += Hypot(pts[i].X - pts[i - 1].X, pts[i].Y - pts[i - 1].Y);
            Next[Base(color)] = d % pat.Pen.Period;
        }
    }

    /// <summary>Deterministic sparkle for a point, or null when this point has none.</summary>
    public static (double X, double Y, double R, double Alpha)? Sparkle(Pt p, double width)
    {
        double h = Math.Sin(p.X * 12.9898 + p.Y * 78.233) * 43758.5453;
        h -= Math.Floor(h);
        if (h > 0.6) return null;
        double r = width * (0.12 + h * 0.3), ox = (h - 0.22) * width * 1.6, oy = ((h * 7) % 1 - 0.5) * width * 1.4;
        return (p.X + ox, p.Y + oy, r, h < 0.15 ? 0.95 : 0.6);
    }
}
