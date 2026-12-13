using WhiteboardPro.Core.Board;

namespace WhiteboardPro.Tests;


public class SplitLayoutTests
{
    [Fact]
    public void SplitShowsTheReferenceLeftAndTheCurrentPageRight()
    {
        var pages = new[] { new Page { Id = "a" }, new Page { Id = "b" }, new Page { Id = "c" } };
        var l = new BoardLayout { Split = "a" };
        l.Update(pages, "c", 1600, 900);
        Assert.Equal(Math.Min((800 - 48) / 1354.0, (900 - 136) / 794.0), l.Scale, 9);
        var left = l.ScreenRect("a");
        var right = l.ScreenRect("c");
        Assert.Equal(400, left.CX, 6);
        Assert.Equal(1200, right.CX, 6);
        Assert.True(l.ScreenRect("b").Bottom < 0);
        Assert.True(l.IsReadOnly("a"));
        Assert.Null(l.PageAt(left.CX, left.CY)); // can't draw on the reference
        Assert.Equal("c", l.PageAt(right.CX, right.CY));
        Assert.Equal("c", l.PageAtMiddle());
        l.Split = null;
        l.Update(pages, "c", 1600, 900);
        Assert.False(l.IsReadOnly("a"));
    }
}
