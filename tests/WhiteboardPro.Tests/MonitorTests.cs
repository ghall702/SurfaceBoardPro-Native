using System.Text.Json.Nodes;
using WhiteboardPro.Core.Board;
using WhiteboardPro.Core.Sync;

namespace WhiteboardPro.Tests;

public class MonitorTests
{
    private static (LessonMonitor M, FakeHandler H, Outbox O, List<string> Events) Make()
    {
        var h = new FakeHandler();
        var http = h.Client();
        var o = new Outbox(Path.Combine(TestUtil.TempDir(), "o.json"), (_, _) => Task.FromResult(new Core.Api.ApiResult(200, null)));
        var m = new LessonMonitor(http, o, "s1");
        var ev = new List<string>();
        m.Ended += why => ev.Add("ended:" + why);
        m.KeyRejected += () => ev.Add("key");
        m.NeedsResync += () => ev.Add("resync");
        return (m, h, o, ev);
    }

    [Fact]
    public async Task StaysQuietWhileTheBoardIsOpen()
    {
        var (m, h, _, ev) = Make();
        h.Reply(200, """{"active":true,"sessionId":"s1"}""");
        await m.CheckInAsync();
        Assert.True(m.ServerOk);
        Assert.Empty(ev);
        Assert.EndsWith("/status", h.Requests.Single().Req.RequestUri!.AbsolutePath);
    }

    [Theory]
    [InlineData("""{"active":false,"sessionId":null}""")]
    [InlineData("""{"active":true,"sessionId":"another"}""")]
    public async Task EndsWhenTheBoardWasClosedOrReplaced(string body)
    {
        var (m, h, _, ev) = Make();
        h.Reply(200, body);
        await m.CheckInAsync();
        Assert.Equal(["ended:" + LessonMonitor.ClosedMessage], ev);
    }

    [Fact]
    public async Task HandlesConflictsRevokedKeysAndOutages()
    {
        var (m, h, _, ev) = Make();
        h.Reply(409, """{"code":"no_session"}""").Reply(401).Fail().Reply(503).Reply(200, """{"active":true,"sessionId":"s1"}""").Reply(200, """{"active":true,"sessionId":"s1"}""");
        await m.CheckInAsync();
        await m.CheckInAsync();
        Assert.Equal(["ended:This board was closed.", "key"], ev);
        await m.CheckInAsync();
        Assert.False(m.ServerOk);
        await m.CheckInAsync();
        Assert.False(m.ServerOk);
        await m.CheckInAsync(); // back: one resync
        await m.CheckInAsync();
        Assert.True(m.ServerOk);
        Assert.Single(ev, e => e == "resync");
    }

    [Fact]
    public void ResyncKeepsWorkThatIsStillWaitingToSave()
    {
        var state = JsonNode.Parse("""
        {"sessionId":"s1","currentPage":"p1","pages":[{"id":"p1","bg":"grid"}],
         "objects":[{"id":"a","page":"p1","kind":"stroke","z":1,"pts":[[0,0,0.5]],"color":"#000","width":2},
                    {"id":"b","page":"p1","kind":"stroke","z":2,"pts":[[0,0,0.5]],"color":"#000","width":2}]}
        """)!.AsObject();
        var pending = new List<OutboxOp>
        {
            new() { Method = "POST", Path = "/objects", Body = JsonNode.Parse("""{"objects":[{"id":"c","page":"p2","kind":"stroke","z":3,"pts":[[1,1,0.5]],"color":"#000","width":2}]}""") },
            new() { Method = "POST", Path = "/objects/delete", Body = JsonNode.Parse("""{"ids":["a"]}""") },
            new() { Method = "PUT", Path = "/pages", Body = JsonNode.Parse("""{"pages":[{"id":"p1","bg":"grid"},{"id":"p2","bg":"dots"}],"currentPage":"p2"}""") },
        };
        var current = new Dictionary<string, Obj> { ["img"] = Obj.Parse("""{"id":"img","page":"p1","kind":"image","z":9,"x":0,"y":0,"w":5,"h":5,"src":"data:x"}""") };
        var merged = LessonMonitor.MergeState(state, pending, current);
        var model = new BoardModel(new RecordingSync());
        model.Load(merged);
        Assert.Equal(["b", "img"], model.ForPage("p1").Select(o => o.Id));
        Assert.Equal(["c"], model.ForPage("p2").Select(o => o.Id));
        Assert.Equal("p2", model.CurrentPage);
        Assert.Equal(2, model.Pages.Count);
    }

    [Fact]
    public void NoticesWakingFromSleep()
    {
        var w = new WakeDetector(TimeSpan.FromSeconds(20));
        var t = new DateTime(2026, 1, 1, 9, 0, 0);
        Assert.False(w.Tick(t));
        Assert.False(w.Tick(t.AddSeconds(5)));
        Assert.True(w.Tick(t.AddMinutes(40)));
        Assert.False(w.Tick(t.AddMinutes(40).AddSeconds(5)));
    }
}

public class StatusTextTests
{
    private static readonly DateTime Now = new(2026, 1, 1, 9, 0, 0);

    [Fact]
    public void YouDotFollowsTheWebThresholds()
    {
        Assert.Equal(NetQuality.Poor, StatusText.Quality(false, (50, Now), Now));
        Assert.Equal(NetQuality.Poor, StatusText.Quality(true, null, Now));
        Assert.Equal(NetQuality.Poor, StatusText.Quality(true, (50, Now.AddSeconds(-16)), Now));
        Assert.Equal(NetQuality.Poor, StatusText.Quality(true, (801, Now), Now));
        Assert.Equal(NetQuality.Fair, StatusText.Quality(true, (301, Now), Now));
        Assert.Equal(NetQuality.Good, StatusText.Quality(true, (300, Now), Now));
    }

    [Fact]
    public void OutboxPillWords()
    {
        Assert.Null(StatusText.Outbox(0, true));
        Assert.Equal("Saving 3…", StatusText.Outbox(3, true)!.Value.Text);
        Assert.Equal("Offline · 2 waiting", StatusText.Outbox(2, false)!.Value.Text);
        Assert.Equal("Checks in with the website every 30 s · last check-in 12 s ago", StatusText.CheckIn(Now.AddSeconds(-12), Now));
    }

    [Fact]
    public void NetBarAndPupilDots()
    {
        Assert.Null(StatusText.NetBar(null, 50));
        Assert.Equal(NetQuality.Good, StatusText.NetBar(150, null));
        Assert.Equal(NetQuality.Fair, StatusText.NetBar(151, null));
        Assert.Equal(NetQuality.Fair, StatusText.NetBar(50, 19));
        Assert.Equal(NetQuality.Poor, StatusText.NetBar(50, 4));
        Assert.Equal(NetQuality.Poor, StatusText.NetBar(401, 100));
        Assert.Equal(NetQuality.Good, StatusText.Pupil((149, Now), Now));
        Assert.Equal(NetQuality.Fair, StatusText.Pupil((399, Now), Now));
        Assert.Equal(NetQuality.Poor, StatusText.Pupil((400, Now), Now));
        Assert.Equal(NetQuality.Poor, StatusText.Pupil((10, Now.AddSeconds(-11)), Now));
    }
}
