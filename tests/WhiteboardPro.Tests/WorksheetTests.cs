using System.Text.Json.Nodes;
using WhiteboardPro.Core.Worksheets;

namespace WhiteboardPro.Tests;

public class WorksheetTests
{
    [Fact]
    public void ParsesTheApiShapesAndRoundTripsQuestions()
    {
        var w = Worksheet.From(JsonNode.Parse("""{"id":"w1","title":"Fractions","method":"text","pages":[{"w":842,"h":595,"url":"https://x/1.jpg"}],"questions":[{"number":"3","parts":["a","b"],"pieces":[{"page":0,"x":0.1,"y":0.2,"w":0.3,"h":0.4}]}]}""")!.AsObject());
        Assert.Equal("Insert question 3 (a, b)", w.Questions[0].InsertLabel);
        Assert.Equal(842, w.Pages[0].W);
        var back = Question.From(JsonNode.Parse(w.Questions[0].ToJson().ToJsonString())!);
        Assert.Equal(w.Questions[0].Pieces, back.Pieces);
        Assert.Equal("Insert question 4", new Question("4", [], []).InsertLabel);
        var row = WorksheetRow.From(JsonNode.Parse("""{"id":"w1","title":"T","questions":3,"pages":2,"createdAt":"2026-03-04T09:07:00Z"}""")!);
        Assert.Equal("3 questions · 2 pages · Uploaded 4 Mar 2026, 09:07", row.Detail(TimeZoneInfo.Utc));
    }

    [Fact]
    public void BoxEditorStaysOnThePage()
    {
        var p = new Piece(0, 0.5, 0.5, 0.4, 0.4);
        Assert.Equal(new Piece(0, 0.6, 0.6, 0.4, 0.4), p.Move(0.3, 0.3));
        Assert.Equal(new Piece(0, 0, 0, 0.4, 0.4), p.Move(-0.9, -0.9));
        var tl = p.DragTopLeft(0.5, 0.5); // can't cross the other corner
        Assert.Equal(0.88, tl.X, 9);
        Assert.Equal(0.02, tl.W, 9);
        Assert.Equal(new Piece(0, 0.5, 0.5, 0.5, 0.02), p.DragBottomRight(0.5, -0.9) with { W = Math.Round(p.DragBottomRight(0.5, -0.9).W, 9), H = Math.Round(p.DragBottomRight(0.5, -0.9).H, 9) });
    }

    [Fact]
    public void StacksPiecesLikeCropQuestion()
    {
        var (w, h, parts) = WorksheetMath.Stack([new Piece(0, 0.5, 0, 0.5, 0.25), new Piece(1, 0, 0.5, 0.25, 0.5)], _ => (1000, 800));
        Assert.Equal((500, 200 + 12 + 400), (w, h));
        Assert.Equal((0, 500.0, 0.0, 500.0, 200.0, 0.0), parts[0]);
        Assert.Equal(212, parts[1].Dy);
        Assert.Equal("my worksheet 3", WorksheetMath.TitleFrom("my-worksheet__3.PDF"));
        Assert.Equal(1800.0 / 1191, WorksheetMath.RenderScale(1191, 842), 9); // A3: the 1800 px cap
        Assert.Equal(2, WorksheetMath.RenderScale(300, 200));
    }
}
