using System.Text.Json.Nodes;
using WhiteboardPro.Core.Board;

namespace WhiteboardPro.Tests;

public class ObjTests
{
    [Fact]
    public void EveryKindRoundTripsExactly_IncludingFieldsThisAppDoesNotKnow()
    {
        foreach (var n in JsonNode.Parse(TestUtil.Fixture("objects.json"))!.AsArray())
        {
            var o = Obj.FromNode(n!);
            var back = JsonNode.Parse(o.ToJson());
            Assert.True(JsonNode.DeepEquals(n, back), $"{n!.ToJsonString()}\n!=\n{back!.ToJsonString()}");
        }
    }

    [Fact]
    public void ReadsTypedFields()
    {
        var all = JsonNode.Parse(TestUtil.Fixture("objects.json"))!.AsArray().Select(n => Obj.FromNode(n!)).ToList();
        Assert.Equal(1733990000001, all[0].Z);
        Assert.Equal(0.42, all[0].Pts![0].P);
        Assert.Null(all[2].Pts![0].P);
        Assert.Equal(0.5, all[2].Pts![0].Pressure);
        Assert.True(all[2].Hl);
        Assert.Equal("triangle", all[4].Shape);
        Assert.Equal("Hello £ café ✓\n2 + 2 = 4 \"quoted\"", all[6].Text);
        Assert.Contains("£ café ✓", all[6].ToJson()); // not \u-escaped
        Assert.True(all[7].Locked);
        Assert.NotNull(all[11].Extra);
    }

    [Fact]
    public void ImagesTravelWithoutTheirPictureOverRealtime()
    {
        var img = Obj.Parse("""{"id":"i1","page":"p1","kind":"image","z":8,"x":0,"y":0,"w":640,"h":480,"src":"data:x"}""");
        var wire = img.StripForWire();
        Assert.Null(wire.Src);
        Assert.Equal("data:x", img.Src);
        var stroke = Obj.Parse("""{"id":"s","page":"p","kind":"stroke","z":1,"pts":[[1,2,0.5]],"color":"#000","width":2}""");
        Assert.Same(stroke, stroke.StripForWire());
    }

    [Fact]
    public void RoundsLikeTheWebsite()
    {
        Assert.Equal(new Pt(10.2, 3.5, 0.13), Obj.Round(10.2499, 3.45, 0.125));
        Assert.Equal(new Pt(-1.2, 0, 1), Obj.Round(-1.24, 0.04, 0.999));
    }

    [Fact]
    public void PagesRoundTripAndDefaultToTheWebsitesSize()
    {
        const string json = """{"id":"p1","bg":"lined","color":"#fef9c3","w":1800,"h":794,"img":"data:image/jpeg;base64,AA","extra":1}""";
        var p = System.Text.Json.JsonSerializer.Deserialize<Page>(json, ObjJson.Options)!;
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(json), JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(p, ObjJson.Options))));
        var d = new Page { Id = "x" };
        Assert.Equal((1354.0, 794.0), (d.Width, d.Height));
        Assert.Equal("""{"id":"x","bg":"grid"}""", System.Text.Json.JsonSerializer.Serialize(d, ObjJson.Options));
    }

    [Fact]
    public void IdsLookLikeTheWebsites()
    {
        var id = Ids.New("s");
        Assert.Matches("^s[0-9a-z]{12}$", id);
        Assert.NotEqual(id, Ids.New("s"));
        Assert.Equal("lpx", Ids.ToBase36(28149)); // 21·36² + 25·36 + 33
    }
}
