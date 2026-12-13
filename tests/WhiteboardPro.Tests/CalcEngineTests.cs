using System.Text.Json.Nodes;
using Jint;
using WhiteboardPro.Core.Calculator;

namespace WhiteboardPro.Tests;

public class CalcEngineTests
{
    private static readonly CalcEngine Calc = new();

    /// <summary>The website's own engine.test.ts (bundled with a vitest stand-in) passes under Jint.</summary>
    [Fact]
    public void TheWebsitesEngineTestsPassUnderJint()
    {
        var js = new Engine();
        js.Execute(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "engine-tests.js")));
        var results = JsonNode.Parse(js.Evaluate("JSON.stringify(globalThis.__engineTestResults)").AsString())!.AsArray();
        Assert.True(results.Count >= 30, $"only {results.Count} tests ran");
        var failed = results.Where(r => r!["ok"]!.GetValue<bool>() == false).Select(r => $"{r!["name"]}: {r["error"]}").ToList();
        Assert.True(failed.Count == 0, string.Join("\n", failed));
    }

    [Fact]
    public void PressesKeysThroughTheJsonStateLikeAPupilsDevice()
    {
        var s = Calc.Initial();
        Assert.True(Calc.IsCalcState(s));
        Assert.False(Calc.IsCalcState(JsonNode.Parse("""{"v":1}""")));
        foreach (var k in new[] { "n1", "n2", "add", "n3", "eq" })
            s = Calc.Press(JsonNode.Parse(s.ToJsonString())!.AsObject(), k); // survives the wire round trip
        Assert.Equal(15, s["value"]!.GetValue<double>());
        Assert.Equal("15", Calc.OutText(s["outs"]![0]!));
        Assert.Equal(5, s["keys"]!.AsArray().Count);
        Assert.Equal("george", s["keys"]![0]!["by"]!.GetValue<string>());
        Assert.Empty(CalcEngine.ClearKeys(s)["keys"]!.AsArray());
    }

    [Fact]
    public void ExposesTheKeyLayoutAndViewHelpers()
    {
        Assert.Contains(Calc.Keys, k => k!["id"]!.GetValue<string>() == "shift");
        Assert.Equal(2, Calc.Arity["⟦"]);
        var s = Calc.Press(Calc.Initial(), "frac");
        var b = Calc.TemplateBounds(s["tokens"]!.AsArray(), 0)!;
        Assert.Equal(2, Calc.FieldsOf(b).Count);
        Assert.Equal(1, Calc.CursorIndex(s));
        Assert.Null(Calc.MenuView(Calc.Initial()));
        Assert.NotNull(Calc.MenuView(Calc.Press(Calc.Initial(), "mode")));
    }
}

public class SharedCalculatorTests
{
    [Fact]
    public void SyncsWithPupilsBothWays()
    {
        var model = new WhiteboardPro.Core.Board.BoardModel(new RecordingSync());
        model.Load(JsonNode.Parse("""{"sessionId":"s","pages":[{"id":"p1","bg":"grid"}],"currentPage":"p1","objects":[]}""")!.AsObject());
        var live = new WhiteboardPro.Core.Board.LiveStore();
        var room = new WhiteboardPro.Core.Realtime.Classroom(model, live, new WhiteboardPro.Core.Board.BoardEditor(model, live, new WhiteboardPro.Core.Board.LaserStore(() => 0)), null, "c-{participantId}", a => a(), () => 0);
        room.SetParticipants([new() { Id = "a", Status = "accepted" }, new() { Id = "b", Status = "accepted" }]);
        var sent = new Dictionary<string, List<JsonObject>> { ["a"] = new(), ["b"] = new() };
        foreach (var id in sent.Keys) { var l = sent[id]; room.Attach(id, m => l.Add((JsonObject)m.DeepClone())); }
        var calc = new SharedCalculator(room, new CalcEngine());

        calc.Toggle();
        Assert.Equal(["calcon", "calc"], sent["a"].Select(m => m["t"]!.GetValue<string>()));
        Assert.True(sent["a"][0]["docked"]!.GetValue<bool>());
        calc.Press("n7");
        Assert.Equal(["7"], sent["b"].Last()["view"]!["tokens"]!.AsArray().Select(t => t!.GetValue<string>()));

        // A pupil presses a key on their copy: everyone else gets it, the sender doesn't.
        var theirs = calc.Engine.Press(calc.State, "n1", "pupil");
        sent["a"].Clear(); sent["b"].Clear();
        room.OnMessage("a", new JsonObject { ["t"] = "calc", ["view"] = theirs });
        Assert.Equal(2, calc.State["tokens"]!.AsArray().Count);
        Assert.Empty(sent["a"]);
        Assert.Single(sent["b"]);
        room.OnMessage("a", JsonNode.Parse("""{"t":"calc","view":{"v":1}}""")!.AsObject()); // not a calculator
        Assert.Equal(2, calc.State["tokens"]!.AsArray().Count);
    }
}
