using System.Text;
using System.Text.Json.Nodes;
using WhiteboardPro.Core.Board;
using WhiteboardPro.Core.Realtime;

namespace WhiteboardPro.Tests;

public class ClassroomTests
{
    private sealed class Rig
    {
        public readonly RecordingSync Sync = new();
        public readonly BoardModel Model;
        public readonly LiveStore Live = new();
        public readonly BoardEditor Editor;
        public readonly Classroom Room;
        public readonly Dictionary<string, List<JsonObject>> ToPupil = new();
        public readonly List<Action> Later = new();
        public double Now = 1000;

        public Rig(params Participant[] parts)
        {
            Model = new BoardModel(Sync);
            Model.Load(JsonNode.Parse("""{"sessionId":"s","pages":[{"id":"p1","bg":"grid"}],"currentPage":"p1","objects":[]}""")!.AsObject());
            Editor = new BoardEditor(Model, Live, new LaserStore(() => Now));
            Room = new Classroom(Model, Live, Editor, null, "wb-sec-{participantId}", a => a(), () => Now, (a, _) => Later.Add(a));
            Room.SetParticipants(parts);
            foreach (var p in parts) { var list = ToPupil[p.Id] = new(); Room.Attach(p.Id, m => list.Add((JsonObject)m.DeepClone())); }
        }
    }

    private static Participant Pupil(string id, string name, bool draw = true, bool erase = true, string color = "#2563eb") =>
        new() { Id = id, Name = name, Status = "accepted", CanDraw = draw, CanErase = erase, Color = color, Width = 3, Device = "iPad" };

    private static JsonObject Ink(string id, bool end, string color = "#2563eb", bool reset = false) => JsonNode.Parse(
        $$"""{"t":"ink","id":"{{id}}","page":"p1","pts":[[10,10,0.5],[20,20,0.5]],"end":{{(end ? "true" : "false")}},"color":"{{color}}","width":99{{(reset ? ",\"reset\":true" : "")}}}""")!.AsObject();

    [Fact]
    public void ChannelNamesComeFromTheStateTemplate() =>
        Assert.Equal("wb-sec-abc", new Rig().Room.ChannelName("abc"));

    [Fact]
    public void PupilInkShowsLiveRelaysToOthersAndLandsWithTheirStyle()
    {
        var r = new Rig(Pupil("a", "Ann"), Pupil("b", "Ben"));
        r.Room.OnMessage("a", Ink("k1", end: false));
        Assert.Single(r.Live.All);
        var relayed = r.ToPupil["b"].Single();
        Assert.Equal(("a", 3.0, "#2563eb"), (relayed["owner"]!.GetValue<string>(), relayed["width"]!.GetValue<double>(), relayed["color"]!.GetValue<string>()));
        Assert.Empty(r.ToPupil["a"]); // never echoed back
        r.Room.OnMessage("a", Ink("k1", end: true));
        Assert.Empty(r.Live.All);
        var o = r.Model.Get("k1")!;
        Assert.Equal(("a", 3.0, 4), (o.Owner, o.Wd, o.Pts!.Count));
        Assert.Empty(r.Sync.Writes); // the pupil's own device saves it
    }

    [Fact]
    public void PupilsCanOnlyUseTheirOwnPatternPen()
    {
        var r = new Rig(Pupil("a", "Ann", color: "pattern:rainbow"), Pupil("b", "Ben"));
        r.Room.OnMessage("a", Ink("k1", false, "pattern:rainbow@42"));
        Assert.Equal("pattern:rainbow@42", r.Live.Get("k1")!.Color);
        r.Room.OnMessage("a", Ink("k2", false, "pattern:gold@1"));
        Assert.Equal("pattern:rainbow", r.Live.Get("k2")!.Color);
        r.Room.OnMessage("b", Ink("k3", false, "#ff0000"));
        Assert.Equal("#2563eb", r.Live.Get("k3")!.Color);
    }

    [Fact]
    public void LockedPupilsInkIsShownToTheTeacherOnlyThenFades()
    {
        var r = new Rig(Pupil("a", "Ann", draw: false), Pupil("b", "Ben"));
        r.Room.OnMessage("a", Ink("k1", false));
        r.Room.OnMessage("a", Ink("k1", true));
        Assert.Empty(r.ToPupil["b"]);
        Assert.Null(r.Model.Get("k1"));
        Assert.Single(r.Live.All);
        r.Later.ForEach(a => a()); // 1.5 s later
        Assert.Empty(r.Live.All);
    }

    [Fact]
    public void ResetReplacesTheLiveStroke()
    {
        var r = new Rig(Pupil("a", "Ann"));
        r.Room.OnMessage("a", Ink("k1", false));
        r.Room.OnMessage("a", Ink("k1", false, reset: true));
        Assert.Equal(2, r.Live.Get("k1")!.Pts.Count);
    }

    [Fact]
    public void PupilsEraseOnlyTheirOwnInk_IncludingFromEarlierJoinsWithTheSameName()
    {
        var r = new Rig(Pupil("a", "Ann"), Pupil("a2", " Ann "), Pupil("b", "Ben"), Pupil("c", "Cat", erase: false));
        r.Model.ApplyLocal([
            new Change("x1", Obj.Parse("""{"id":"x1","page":"p1","kind":"stroke","z":1,"owner":"a","pts":[[0,0,0.5]],"color":"#000","width":2}""")),
            new Change("x2", Obj.Parse("""{"id":"x2","page":"p1","kind":"stroke","z":2,"owner":"a2","pts":[[0,0,0.5]],"color":"#000","width":2}""")),
            new Change("x3", Obj.Parse("""{"id":"x3","page":"p1","kind":"stroke","z":3,"owner":"b","pts":[[0,0,0.5]],"color":"#000","width":2}""")),
            new Change("x4", Obj.Parse("""{"id":"x4","page":"p1","kind":"stroke","z":4,"owner":"pro","pts":[[0,0,0.5]],"color":"#000","width":2}""")),
        ]);
        r.Room.OnMessage("a", JsonNode.Parse("""{"t":"erase","ids":["x1","x2","x3","x4"]}""")!.AsObject());
        Assert.Equal(["x3", "x4"], r.Model.ForPage("p1").Select(o => o.Id));
        Assert.Equal(["x1", "x2"], r.ToPupil["b"].Single()["ids"]!.AsArray().Select(n => n!.GetValue<string>()));
        r.Room.OnMessage("c", JsonNode.Parse("""{"t":"erase","ids":["x3"]}""")!.AsObject());
        Assert.NotNull(r.Model.Get("x3")); // no erasing permission
        r.Later.ForEach(a => a());
        Assert.Contains(r.ToPupil["b"], m => m["t"]!.GetValue<string>() == "resync");
    }

    [Fact]
    public void PupilsMoveOnlyTheirOwnObjects()
    {
        var r = new Rig(Pupil("a", "Ann"), Pupil("b", "Ben"));
        r.Model.ApplyLocal([
            new Change("x1", Obj.Parse("""{"id":"x1","page":"p1","kind":"stroke","z":1,"owner":"a","pts":[[0,0,0.5]],"color":"#000","width":2}""")),
            new Change("x4", Obj.Parse("""{"id":"x4","page":"p1","kind":"stroke","z":4,"owner":"pro","pts":[[0,0,0.5]],"color":"#000","width":2}""")),
        ]);
        r.Room.OnMessage("a", JsonNode.Parse("""{"t":"obj","objs":[{"id":"x1","page":"p1","kind":"stroke","z":1,"owner":"a","pts":[[50,50,0.5]],"color":"#000","width":2},{"id":"x4","page":"p1","kind":"stroke","z":4,"owner":"a","pts":[[50,50,0.5]],"color":"#000","width":2}]}""")!.AsObject());
        Assert.Equal(50, r.Model.Get("x1")!.Pts![0].X);
        Assert.Equal(0, r.Model.Get("x4")!.Pts![0].X);
        Assert.Single(r.ToPupil["b"].Single()["objs"]!.AsArray());
    }

    [Fact]
    public void TeacherErasingAPupilsLiveStrokeDeletesItWhenItLands()
    {
        var r = new Rig(Pupil("a", "Ann"), Pupil("b", "Ben"));
        r.Room.OnMessage("a", Ink("k1", false));
        r.Editor.Down("p1", 15, 15, 0.5, 0, StrokeIntent.Eraser);
        r.Editor.Up(1);
        r.Room.OnMessage("a", Ink("k1", false));
        Assert.Null(r.Live.Get("k1"));
        r.Room.OnMessage("a", Ink("k1", true));
        Assert.Null(r.Model.Get("k1"));
        Assert.Contains(r.ToPupil["b"], m => m["t"]!.GetValue<string>() == "del");
        Assert.Equal(2, r.Sync.Writes.Count(w => w == "del:k1"));
    }

    [Fact]
    public void PingPongMeasuresRoundTrips_AndPupilsGetTheCurrentView()
    {
        var r = new Rig(Pupil("a", "Ann"));
        r.Room.Ping();
        var ping = r.ToPupil["a"].Single();
        r.Now += 42;
        r.Room.OnMessage("a", new JsonObject { ["t"] = "pong", ["ts"] = ping["ts"]!.DeepClone() });
        Assert.Equal(42, r.Room.Participants[0].LocalRtt!.Value.Rtt);
        r.Room.OnMessage("a", new JsonObject { ["t"] = "ping", ["ts"] = 7 });
        Assert.Equal("pong", r.ToPupil["a"].Last()["t"]!.GetValue<string>());
        r.Room.SendView(JsonNode.Parse("""{"page":"p1","rect":null}""")!.AsObject());
        r.Room.SendView(JsonNode.Parse("""{"page":"p1","rect":null}""")!.AsObject()); // unchanged: not resent
        Assert.Single(r.ToPupil["a"], m => m["t"]!.GetValue<string>() == "view");
        r.Room.OnMessage("a", JsonNode.Parse("""{"t":"orientation","portrait":true,"vw":820,"vh":1180}""")!.AsObject());
        Assert.Equal(2, r.ToPupil["a"].Count(m => m["t"]!.GetValue<string>() == "view"));
        Assert.True(r.Room.Participants[0].Portrait);
        Assert.Equal((820.0, 1180.0), r.Room.Participants[0].Screen);
    }

    [Fact]
    public void StrangersAreIgnored()
    {
        var r = new Rig(Pupil("a", "Ann"));
        r.Room.OnMessage("zzz", Ink("k1", true));
        Assert.Empty(r.Live.All);
        Assert.Null(r.Model.Get("k1"));
    }

    [Fact]
    public async Task StrokesRoundTripBothWaysOverRealtime()
    {
        // Teacher → pupil: a pen stroke goes out on the pupil's channel as ink frames.
        var server = new FakeRealtime();
        await using var socket = new RealtimeSocket("https://x.supabase.co", "anon", server.Create, heartbeat: TimeSpan.FromSeconds(30));
        var sync = new RecordingSync();
        var model = new BoardModel(sync);
        model.Load(JsonNode.Parse("""{"sessionId":"s","pages":[{"id":"p1","bg":"grid"}],"currentPage":"p1","objects":[]}""")!.AsObject());
        var live = new LiveStore();
        var editor = new BoardEditor(model, live, new LaserStore(() => 0));
        var ui = new object();
        var room = new Classroom(model, live, editor, socket, "wb-sec-{participantId}", a => { lock (ui) a(); }, () => 0);
        room.SetParticipants([Pupil("a", "Ann")]);
        var until = DateTime.UtcNow.AddSeconds(5);
        while (!room.AllChannelsOk && DateTime.UtcNow < until) await Task.Delay(5);
        Assert.True(room.AllChannelsOk);

        foreach (var m in sync.Sent) room.ToAll(m); // (BoardSync broadcasts through the classroom in the app)
        sync.Sent.Clear();
        lock (ui)
        {
            editor.Down("p1", 10, 10, 0.5, 0);
            editor.Move([new Pt(40, 40, 0.5)], 40);
            editor.Up(50);
            foreach (var m in sync.Sent) room.ToAll(m);
        }
        until = DateTime.UtcNow.AddSeconds(5);
        while (server.BinaryFromClient.Count < 3 && DateTime.UtcNow < until) await Task.Delay(5);
        var texts = server.BinaryFromClient.Select(b => Encoding.UTF8.GetString(b)).ToList();
        Assert.Contains(texts, t => t.Contains("realtime:wb-sec-a") && t.Contains("\"t\":\"ink\"") && t.Contains("\"end\":true"));
        Assert.Contains(texts, t => t.Contains("\"t\":\"obj\""));

        // Pupil → teacher: their ink arrives and lands on the board.
        server.Current!.PushBinary(FakeRealtime.PupilBroadcast("realtime:wb-sec-a", Ink("pk", end: false)));
        server.Current!.PushBinary(FakeRealtime.PupilBroadcast("realtime:wb-sec-a", Ink("pk", end: true)));
        until = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < until) { lock (ui) if (model.Get("pk") is not null) break; await Task.Delay(5); }
        lock (ui) Assert.Equal("a", model.Get("pk")!.Owner);
        room.Dispose();
    }
}
