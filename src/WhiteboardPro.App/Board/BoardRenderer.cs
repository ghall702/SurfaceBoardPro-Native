using System.Numerics;
using System.Runtime.CompilerServices;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using Windows.UI;
using Colors = Microsoft.UI.Colors;
using WhiteboardPro.Core.Board;
using WhiteboardPro.Core.Ink;

namespace WhiteboardPro.App.Board;

/// <summary>
/// Draws pages and objects with Win2D exactly as core.ts draws them on a 2D canvas: perfect-freehand
/// outlines filled with the nonzero rule, pattern pens clipped to the ink, highlighters at 35% "multiply"
/// (drawn with a Min blend of the equivalent colour: identical over white and over other ink colours that
/// are darker), shapes with round caps, text wrapped by words at 1.25 line height.
/// </summary>
internal sealed class BoardRenderer(ImageCache images)
{
    public static readonly Color GridLine = Theme.Parse("#dbe4ee"), Lined = Theme.Parse("#cfdcec"), Margin = Theme.Parse("#f3b4b4"), Dot = Theme.Parse("#b9c6d4");
    private static readonly CanvasStrokeStyle Round = new() { StartCap = CanvasCapStyle.Round, EndCap = CanvasCapStyle.Round, LineJoin = CanvasLineJoin.Round, DashCap = CanvasCapStyle.Round };

    // Stroke outlines are cached per object instance (objects are immutable once committed).
    private readonly ConditionalWeakTable<Obj, CanvasGeometry> _geometry = new();
    private readonly Dictionary<string, (int Version, CanvasGeometry Geo)> _liveGeometry = new();
    private CanvasDevice? _device;

    public ImageCache Images => images;

    private void CheckDevice(CanvasDevice device)
    {
        if (ReferenceEquals(device, _device)) return;
        _device = device;
        _geometry.Clear();
        _liveGeometry.Clear();
    }

    public static Color Color(string? css, Color fallback)
    {
        if (string.IsNullOrEmpty(css) || css[0] != '#') return fallback;
        try { return Theme.Parse(css); } catch { return fallback; }
    }

    // ---- background ----

    public void DrawBackground(CanvasDrawingSession ds, Page page, CanvasDevice device)
    {
        float W = (float)page.Width, H = (float)page.Height;
        ds.FillRectangle(0, 0, W, H, Color(page.Color, Colors.White));
        if (page.Img is { } img)
        {
            var bmp = images.Get(device, img);
            if (bmp is not null)
            {
                var sz = bmp.Size;
                double k = Math.Min(W / sz.Width, H / sz.Height);
                float dw = (float)(sz.Width * k), dh = (float)(sz.Height * k);
                ds.DrawImage(bmp, new Windows.Foundation.Rect((W - dw) / 2, (H - dh) / 2, dw, dh), new Windows.Foundation.Rect(0, 0, sz.Width, sz.Height), 1, CanvasImageInterpolation.HighQualityCubic);
            }
            return;
        }
        float g = page.Bg == "big-grid" ? 56 : page.Bg == "small-grid" ? 20 : 28;
        // Canvas draws 1 px lines centred on integer coordinates, i.e. blurred across two pixels at 1x; match it.
        if (page.Bg is "grid" or "big-grid" or "small-grid")
        {
            for (float x = g; x < W; x += g) ds.DrawLine(x, 0, x, H, GridLine, 1);
            for (float y = g; y < H; y += g) ds.DrawLine(0, y, W, y, GridLine, 1);
        }
        else if (page.Bg == "lined")
        {
            for (float y = 70; y < H; y += 32) ds.DrawLine(0, y, W, y, Lined, 1);
            ds.DrawLine(80, 0, 80, H, Margin, 1);
        }
        else if (page.Bg == "dots")
        {
            for (float x = g; x < W; x += g) for (float y = g; y < H; y += g) ds.FillCircle(x, y, 1.3f, Dot);
        }
    }

    // ---- ink ----

    public static CanvasGeometry InkGeometry(ICanvasResourceCreator rc, IReadOnlyList<Pt> pts, double width, bool hl, bool last)
    {
        var outline = InkStyle.Outline(pts, width, hl, last);
        using var pb = new CanvasPathBuilder(rc);
        pb.SetFilledRegionDetermination(CanvasFilledRegionDetermination.Winding);
        if (outline.Count == 0) return CanvasGeometry.CreatePath(pb);
        bool open = false;
        InkStyle.TracePath(outline,
            (x, y) => { pb.BeginFigure((float)x, (float)y); open = true; },
            (cx, cy, x, y) => pb.AddQuadraticBezier(new Vector2((float)cx, (float)cy), new Vector2((float)x, (float)y)));
        if (open) pb.EndFigure(CanvasFigureLoop.Closed);
        return CanvasGeometry.CreatePath(pb);
    }

    public void DrawInk(CanvasDrawingSession ds, CanvasGeometry geo, IReadOnlyList<Pt> pts, string color, double width, bool hl)
    {
        var pat = Patterns.Parse(color);
        if (hl)
        {
            // multiply at 35%: dst × (1 − a(1 − c)) — a Min blend with that colour is the same over white.
            var c = Color(color, Colors.Yellow);
            static byte M(byte v) => (byte)Math.Round(255 - InkStyle.HighlighterAlpha * (255 - v));
            var old = ds.Blend;
            ds.Blend = CanvasBlend.Min;
            ds.FillGeometry(geo, Windows.UI.Color.FromArgb(255, M(c.R), M(c.G), M(c.B)));
            ds.Blend = old;
            return;
        }
        if (pat is { } p && pts.Count > 0) { DrawPattern(ds, p.Pen, pts, geo, width, p.Start); return; }
        ds.FillGeometry(geo, Patterns.IsPattern(color) ? Color(InkStyle.PatternFallback, Colors.Black) : Color(color, Colors.Black));
    }

    private static void DrawPattern(CanvasDrawingSession ds, PatternPen pen, IReadOnlyList<Pt> pts, CanvasGeometry clip, double width, double start)
    {
        using (ds.CreateLayer(1, clip))
        {
            float lw = (float)(width * 3 + 10);
            double d = start;
            if (pts.Count == 1)
            {
                var (r, g, b) = Patterns.ColorAt(pen, start);
                ds.FillGeometry(clip, Windows.UI.Color.FromArgb(255, r, g, b));
            }
            for (int i = 1; i < pts.Count; i++)
            {
                var (p, q) = (pts[i - 1], pts[i]);
                double seg = PerfectFreehand.Hypot(q.X - p.X, q.Y - p.Y);
                var (r, g, b) = Patterns.ColorAt(pen, d + seg / 2);
                ds.DrawLine((float)p.X, (float)p.Y, (float)q.X, (float)q.Y, Windows.UI.Color.FromArgb(255, r, g, b), lw, Round);
                d += seg;
            }
            if (pen.Sparkle)
                foreach (var p in pts)
                    if (Patterns.Sparkle(p, width) is { } s)
                        ds.FillCircle((float)s.X, (float)s.Y, (float)s.R, Windows.UI.Color.FromArgb((byte)Math.Round(s.Alpha * 255), 255, 255, 255));
        }
    }

    // ---- objects ----

    public void DrawObject(CanvasDrawingSession ds, CanvasDevice device, Obj o, double z = 1)
    {
        CheckDevice(device);
        switch (o.Kind)
        {
            case ObjKind.Stroke:
            {
                var pts = o.Pts ?? [];
                if (pts.Count == 0) return;
                if (!_geometry.TryGetValue(o, out var geo))
                {
                    geo = InkGeometry(device, pts, o.Wd, o.Hl == true, true);
                    _geometry.AddOrUpdate(o, geo);
                }
                DrawInk(ds, geo, pts, o.Color ?? "#111827", o.Wd, o.Hl == true);
                return;
            }
            case ObjKind.Blinder:
                WithRot(ds, o, b => ds.FillRectangle(b, Color(o.Color, Theme.Parse(BoardEditor.DefaultBlinder))));
                return;
            case ObjKind.Image:
            {
                if (o.Src is null) return;
                var bmp = images.Get(device, o.Src);
                if (bmp is null) return;
                WithRot(ds, o, b => ds.DrawImage(bmp, b, bmp.Bounds, 1, CanvasImageInterpolation.HighQualityCubic));
                return;
            }
            case ObjKind.Text:
                WithRot(ds, o, _ => DrawText(ds, o));
                return;
            default:
                WithRot(ds, o, b => DrawShape(ds, device, o, b));
                return;
        }
    }

    private static void WithRot(CanvasDrawingSession ds, Obj o, Action<Windows.Foundation.Rect> draw)
    {
        var b = Geometry.BBox(o);
        var rect = new Windows.Foundation.Rect(b.X, b.Y, b.W, b.H);
        if (o.RotV == 0) { draw(rect); return; }
        var old = ds.Transform;
        var c = new Vector2((float)b.CX, (float)b.CY);
        ds.Transform = Matrix3x2.CreateRotation((float)o.RotV, c) * old;
        draw(rect);
        ds.Transform = old;
    }

    private static void DrawShape(CanvasDrawingSession ds, CanvasDevice device, Obj o, Windows.Foundation.Rect b)
    {
        var color = Color(o.Color, Colors.Black);
        float w = (float)o.Wd;
        switch (o.Shape)
        {
            case ShapeKind.Rect:
                ds.DrawRectangle(b, color, w, Round);
                break;
            case ShapeKind.Ellipse:
                ds.DrawEllipse((float)(b.X + b.Width / 2), (float)(b.Y + b.Height / 2), (float)(b.Width / 2), (float)(b.Height / 2), color, w, Round);
                break;
            case ShapeKind.Triangle:
            {
                var poly = o.Poly ?? [[0.5, 0], [1, 1], [0, 1]];
                var pts = poly.Select(p => new Vector2((float)(b.X + p[0] * b.Width), (float)(b.Y + p[1] * b.Height))).ToArray();
                using var g = CanvasGeometry.CreatePolygon(device, pts);
                ds.DrawGeometry(g, color, w, Round);
                break;
            }
            default:
            {
                float x1 = (float)o.Xv, y1 = (float)o.Yv, x2 = (float)(o.Xv + o.Wv), y2 = (float)(o.Yv + o.Hv);
                ds.DrawLine(x1, y1, x2, y2, color, w, Round);
                if (o.Shape == ShapeKind.Arrow)
                {
                    double a = Math.Atan2(o.Hv, o.Wv), L = Math.Max(14, o.Wd * 4);
                    ds.DrawLine(x2, y2, (float)(x2 - L * Math.Cos(a - 0.45)), (float)(y2 - L * Math.Sin(a - 0.45)), color, w, Round);
                    ds.DrawLine(x2, y2, (float)(x2 - L * Math.Cos(a + 0.45)), (float)(y2 - L * Math.Sin(a + 0.45)), color, w, Round);
                }
                break;
            }
        }
    }

    // Text objects use the bundled Figtree, as on the website: Win2D loads "file#Family". If that ever fails on a
    // machine, fall back to Windows' UI font rather than failing to draw.
    private static readonly Lazy<string> TextFamily = new(() =>
    {
        var bundled = Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts", "Figtree.ttf") + "#Figtree";
        try
        {
            using var f = new CanvasTextFormat { FontFamily = bundled, FontSize = 12 };
            using var layout = new CanvasTextLayout(CanvasDevice.GetSharedDevice(), "Ag", f, 100, 100);
            _ = layout.LayoutBounds;
            return bundled;
        }
        catch (Exception e) { WhiteboardPro.Core.Diagnostics.Log.Warn($"Figtree font not loaded: {e.Message}"); return "Segoe UI"; }
    });

    public static CanvasTextFormat TextFormat(Obj o) => new()
    {
        FontFamily = TextFamily.Value,
        FontSize = (float)(o.Size ?? 24),
        FontWeight = o.Bold == true ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Normal,
        FontStyle = o.Italic == true ? Windows.UI.Text.FontStyle.Italic : Windows.UI.Text.FontStyle.Normal,
        WordWrapping = CanvasWordWrapping.NoWrap,
        VerticalAlignment = CanvasVerticalAlignment.Top,
    };

    /// <summary>core.ts wrapText: words wrapped to maxW (a word longer than the line is not broken).</summary>
    public static List<string> WrapText(ICanvasResourceCreator rc, CanvasTextFormat f, string text, double maxW)
    {
        var lines = new List<string>();
        foreach (var para in text.Split('\n'))
        {
            string line = "";
            foreach (var word in para.Split(' '))
            {
                var test = line.Length > 0 ? line + " " + word : word;
                if (line.Length > 0 && Measure(rc, f, test) > maxW) { lines.Add(line); line = word; }
                else line = test;
            }
            lines.Add(line);
        }
        return lines;
    }

    private static double Measure(ICanvasResourceCreator rc, CanvasTextFormat f, string s)
    {
        using var layout = new CanvasTextLayout(rc, s, f, float.MaxValue, float.MaxValue);
        return layout.LayoutBounds.Width;
    }

    private static void DrawText(CanvasDrawingSession ds, Obj o)
    {
        using var f = TextFormat(o);
        var size = o.Size ?? 24;
        var lines = WrapText(ds, f, o.Text ?? "", Math.Max(20, o.Wv));
        var color = Color(o.Color, Colors.Black);
        for (int i = 0; i < lines.Count; i++) ds.DrawText(lines[i], (float)o.Xv, (float)(o.Yv + i * size * 1.25), color, f);
    }

    // ---- live layers ----

    public void DrawLive(CanvasDrawingSession ds, CanvasDevice device, LiveInk li)
    {
        CheckDevice(device);
        if (li.Pts.Count == 0) return;
        if (!_liveGeometry.TryGetValue(li.Id, out var cached) || cached.Version != li.Version)
        {
            cached.Geo?.Dispose();
            cached = (li.Version, InkGeometry(device, li.Pts, li.Width, li.Hl, false));
            _liveGeometry[li.Id] = cached;
        }
        DrawInk(ds, cached.Geo, li.Pts, li.Color, li.Width, li.Hl);
    }

    /// <summary>Drops cached outlines of live ink that has finished.</summary>
    public void PruneLive(LiveStore live)
    {
        foreach (var id in _liveGeometry.Keys.Where(k => live.Get(k) is null).ToList())
        {
            _liveGeometry[id].Geo.Dispose();
            _liveGeometry.Remove(id);
        }
    }

    public static void DrawLaser(CanvasDrawingSession ds, LaserStore laser, string page)
    {
        double now = laser.Now;
        foreach (var t in laser.ForPage(page))
        {
            var c = Color(t.Color, Colors.Red);
            foreach (var p in t.Pts)
            {
                double age = now - p.T;
                if (age > LaserStore.Life) continue;
                float a = (float)(1 - age / LaserStore.Life);
                float r = 3 + 7 * a;
                using var brush = new CanvasRadialGradientBrush(ds,
                [
                    new CanvasGradientStop { Position = 0, Color = Windows.UI.Color.FromArgb((byte)(255 * a), c.R, c.G, c.B) },
                    new CanvasGradientStop { Position = 1, Color = Windows.UI.Color.FromArgb(0, 255, 255, 255) },
                ]) { Center = new Vector2((float)p.X, (float)p.Y), RadiusX = r, RadiusY = r };
                ds.FillCircle((float)p.X, (float)p.Y, r, brush);
            }
        }
    }

    public static void DrawLasso(CanvasDrawingSession ds, IReadOnlyList<(double X, double Y)> poly, float scale)
    {
        if (poly.Count < 2) return;
        using var pb = new CanvasPathBuilder(ds);
        pb.BeginFigure((float)poly[0].X, (float)poly[0].Y);
        for (int i = 1; i < poly.Count; i++) pb.AddLine((float)poly[i].X, (float)poly[i].Y);
        pb.EndFigure(CanvasFigureLoop.Open);
        using var g = CanvasGeometry.CreatePath(pb);
        ds.DrawGeometry(g, Theme.Parse("#64748b"), 1.5f / scale * scale, Round);
    }
}
