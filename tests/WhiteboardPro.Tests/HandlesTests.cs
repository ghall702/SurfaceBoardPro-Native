using WhiteboardPro.Core.Board;

namespace WhiteboardPro.Tests;

public class HandlesTests
{
    private static Obj Rect(double rot = 0) => Obj.Parse($$"""{"id":"s","page":"p","kind":"shape","shape":"rect","z":1,"x":100,"y":100,"w":200,"h":100,"rot":{{rot}},"color":"#000","width":2}""");

    [Fact]
    public void ResizingTheRightEdgeKeepsTheLeftEdgeStill()
    {
        var o = Handles.Resize(Rect(), 1, 0, 50, 30, keepAspect: false);
        Assert.Equal((100.0, 100.0, 250.0, 100.0), (o.Xv, o.Yv, o.Wv, o.Hv));
        var k = Handles.Resize(Rect(), 1, 0, 50, 0, keepAspect: true);
        Assert.Equal((250.0, 125.0), (k.Wv, k.Hv));
        var corner = Handles.Resize(Rect(), 1, 1, 100, 10, keepAspect: true);
        Assert.Equal((300.0, 150.0), (corner.Wv, corner.Hv)); // larger of the two growths wins
        var tiny = Handles.Resize(Rect(), -1, 0, 500, 0, keepAspect: false);
        Assert.Equal(10, tiny.Wv);
        Assert.Equal(290, tiny.Xv, 9); // right edge still at 300
    }

    [Fact]
    public void ResizesInTheObjectsRotatedFrame()
    {
        // Rotated 90°: dragging the "right" handle moves along the screen's y axis.
        var o = Handles.Resize(Rect(Math.PI / 2), 1, 0, 0, 40, keepAspect: false);
        Assert.Equal(240, o.Wv, 9);
        Assert.Equal(100, o.Hv, 9);
        Assert.Equal(200 - 120, o.Xv, 9); // centre moved 20 down: cx 200, cy 170
        Assert.Equal(170 - 50, o.Yv, 9);
    }

    [Fact]
    public void RotationSnapsToFifteenDegrees()
    {
        var o = Handles.Rotate(Rect(), 300 + 100, 150); // straight right of centre → 90°
        Assert.Equal(Math.PI / 2, o.RotV, 9);
        var near = Handles.Rotate(Rect(), 200 + 100 * Math.Cos(-0.03), 150 + 100 * Math.Sin(-0.03) - 0); // just above horizontal
        Assert.Equal(Math.PI / 2, near.RotV, 9);
        var free = Handles.Rotate(Rect(), 200 + 100 * Math.Cos(0.2), 150 + 100 * Math.Sin(0.2));
        Assert.Equal(0.2 + Math.PI / 2, free.RotV, 9);
    }

    [Fact]
    public void LineEndsAndGroupScale()
    {
        var line = Obj.Parse("""{"id":"l","page":"p","kind":"shape","shape":"line","z":1,"x":10,"y":10,"w":100,"h":0,"color":"#000","width":2}""");
        Assert.True(Handles.IsLine(line));
        var start = Handles.MoveLineEnd(line, -1, 5, 5);
        Assert.Equal((15.0, 15.0, 95.0, -5.0), (start.Xv, start.Yv, start.Wv, start.Hv));
        var end = Handles.MoveLineEnd(line, 1, 5, 5);
        Assert.Equal((10.0, 10.0, 105.0, 5.0), (end.Xv, end.Yv, end.Wv, end.Hv));

        var scaled = Handles.ScaleGroup([Rect()], 200, 100);
        Assert.Equal((100.0, 100.0, 400.0, 200.0), (scaled[0].Xv, scaled[0].Yv, Math.Round(scaled[0].Wv, 9), Math.Round(scaled[0].Hv, 9)));
        Assert.Equal(0.1 * 200, Handles.ScaleGroup([Rect()], -190, -95)[0].Wv, 9);
    }

    [Fact]
    public void TextBoxesGrowToFitTheirLines()
    {
        var t = Obj.Parse("""{"id":"t","page":"p","kind":"text","z":1,"x":0,"y":0,"w":320,"h":40,"text":"","size":24,"color":"#000"}""");
        Assert.Equal(40, Handles.TextHeight(t, "one"));
        Assert.Equal(3 * 30 + 8, Handles.TextHeight(t, "a\nb\nc"));
        Assert.False(Handles.HasHandles(Obj.Parse("""{"id":"i","page":"p","kind":"image","z":1,"x":0,"y":0,"w":5,"h":5,"src":"x","locked":true}""")));
    }
}
