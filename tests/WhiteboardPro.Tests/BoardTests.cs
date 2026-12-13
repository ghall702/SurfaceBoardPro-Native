using System.Text.Json.Nodes;
using WhiteboardPro.Core.Board;

namespace WhiteboardPro.Tests;

internal sealed class RecordingSync : IBoardSync
{
    public readonly List<JsonObject> Sent = new();
    public readonly List<string> Writes = new();
    public void Broadcast(JsonObject m) => Sent.Add(m);
    public void SaveObjects(IReadOnlyList<Obj> ups) => Writes.Add("save:" + string.Join(",", ups.Select(o => o.Id)));
    public void DeleteObjects(IReadOnlyList<string> ids) => Writes.Add("del:" + string.Join(",", ids));
    public void SavePages(IReadOnlyList<Page> pages, string? cur) => Writes.Add($"pages:{pages.Count}:{cur}");
    public void SetCurrentPage(string id) => Writes.Add("page:" + id);
    public void ResyncAfterSave() => Writes.Add("resync");
    public IEnumerable<string> Types => Sent.Select(m => m["t"]!.GetValue<string>());
}

public class BoardTests
{
    private static (BoardModel Model, BoardEditor Editor, RecordingSync Sync, LiveStore Live) Make()
    {
        var sync = new RecordingSync();
        var model = new BoardModel(sync);
        model.Load(JsonNode.Parse("""{"sessionId":"s","pages":[{"id":"p1","bg":"grid"},{"id":"p2","bg":"lined"}],"currentPage":"p1","objects":[]}""")!.AsObject());
        var live = new LiveStore();
        var editor = new BoardEditor(model, live, new LaserStore(() => 0));
        return (model, editor, sync, live);
    }

    private static Pt P(double x, double y, double p = 0.5) => new(x, y, p);

    [Fact]
    public void PenStrokeStreamsToPupilsThenCommitsOnce()
    {
        var (m, e, s, live) = Make();
        e.Down("p1", 10, 10, 0.4, 1000);
        Assert.Single(live.All);
        e.Move([P(12, 11), P(14, 12)], 1010);
        e.Move([P(30, 20)], 1035); // >30 ms since the last flush
        e.Up(1040);
        var inks = s.Sent.Where(x => x["t"]!.GetValue<string>() == "ink").ToList();
        Assert.True(inks.Count >= 2);
        Assert.True(inks[^1]["end"]!.GetValue<bool>());
        Assert.Equal("pro", inks[0]["owner"]!.GetValue<string>());
        Assert.Contains("obj", s.Types);
        var stroke = m.ForPage("p1").Single();
        Assert.Equal(4, stroke.Pts!.Count);
        Assert.Equal(0.4, stroke.Pts[0].P);
        Assert.Equal(["save:" + stroke.Id], s.Writes);
        Assert.Empty(live.All);
        Assert.True(m.CanUndo);
    }

    [Fact]
    public void HoldingStillSnapsAWobblyLineStraight_UnlessTurnedOff()
    {
        foreach (var straighten in new[] { true, false })
        {
            var (m, e, s, _) = Make();
            e.Straighten = straighten;
            e.Down("p1", 0, 0, 0.5, 0);
            for (int i = 1; i <= 20; i++) e.Move([P(i * 10, i % 2 * 3)], i * 10);
            e.Tick(200 + Shapes.HoldMs - 1);
            e.Tick(200 + Shapes.HoldMs + 1); // held still for 600 ms
            e.Move([P(250, 5)], 900);       // keeps following the pen as a straight line
            e.Up(950);
            var o = m.ForPage("p1").Single();
            if (straighten)
            {
                Assert.Equal(2, o.Pts!.Count);
                Assert.Equal((250.0, 5.0), (o.Pts[1].X, o.Pts[1].Y));
                Assert.True(s.Sent.Last(x => x["t"]!.GetValue<string>() == "ink")["reset"]!.GetValue<bool>());
            }
            else Assert.Equal(22, o.Pts!.Count);
        }
    }

    [Fact]
    public void HighlighterIsFiveTimesWiderAndMarked()
    {
        var (m, e, _, _) = Make();
        e.Tool = Tool.Highlighter; e.Width = 4;
        e.Down("p1", 0, 0, 0.5, 0); e.Move([P(50, 0)], 10); e.Up(20);
        var o = m.ForPage("p1").Single();
        Assert.Equal((20.0, true, "#fde047"), (o.Width!.Value, o.Hl!.Value, o.Color));
    }

    [Fact]
    public void PatternPenStrokesContinueTheColourCycle()
    {
        var (m, e, _, _) = Make();
        e.Color = "pattern:rainbow";
        e.Down("p1", 0, 0, 0.5, 0); e.Move([P(40, 0)], 10); e.Up(20);
        e.Down("p1", 0, 50, 0.5, 30); e.Move([P(10, 50)], 40); e.Up(50);
        var colors = m.ForPage("p1").Select(o => o.Color).ToList();
        Assert.Equal(["pattern:rainbow@0", "pattern:rainbow@40"], colors);
    }

    [Fact]
    public void ShapesToolTurnsALoopIntoAnEllipse()
    {
        var (m, e, s, _) = Make();
        e.Tool = Tool.Shapes;
        var pts = Enumerable.Range(0, 41).Select(i => P(200 + 80 * Math.Cos(i / 40.0 * Math.PI * 2), 200 + 80 * Math.Sin(i / 40.0 * Math.PI * 2))).ToList();
        e.Down("p1", pts[0].X, pts[0].Y, 0.5, 0);
        e.Move(pts.Skip(1).ToList(), 10);
        e.Up(20);
        var o = m.ForPage("p1").Single();
        Assert.Equal(("shape", "ellipse"), (o.Kind, o.Shape));
        Assert.True(s.Sent.Last(x => x["t"]!.GetValue<string>() == "ink")["discard"]!.GetValue<bool>());
    }

    [Fact]
    public void EraserRubsOutStrokesButNotPicturesAsOneUndoStep()
    {
        var (m, e, s, _) = Make();
        m.Commit([
            new Change("a", Obj.Parse("""{"id":"a","page":"p1","kind":"stroke","z":1,"pts":[[0,0,0.5],[100,0,0.5]],"color":"#000","width":2}""")),
            new Change("b", Obj.Parse("""{"id":"b","page":"p1","kind":"stroke","z":2,"pts":[[0,50,0.5],[100,50,0.5]],"color":"#000","width":2}""")),
            new Change("i", Obj.Parse("""{"id":"i","page":"p1","kind":"image","z":3,"x":0,"y":0,"w":200,"h":200,"src":"data:x"}""")),
        ]);
        s.Writes.Clear();
        e.Down("p1", 50, 2, 0.5, 0, StrokeIntent.Eraser); // the pen's eraser end
        e.Move([P(50, 25), P(50, 49)], 10);
        e.Up(20);
        Assert.Equal(["i"], m.ForPage("p1").Select(o => o.Id));
        Assert.Equal(Tool.Pen, e.Tool); // the selected tool didn't change
        Assert.Single(s.Writes, w => w.StartsWith("del:"));
        Assert.True(m.Undo());
        Assert.Equal(3, m.ForPage("p1").Count);
    }

    [Fact]
    public void EraserRubsOutAPupilsStrokeStillBeingDrawn()
    {
        var (m, e, s, live) = Make();
        live.Add("kid1", "p1", [P(0, 0), P(100, 0)], "#000", 2, false, owner: "pupil-1");
        e.Down("p1", 50, 1, 0.5, 0, StrokeIntent.Eraser);
        e.Up(5);
        Assert.Empty(live.All);
        Assert.True(e.WasErasedLive("kid1"));
        Assert.Contains("del:kid1", s.Writes);
    }

    [Fact]
    public void UndoRedoRestoreBothSides()
    {
        var (m, e, s, _) = Make();
        e.Down("p1", 0, 0, 0.5, 0); e.Move([P(50, 50)], 10); e.Up(20);
        var id = m.ForPage("p1").Single().Id;
        e.Tool = Tool.Select;
        e.Down("p1", 25, 25, 0.5, 30); e.Move([P(125, 25)], 40); e.Up(50); // drag it 100 right
        Assert.Equal(100, m.Get(id)!.Pts![0].X);
        m.Undo();
        Assert.Equal(0, m.Get(id)!.Pts![0].X);
        m.Undo();
        Assert.Null(m.Get(id));
        Assert.Contains("del:" + id, s.Writes);
        m.Redo(); m.Redo();
        Assert.Equal(100, m.Get(id)!.Pts![0].X);
        Assert.False(m.CanRedo);
    }

    [Fact]
    public void LassoSelectsWhatItSurrounds_AndTappingAPictureSelectsIt()
    {
        var (m, e, _, _) = Make();
        m.Commit([
            new Change("a", Obj.Parse("""{"id":"a","page":"p1","kind":"stroke","z":1,"pts":[[10,10,0.5],[20,20,0.5]],"color":"#000","width":2}""")),
            new Change("i", Obj.Parse("""{"id":"i","page":"p1","kind":"image","z":3,"x":300,"y":300,"w":200,"h":200}""")),
        ]);
        e.Tool = Tool.Select;
        e.Down("p1", 0, 0, 0.5, 0); e.Move([P(40, 0), P(40, 40), P(0, 40), P(0, 1)], 10); e.Up(20);
        Assert.Equal(["a"], e.Selected);
        e.Down("p1", 350, 350, 0.5, 30); e.Up(40);
        Assert.Equal(["i"], e.Selected);
        Assert.True(e.KeepAspect);
    }

    [Fact]
    public void LinesBlindersAndTextBoxes()
    {
        var (m, e, _, _) = Make();
        e.Tool = Tool.Line; e.Down("p1", 0, 0, 0.5, 0); e.Move([P(2, 2)], 5); e.Up(10); // too short
        Assert.Empty(m.ForPage("p1"));
        e.Down("p1", 0, 0, 0.5, 0); e.Move([P(100, 50)], 5); e.Up(10);
        Assert.Equal("line", m.ForPage("p1").Single().Shape);
        e.Tool = Tool.Blinder; e.Down("p1", 10, 10, 0.5, 0); e.Move([P(210, 110)], 5); e.Up(10);
        Assert.Equal(("blinder", "#0f172a", 200.0), (m.ForPage("p1")[1].Kind, m.ForPage("p1")[1].Color, m.ForPage("p1")[1].W!.Value));
        Obj? editing = null; e.EditText += o => editing = o;
        e.Tool = Tool.Text; e.Down("p1", 100, 100, 0.5, 0); e.Up(5);
        Assert.Equal((100.0, 88.0, 24.0), (editing!.X!.Value, editing.Y!.Value, editing.Size!.Value));
        Assert.Equal(Tool.Select, e.Tool);
    }

    [Fact]
    public void DrawingOnAnotherPageMakesItCurrent_AndPagesSave()
    {
        var (m, e, s, _) = Make();
        e.Down("p2", 0, 0, 0.5, 0); e.Up(1);
        Assert.Equal("p2", m.CurrentPage);
        Assert.Contains(s.Sent, x => x["t"]!.GetValue<string>() == "page" && x["current"]!.GetValue<string>() == "p2");
        Assert.Contains("page:p2", s.Writes);
        var np = m.AddPage("dots");
        Assert.Equal(["p1", "p2", np], m.Pages.Select(p => p.Id));
        Assert.Contains($"pages:3:{np}", s.Writes);
        m.SetCurrentQuietly("p2");
        Assert.True(m.DeletePage());
        Assert.Equal("p1", m.CurrentPage);
        Assert.Empty(m.ForPage("p2"));
    }

    [Fact]
    public void ImagesResyncAfterSaving_AndTravelWithoutThePicture()
    {
        var (m, _, s, _) = Make();
        m.Commit([new Change("i", Obj.Parse("""{"id":"i","page":"p1","kind":"image","z":3,"x":0,"y":0,"w":2,"h":2,"src":"data:big"}"""))]);
        Assert.Equal(["save:i", "resync"], s.Writes);
        Assert.Null(s.Sent.Single()["objs"]![0]!["src"]);
    }

    [Fact]
    public void FitPagesUsesTheScreenShape()
    {
        var (m, _, _, _) = Make();
        m.FitPages(2880.0 / 1920);
        Assert.Equal((1354.0, 903.0), (m.Pages[0].Width, m.Pages[0].Height));
        m.FitPages(2.0);
        Assert.Equal((1588.0, 794.0), (m.Pages[0].Width, m.Pages[0].Height));
        m.FitPages(null);
        Assert.Null(m.Pages[0].W);
    }
}

public class LayoutTests
{
    private static List<Page> Pages(int n) => Enumerable.Range(1, n).Select(i => new Page { Id = "p" + i }).ToList();

    [Fact]
    public void FitsTheCurrentPageBetweenTheControls()
    {
        var l = new BoardLayout();
        l.Update(Pages(3), "p1", 1600, 1000);
        Assert.Equal(Math.Min((1600 - 112) / 1354.0, (1000 - 136) / 794.0), l.Scale, 9);
        var r = l.ScreenRect(0);
        Assert.Equal(68, r.Y);
        Assert.Equal((1600 - r.W) / 2, r.X, 9);
        Assert.Equal(r.Bottom + 12, l.ScreenRect(1).Y, 9);
        l.Update(Pages(1), "p1", 5000, 3000);
        Assert.Equal(1.5, l.Scale); // never above 150%
    }

    [Fact]
    public void ConvertsBetweenScreenAndPage()
    {
        var l = new BoardLayout();
        l.Update(Pages(3), "p1", 1600, 1000);
        l.ScrollBy(0, 400);
        var (sx, sy) = l.ToScreen("p2", 100, 200);
        var (px, py) = l.ToPage("p2", sx, sy);
        Assert.Equal((100.0, 200.0), (Math.Round(px, 9), Math.Round(py, 9)));
        Assert.Equal("p2", l.PageAt(sx, sy));
        Assert.Null(l.PageAt(5, 5));
    }

    [Fact]
    public void ZoomKeepsThePointUnderTheCursor()
    {
        var pages = Pages(2);
        var l = new BoardLayout();
        l.Update(pages, "p1", 1600, 1000);
        var before = l.ToPage("p1", 800, 400);
        l.ZoomTo(2, 800, 400, pages, "p1");
        Assert.Equal(2, l.Zoom);
        var after = l.ToPage("p1", 800, 400);
        Assert.Equal(before.X, after.X, 6);
        Assert.Equal(before.Y, after.Y, 6);
        l.ZoomTo(99, 0, 0, pages, "p1");
        Assert.Equal(4, l.Zoom);
    }

    [Fact]
    public void FollowViewIsNullWhenTheWholePageShows()
    {
        var pages = Pages(1);
        var l = new BoardLayout();
        l.Update(pages, "p1", 1600, 1000);
        Assert.Null(l.VisibleRect("p1"));
        l.ZoomTo(3, 800, 500, pages, "p1");
        var v = l.VisibleRect("p1");
        Assert.NotNull(v);
        Assert.True(v!.Value.W < 1354 && v.Value.H < 794);
    }

    [Fact]
    public void CentresAPage()
    {
        var pages = Pages(5);
        var l = new BoardLayout();
        l.Update(pages, "p1", 1600, 1000);
        l.CenterOn("p4");
        Assert.Equal("p4", l.PageAtMiddle());
    }
}

public class BoardActionTests
{
    private static (BoardModel M, RecordingSync S) Make(string objects = "[]")
    {
        var s = new RecordingSync();
        var m = new BoardModel(s);
        m.Load(JsonNode.Parse($$"""{"sessionId":"s","pages":[{"id":"p1","bg":"grid"},{"id":"p2","bg":"grid"}],"currentPage":"p1","objects":{{objects}}}""")!.AsObject());
        return (m, s);
    }

    [Fact]
    public void PdfPagesReplaceABlankCurrentPage()
    {
        var (m, _) = Make();
        var first = m.InsertPicturePages(["data:a", "data:b"]);
        Assert.Equal(3, m.Pages.Count);
        Assert.Equal(first, m.Pages[0].Id);
        Assert.Equal(("plain", "data:a"), (m.Pages[0].Bg, m.Pages[0].Img));
        Assert.Equal("p2", m.Pages[2].Id);
        Assert.Equal(first, m.CurrentPage);
    }

    [Fact]
    public void PdfPagesGoAfterAPageWithWorkOnIt()
    {
        var (m, _) = Make("""[{"id":"k","page":"p1","kind":"stroke","z":1,"pts":[[1,1,0.5]],"color":"#000","width":2}]""");
        m.InsertPicturePages(["data:a"]);
        Assert.Equal(["p1", m.CurrentPage, "p2"], m.Pages.Select(p => p.Id));
    }

    [Fact]
    public void PasteNudgesOnTheSamePageButNotElsewhere()
    {
        var (m, _) = Make("""[{"id":"s","page":"p1","kind":"shape","shape":"rect","z":1,"x":10,"y":10,"w":5,"h":5,"color":"#000","width":2,"owner":"pupil"},{"id":"i","page":"p1","kind":"image","z":2,"x":0,"y":0,"w":5,"h":5,"src":"data:x"}]""");
        var clip = new BoardClipboard();
        Assert.False(clip.Copy([]));
        Assert.True(clip.Copy([m.Get("s")!, m.Get("i")!]));
        var same = clip.PasteOnto("p1", 100);
        Assert.Equal((34.0, 34.0), (same[0].Xv, same[0].Yv));
        Assert.Equal(("pro", 100.0, 101.0), (same[0].Owner, same[0].Z, same[1].Z));
        Assert.StartsWith("k", same[0].Id);
        Assert.StartsWith("i", same[1].Id);
        Assert.Equal("data:x", same[1].Src);
        var other = clip.PasteOnto("p2", 200);
        Assert.Equal((10.0, "p2"), (other[0].Xv, other[0].Page));
    }
}
