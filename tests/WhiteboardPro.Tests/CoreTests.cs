using System.Text.Json.Nodes;
using WhiteboardPro.Core.Board;
using WhiteboardPro.Core.Ink;

namespace WhiteboardPro.Tests;

/// <summary>Geometry, shape recognition and pattern pens against outputs of the website's own core.ts.</summary>
public class CoreTests
{
    private static readonly JsonObject F = JsonNode.Parse(TestUtil.Fixture("core.json"))!.AsObject();

    private static List<Pt> Pts(JsonNode n) => n.AsArray().Select(p => p!.AsArray()).Select(a => new Pt(a[0]!.GetValue<double>(), a[1]!.GetValue<double>(), a.Count > 2 && a[2] is not null ? a[2]!.GetValue<double>() : null)).ToList();
    private static void Near(double e, double a, string what) => Assert.True(Math.Abs(e - a) < 1e-9, $"{what}: expected {e}, got {a}");

    [Fact]
    public void StraightensLikeTheWebsite()
    {
        foreach (var c in F["straight"]!.AsArray())
        {
            var name = c!["name"]!.GetValue<string>();
            var got = Shapes.StraightLine(Pts(c["pts"]!));
            if (c["out"] is null) { Assert.True(got is null, name); continue; }
            var want = Pts(c["out"]!);
            Assert.NotNull(got);
            for (int i = 0; i < 2; i++) { Near(want[i].X, got![i].X, name); Near(want[i].Y, got[i].Y, name); Near(want[i].P!.Value, got[i].P!.Value, name); }
        }
    }

    [Fact]
    public void RecognisesTheSameShapes()
    {
        foreach (var c in F["shapes"]!.AsArray())
        {
            var name = c!["name"]!.GetValue<string>();
            var got = Shapes.Recognize(Pts(c["pts"]!), "#2563eb", 4, "p1", 7);
            if (c["out"] is null) { Assert.True(got is null, $"{name} should not be recognised, got {got?.Shape}"); continue; }
            Assert.NotNull(got);
            var want = c["out"]!.AsObject();
            var gotNode = got!.ToNode();
            gotNode.Remove("id");
            Assert.Equal(want["shape"]!.GetValue<string>(), got.Shape);
            foreach (var k in new[] { "x", "y", "w", "h" }) Near(want[k]!.GetValue<double>(), gotNode[k]!.GetValue<double>(), $"{name}.{k}");
            Assert.Equal(want.Select(kv => kv.Key).Order(), gotNode.Select(kv => kv.Key).Order());
            if (want["poly"] is JsonArray poly)
                for (int i = 0; i < poly.Count; i++) for (int j = 0; j < 2; j++) Near(poly[i]![j]!.GetValue<double>(), got.Poly![i][j], $"{name}.poly");
        }
    }

    [Fact]
    public void HitTestsBoxesAndScalesTheSame()
    {
        var probes = F["probes"]!.AsArray().Select(p => (X: p![0]!.GetValue<double>(), Y: p[1]!.GetValue<double>())).ToList();
        foreach (var c in F["hit"]!.AsArray())
        {
            var o = Obj.FromNode(c!["o"]!);
            Assert.Equal(c["hits"]!.AsArray().Select(n => n!.GetValue<int>()), probes.Select((p, i) => (p, i)).Where(x => Geometry.HitTest(o, x.p.X, x.p.Y)).Select(x => x.i));
            Assert.Equal(c["hits20"]!.AsArray().Select(n => n!.GetValue<int>()), probes.Select((p, i) => (p, i)).Where(x => Geometry.HitTest(o, x.p.X, x.p.Y, 20)).Select(x => x.i));
        }
        foreach (var c in F["bbox"]!.AsArray())
        {
            var b = Geometry.BBox(Obj.FromNode(c!["o"]!));
            var w = c["out"]!;
            Near(w["x"]!.GetValue<double>(), b.X, "x"); Near(w["y"]!.GetValue<double>(), b.Y, "y"); Near(w["w"]!.GetValue<double>(), b.W, "w"); Near(w["h"]!.GetValue<double>(), b.H, "h");
        }
        foreach (var c in F["scale"]!.AsArray())
        {
            var got = Geometry.Scale(Obj.FromNode(c!["o"]!), 10, 20, 1.7).ToNode();
            var want = c["out"]!.AsObject();
            Assert.Equal(want.Select(kv => kv.Key).Order(), got.Select(kv => kv.Key).Order());
            AssertJsonNear(want, got);
        }
    }

    private static void AssertJsonNear(JsonNode? want, JsonNode? got)
    {
        switch (want)
        {
            case JsonObject o: foreach (var kv in o) AssertJsonNear(kv.Value, got![kv.Key]); break;
            case JsonArray a: Assert.Equal(a.Count, got!.AsArray().Count); for (int i = 0; i < a.Count; i++) AssertJsonNear(a[i], got[i]); break;
            case JsonValue v when v.TryGetValue<double>(out var d): Near(d, got!.GetValue<double>(), "value"); break;
            default: Assert.True(JsonNode.DeepEquals(want, got)); break;
        }
    }

    [Fact]
    public void LassoesTheSameObjects()
    {
        var objs = F["hit"]!.AsArray().Select(c => Obj.FromNode(c!["o"]!)).ToList();
        foreach (var c in F["lasso"]!.AsArray())
        {
            var poly = c!["poly"]!.AsArray().Select(p => (p![0]!.GetValue<double>(), p[1]!.GetValue<double>())).ToList();
            Assert.Equal(c["ids"]!.AsArray().Select(n => n!.GetValue<string>()), objs.Where(o => Geometry.InLasso(o, poly)).Select(o => o.Id));
        }
    }

    [Fact]
    public void PatternColoursAndSparklesMatch()
    {
        foreach (var c in F["pattern"]!.AsArray())
        {
            if (c!["parse"] is JsonValue s)
            {
                var p = Patterns.Parse(s.GetValue<string>());
                if (c["out"] is null) Assert.Null(p);
                else { Assert.Equal(c["out"]!["id"]!.GetValue<string>(), p!.Value.Pen.Id); Assert.Equal(c["out"]!["start"]!.GetValue<double>(), p.Value.Start); }
                continue;
            }
            var pen = Patterns.Pens.Single(x => x.Id == c["pen"]!.GetValue<string>());
            var (r, g, b) = Patterns.ColorAt(pen, c["d"]!.GetValue<double>());
            Assert.Equal(c["out"]!.GetValue<string>(), $"rgb({r},{g},{b})");
        }
        foreach (var c in F["sparkle"]!.AsArray())
        {
            var got = Patterns.Sparkle(new Pt(c!["x"]!.GetValue<double>(), c["y"]!.GetValue<double>()), 6);
            if (c["out"] is null) { Assert.Null(got); continue; }
            var w = c["out"]!.AsArray().Select(n => n!.GetValue<double>()).ToArray();
            Near(w[0], got!.Value.X, "sx"); Near(w[1], got.Value.Y, "sy"); Near(w[2], got.Value.R, "sr"); Near(w[3], got.Value.Alpha, "sa");
        }
    }

    [Fact]
    public void PatternStrokesCarryOnWhereTheLastEnded()
    {
        var c = new Patterns.Continuation();
        Assert.Equal("pattern:rainbow@0", c.StrokeColor("pattern:rainbow"));
        c.Advance("pattern:rainbow@0", [new Pt(0, 0), new Pt(30, 40), new Pt(30, 140)]); // 150 long → wraps to 0? no: 150 % 150 = 0
        Assert.Equal("pattern:rainbow@0", c.StrokeColor("pattern:rainbow@99"));
        c.Advance("pattern:rainbow@10", [new Pt(0, 0), new Pt(0, 52.6)]);
        Assert.Equal("pattern:rainbow@63", c.StrokeColor("pattern:rainbow"));
        Assert.Equal("#2563eb", c.StrokeColor("#2563eb"));
    }

    [Fact]
    public void InkOptionsFollowTheWebsite()
    {
        var mouse = new List<Pt> { new(0, 0, 0.5), new(5, 5, 0.5), new(9, 9, 0.5) };
        var pen = new List<Pt> { new(0, 0, 0.5), new(5, 5, 0.62), new(9, 9, 0.5) };
        Assert.True(InkStyle.OptionsFor(mouse, 4, false).SimulatePressure);
        Assert.False(InkStyle.OptionsFor(pen, 4, false).SimulatePressure);
        Assert.False(InkStyle.OptionsFor(mouse, 4, true).SimulatePressure);
        Assert.Equal(6.4, InkStyle.OptionsFor(mouse, 4, false).Size, 9);
        Assert.Equal(0, InkStyle.OptionsFor(mouse, 12, true).Thinning);
        Assert.True(InkStyle.OptionsFor(mouse.Take(2).ToList(), 4, false, last: false).Last);
        Assert.False(InkStyle.OptionsFor(mouse, 4, false, last: false).Last);
    }
}
