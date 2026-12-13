using System.Text.Json.Nodes;
using WhiteboardPro.Core.Ink;

namespace WhiteboardPro.Tests;

/// <summary>Compares the C# port with outlines produced by the real perfect-freehand 1.2.3 npm package.</summary>
public class PerfectFreehandTests
{
    public static IEnumerable<object[]> Cases() =>
        JsonNode.Parse(TestUtil.Fixture("perfect-freehand.json"))!.AsArray().Select(c => new object[] { c!["name"]!.GetValue<string>() });

    private static JsonObject Case(string name) =>
        JsonNode.Parse(TestUtil.Fixture("perfect-freehand.json"))!.AsArray().Single(c => c!["name"]!.GetValue<string>() == name)!.AsObject();

    internal static StrokeOptions Options(JsonObject? o)
    {
        o ??= [];
        double D(string k, double def) => o[k] is JsonValue v ? v.GetValue<double>() : def;
        bool Bo(JsonNode? n, bool def) => n is JsonValue v ? v.GetValue<bool>() : def;
        return new StrokeOptions
        {
            Size = D("size", 16), Thinning = D("thinning", 0.5), Smoothing = D("smoothing", 0.5), Streamline = D("streamline", 0.5),
            SimulatePressure = Bo(o["simulatePressure"], true), Last = Bo(o["last"], false),
            CapStart = Bo(o["start"]?["cap"], true), CapEnd = Bo(o["end"]?["cap"], true),
            TaperStart = o["start"]?["taper"] is JsonValue ts ? ts.GetValue<double>() : 0,
            TaperEnd = o["end"]?["taper"] is JsonValue te ? te.GetValue<double>() : 0,
        };
    }

    internal static List<InputPoint> Points(JsonArray pts) =>
        pts.Select(p => p!.AsArray()).Select(a => new InputPoint(a[0]!.GetValue<double>(), a[1]!.GetValue<double>(), a.Count > 2 ? a[2]!.GetValue<double>() : null)).ToList();

    [Theory]
    [MemberData(nameof(Cases))]
    public void MatchesTheJavaScriptPackage(string name)
    {
        var c = Case(name);
        var expected = c["out"]!.AsArray().Select(p => (X: p![0]!.GetValue<double>(), Y: p[1]!.GetValue<double>())).ToList();
        var actual = PerfectFreehand.GetStroke(Points(c["pts"]!.AsArray()), Options(c["opts"] as JsonObject));
        Assert.Equal(expected.Count, actual.Count);
        for (int i = 0; i < expected.Count; i++)
        {
            Assert.True(Math.Abs(expected[i].X - actual[i].X) < 1e-9 && Math.Abs(expected[i].Y - actual[i].Y) < 1e-9,
                $"{name} point {i}: expected ({expected[i].X}, {expected[i].Y}) got ({actual[i].X}, {actual[i].Y})");
        }
    }

    [Fact]
    public void CoversEnoughCases() => Assert.True(Cases().Count() >= 20);
}
