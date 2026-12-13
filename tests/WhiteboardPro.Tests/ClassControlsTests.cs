using System.Text.Json.Nodes;
using WhiteboardPro.Core.Api;
using WhiteboardPro.Core.Board;
using WhiteboardPro.Core.Realtime;

namespace WhiteboardPro.Tests;

public class HangmanTests
{
    [Fact]
    public void MasksAndCleansLikeTheWebsite()
    {
        Assert.Equal("_'_ _-_", Hangman.Mask("I'M A-B", []));
        Assert.Equal("ROCK 'N' ROLL", Hangman.CleanWord("  rock  'n'   roll!!1 "));
        Assert.Null(Hangman.CleanWord("123 ?"));
        Assert.Equal(40, Hangman.CleanWord(new string('a', 60))!.Length);
    }

    [Fact]
    public void ANewPersonStartsAfterTenMissesAndTheGameEndsWhenSolved()
    {
        var s = Hangman.NewGame("CAT");
        foreach (var l in "QWERYUIOPS") s = Hangman.Guess("CAT", s, l.ToString());
        Assert.Equal((0, 1), (s.Misses, s.Deaths));
        Assert.Same(s, Hangman.Guess("CAT", s, "Q")); // already tried
        Assert.Same(s, Hangman.Guess("CAT", s, "7"));
        s = Hangman.Guess("CAT", s, "c");
        s = Hangman.Guess("CAT", s, "A");
        Assert.Equal("CA_", s.Pattern);
        Assert.False(s.Done);
        s = Hangman.Guess("CAT", s, "T");
        Assert.True(s.Done);
        Assert.Same(s, Hangman.Guess("CAT", s, "Z"));
        Assert.Equal("CAT", Hangman.Reveal("CAT", Hangman.NewGame("CAT")).Pattern);
    }

    [Fact]
    public void RoundTripsTheSharedState()
    {
        var s = Hangman.Guess("DOG", Hangman.Guess("DOG", Hangman.NewGame("DOG"), "O"), "Z");
        var back = HmPublic.From(JsonNode.Parse(s.ToJson().ToJsonString()));
        Assert.Equal(s.Pattern, back!.Pattern);
        Assert.Equal(s.Wrong, back.Wrong);
        Assert.Equal(s.Guessed, back.Guessed);
        Assert.DoesNotContain("DOG", s.ToJson().ToJsonString()); // the answer never leaves this computer
    }
}

public class ClassControlsTests
{
    private sealed class FakeWrites : IClassroomWrites
    {
        public readonly List<string> Calls = new();
        public ApiResult Answer = new(200, new JsonObject { ["ok"] = true });
        private Task<ApiResult> Rec(string s) { Calls.Add(s); return Task.FromResult(Answer); }
        public Task<ApiResult> UpdateParticipant(string id, JsonObject patch) => Rec($"patch {id} {patch.ToJsonString()}");
        public Task<ApiResult> SetAllDrawing(bool canDraw) => Rec($"drawing {canDraw}");
        public Task<ApiResult> EyesOnMe(bool on) => Rec($"eyes {on}");
        public Task<ApiResult> Split(JsonObject split) => Rec($"split {split.ToJsonString()}");
        public Task<ApiResult> ScreenEvent(bool fit, int w, int h) => Rec($"screen {fit} {w} {h}");
    }

    private sealed class Rig
    {
        public readonly FakeWrites Api = new();
        public readonly Classroom Room;
        public readonly ClassControls C;
        public readonly Dictionary<string, List<JsonObject>> Sent = new();

        public Rig(string state, params Participant[] parts)
        {
            var model = new BoardModel(new RecordingSync());
            model.Load(JsonNode.Parse("""{"sessionId":"s","pages":[{"id":"p1","bg":"grid"}],"currentPage":"p1","objects":[]}""")!.AsObject());
            var live = new LiveStore();
            Room = new Classroom(model, live, new BoardEditor(model, live, new LaserStore(() => 0)), null, "wb-{participantId}", a => a(), () => 0);
            Room.SetParticipants(parts);
            foreach (var p in parts) { var l = Sent[p.Id] = new(); Room.Attach(p.Id, m => l.Add((JsonObject)m.DeepClone())); }
            C = new ClassControls(Room, Api, JsonNode.Parse(state)!.AsObject());
        }

        public IEnumerable<string> Kinds(string pid) => Sent[pid].Select(m => m["t"]!.GetValue<string>());
    }

    private static Participant P(string id, string status = "accepted") => new() { Id = id, Status = status, CanDraw = true, Device = "iPad" };
    private const string Modern = """{"allLocked":false,"eyesOnMe":false,"split":{"on":false,"src":null,"work":null,"tools":{"lasso":true,"protractor":false,"ruler":false,"hangmanTyping":false}}}""";

    [Fact]
    public void OldSessionsGetSafeStudentToolDefaultsOnce()
    {
        var r = new Rig("""{"split":{"on":false,"tools":{"lasso":true,"protractor":true,"ruler":true}}}""", P("a"));
        Assert.Equal(new StudentTools(), r.C.Tools);
        Assert.Single(r.Api.Calls, c => c.StartsWith("split "));
        var modern = new Rig(Modern, P("a"));
        Assert.True(modern.C.Tools.Lasso);
        Assert.Empty(modern.Api.Calls);
    }

    [Fact]
    public void AcceptingFollowsLockAllAndTellsThePupilToReadTheirPen()
    {
        var r = new Rig(Modern, P("a", "pending"));
        r.C.LockAll(true);
        Assert.Equal(["drawing False"], r.Api.Calls);
        r.C.Accept("a");
        Assert.Equal("""patch a {"status":"accepted","canDraw":false}""", r.Api.Calls[1]);
        Assert.Equal("accepted", r.Room.Participants.Single().Status);
        Assert.False(r.Room.Participants.Single().CanDraw);
        Assert.Contains("pen", r.Kinds("a"));
        r.C.Remove("a");
        Assert.Empty(r.Room.Participants);
    }

    [Fact]
    public void FailedWritesDontAnnounceAPenChange()
    {
        var r = new Rig(Modern, P("a"));
        r.Api.Answer = new ApiResult(400, null);
        r.C.Patch("a", new JsonObject { ["canErase"] = true });
        Assert.DoesNotContain("pen", r.Kinds("a"));
    }

    [Fact]
    public void EyesOnMeAndSplitAreBroadcastAndSaved()
    {
        var r = new Rig(Modern, P("a"));
        r.C.ToggleEyesOnMe();
        Assert.Equal("""{"t":"eyes","on":true}""", r.Sent["a"].Last().ToJsonString());
        r.C.ApplySplit(true, "hangman", "p1");
        Assert.True(r.C.StartHangman("cat"));
        var last = r.Sent["a"].Last();
        Assert.Equal("split", last["t"]!.GetValue<string>());
        Assert.Equal("___", last["split"]!["hm"]!["pattern"]!.GetValue<string>());
        Assert.Equal("hangman", last["split"]!["src"]!.GetValue<string>());
        Assert.Equal("CAT", r.C.HmWord);
        Assert.DoesNotContain(r.Api.Calls, c => c.Contains("CAT"));
    }

    [Fact]
    public void PupilGuessesNeedHangmanTypingAndSplitOnHangman()
    {
        var r = new Rig(Modern, P("a"));
        r.C.StartHangman("dog");
        var guess = JsonNode.Parse("""{"t":"hmguess","id":"o"}""")!.AsObject();
        r.Room.OnMessage("a", guess);
        Assert.Empty(r.C.Hm!.Guessed);
        r.C.SetTools(r.C.Tools with { HangmanTyping = true });
        r.C.ApplySplit(true, "hangman", "p1");
        r.Room.OnMessage("a", (JsonObject)guess.DeepClone());
        Assert.Equal(["O"], r.C.Hm!.Guessed);
    }

    [Fact]
    public void TracksPupilsToolOverlays()
    {
        var r = new Rig(Modern, P("a"));
        r.Room.OnMessage("a", JsonNode.Parse("""{"t":"toolstate","id":"ruler","on":true,"view":{"x":1,"y":2,"rot":0,"scale":1}}""")!.AsObject());
        r.Room.OnMessage("a", JsonNode.Parse("""{"t":"toolstate","id":"lasso","on":true}""")!.AsObject());
        Assert.True(r.C.PupilTools["a"].Lasso);
        Assert.Equal(1, r.C.PupilTools["a"].Ruler!["x"]!.GetValue<double>());
        r.Room.OnMessage("a", JsonNode.Parse("""{"t":"toolstate","id":"ruler","on":false}""")!.AsObject());
        Assert.Null(r.C.PupilTools["a"].Ruler);
    }
}
