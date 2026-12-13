using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using WhiteboardPro.Core.Api;
using WhiteboardPro.Core.Sync;

namespace WhiteboardPro.Tests;

public class OutboxTests
{
    /// <summary>A website that answers each request from a script, recording what was sent and every backoff.</summary>
    private sealed class Server
    {
        public readonly ConcurrentQueue<string> Sent = new();
        public readonly ConcurrentQueue<TimeSpan> Waits = new();
        public Func<OutboxOp, int> Answer = _ => 200;

        public Task<ApiResult> Send(OutboxOp op, CancellationToken ct)
        {
            Sent.Enqueue($"{op.Method} {op.Path} {op.Body?.ToJsonString(Json.Wire)}");
            return Task.FromResult(new ApiResult(Answer(op), new JsonObject { ["ok"] = true }));
        }

        public Task Delay(TimeSpan t, CancellationToken ct) { Waits.Enqueue(t); return Task.Delay(1, ct); }
    }

    private static string NewPath() => Path.Combine(TestUtil.TempDir(), "outbox.json");
    private static JsonObject B(int n) => new() { ["n"] = n };

    [Theory]
    [InlineData(200, OutboxAction.Done)]
    [InlineData(201, OutboxAction.Done)]
    [InlineData(204, OutboxAction.Done)]
    [InlineData(401, OutboxAction.PauseForKey)]
    [InlineData(409, OutboxAction.DropSessionGone)]
    [InlineData(400, OutboxAction.Drop)]
    [InlineData(404, OutboxAction.Drop)]
    [InlineData(413, OutboxAction.Drop)]
    [InlineData(422, OutboxAction.Drop)]
    [InlineData(0, OutboxAction.Retry)]
    [InlineData(500, OutboxAction.Retry)]
    [InlineData(502, OutboxAction.Retry)]
    [InlineData(503, OutboxAction.Retry)]
    [InlineData(429, OutboxAction.Retry)]
    [InlineData(403, OutboxAction.Retry)]
    public void ClassifiesEveryStatus(int status, OutboxAction action) => Assert.Equal(action, OutboxPolicy.Classify(status));

    [Fact]
    public void BacksOffOneToEightSeconds() =>
        Assert.Equal([1000, 2000, 4000, 8000, 8000, 8000], Enumerable.Range(1, 6).Select(t => OutboxPolicy.Backoff(t).TotalMilliseconds));

    [Fact]
    public async Task SendsInOrderOneAtATime()
    {
        var s = new Server();
        int inFlight = 0, maxInFlight = 0;
        await using var ob = new Outbox(NewPath(), async (op, ct) =>
        {
            maxInFlight = Math.Max(maxInFlight, Interlocked.Increment(ref inFlight));
            await Task.Delay(2, ct);
            Interlocked.Decrement(ref inFlight);
            return await s.Send(op, ct);
        }, s.Delay);
        ob.Start();
        var tasks = Enumerable.Range(0, 20).Select(i => ob.Enqueue("POST", "/objects", B(i))).ToList();
        await Task.WhenAll(tasks);
        Assert.Equal(Enumerable.Range(0, 20).Select(i => $"POST /objects {{\"n\":{i}}}"), s.Sent);
        Assert.Equal(1, maxInFlight);
        Assert.Equal(0, ob.Count);
    }

    [Fact]
    public async Task RetriesOfflineAnd5xxForeverWithBackoffKeepingOrder()
    {
        var s = new Server();
        int calls = 0;
        s.Answer = op => ++calls switch { 1 => 0, 2 => 503, 3 => 500, 4 => 0, 5 => 502, _ => 200 };
        var recovered = 0;
        await using var ob = new Outbox(NewPath(), s.Send, s.Delay);
        ob.Recovered += () => recovered++;
        ob.Start();
        var a = ob.Enqueue("POST", "/objects", B(1));
        var b = ob.Enqueue("POST", "/objects", B(2));
        Assert.True((await a).Ok);
        Assert.True((await b).Ok);
        Assert.Equal([1000, 2000, 4000, 8000, 8000], s.Waits.Select(w => w.TotalMilliseconds));
        Assert.Equal(6, s.Sent.Take(6).Count(x => x.EndsWith("{\"n\":1}")));
        Assert.EndsWith("{\"n\":2}", s.Sent.Last());
        Assert.Equal(1, recovered);
    }

    [Theory]
    [InlineData(400)]
    [InlineData(404)]
    [InlineData(413)]
    [InlineData(422)]
    public async Task DropsWritesTheWebsiteWillNeverAccept(int status)
    {
        var s = new Server { Answer = op => op.Body!["n"]!.GetValue<int>() == 1 ? status : 200 };
        OutboxOp? dropped = null;
        await using var ob = new Outbox(NewPath(), s.Send, s.Delay);
        ob.Dropped += (op, _) => dropped = op;
        ob.Start();
        var a = ob.Enqueue("POST", "/objects", B(1));
        var b = ob.Enqueue("POST", "/objects", B(2));
        Assert.Equal(status, (await a).Status);
        Assert.True((await b).Ok);
        Assert.Equal(1, dropped!.Body!["n"]!.GetValue<int>());
        Assert.Empty(s.Waits);
    }

    [Fact]
    public async Task DropsOn409AndReportsTheSessionGone()
    {
        var s = new Server { Answer = _ => 409 };
        var gone = 0;
        await using var ob = new Outbox(NewPath(), s.Send, s.Delay);
        ob.SessionGone += () => gone++;
        ob.Start();
        Assert.Equal(409, (await ob.Enqueue("POST", "/objects", B(1))).Status);
        Assert.Equal(1, gone);
        Assert.Equal(0, ob.Count);
    }

    [Fact]
    public async Task PausesOn401UntilResumedWithoutLosingAnything()
    {
        var s = new Server();
        var key = 401;
        s.Answer = _ => key;
        var rejected = new TaskCompletionSource();
        await using var ob = new Outbox(NewPath(), s.Send, s.Delay);
        ob.KeyRejected += () => rejected.TrySetResult();
        ob.Start();
        var a = ob.Enqueue("POST", "/objects", B(1));
        var b = ob.Enqueue("POST", "/objects", B(2));
        await rejected.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(50);
        Assert.True(ob.Paused);
        Assert.Equal(2, ob.Count);
        Assert.Single(s.Sent); // stopped sending
        Assert.False(a.IsCompleted);

        key = 200; // a new key was pasted
        ob.Resume();
        Assert.True((await a).Ok);
        Assert.True((await b).Ok);
        Assert.Equal(0, ob.Count);
    }

    [Fact]
    public async Task EverythingIsOnDiskBeforeItIsSent_AndSurvivesARestart()
    {
        var path = NewPath();
        var s = new Server { Answer = _ => 0 }; // offline
        var ob = new Outbox(path, s.Send, s.Delay);
        _ = ob.Enqueue("POST", "/objects", new JsonObject { ["objects"] = new JsonArray(new JsonObject { ["id"] = "a", ["text"] = "£ café ✓" }) });
        _ = ob.Enqueue("POST", "/objects/delete", new JsonObject { ["ids"] = new JsonArray("b") });
        _ = ob.Enqueue("POST", "/current-page", new JsonObject { ["page"] = "p2" });
        Assert.Contains("£ café ✓", File.ReadAllText(path)); // written before Start: nothing sent yet
        Assert.Empty(s.Sent);
        ob.Start();
        while (s.Sent.Count < 3) await Task.Delay(5); // fails a few times
        await ob.DisposeAsync(); // "crash"

        var s2 = new Server();
        await using var again = new Outbox(path, s2.Send, s2.Delay);
        Assert.Equal(3, again.Count);
        again.Start();
        Assert.True(await again.DrainAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(["POST /objects", "POST /objects/delete", "POST /current-page"], s2.Sent.Select(x => string.Join(' ', x.Split(' ').Take(2))));
        Assert.Contains("£ café ✓", s2.Sent.First());
        Assert.Equal("[]", File.ReadAllText(path));

        // New ids continue after the recovered ones.
        var third = new Outbox(path, s2.Send, s2.Delay);
        _ = third.Enqueue("POST", "/x");
        Assert.Equal(1, third.Pending().Single().Id);
    }

    [Fact]
    public async Task RecoversFromAnInterruptedSaveAndIgnoresAGarbledFile()
    {
        var path = NewPath();
        File.WriteAllText(path + ".tmp", """[{"id":7,"method":"POST","path":"/eyes-on-me","body":{"on":true},"tries":3}]""");
        await using (var ob = new Outbox(path, new Server().Send))
        {
            var op = ob.Pending().Single();
            Assert.Equal((7, "/eyes-on-me", 3), (op.Id, op.Path, op.Tries));
        }
        File.WriteAllText(path, "{not json");
        await using var bad = new Outbox(path, new Server().Send);
        Assert.Equal(0, bad.Count);
        Assert.True(File.Exists(path + ".bad"));
    }

    [Fact]
    public async Task KickSkipsTheBackoff()
    {
        var s = new Server();
        var online = false;
        s.Answer = _ => online ? 200 : 0;
        // A delay that never ends by itself: only Kick can get past it.
        await using var ob = new Outbox(NewPath(), s.Send, (t, ct) => Task.Delay(Timeout.Infinite, ct));
        ob.Start();
        var a = ob.Enqueue("POST", "/objects", B(1));
        while (s.Sent.IsEmpty) await Task.Delay(5);
        await Task.Delay(30);
        Assert.False(a.IsCompleted);
        online = true;
        ob.Kick(); // network came back
        Assert.True((await a.WaitAsync(TimeSpan.FromSeconds(5))).Ok);
    }

    [Fact]
    public async Task ReportsSizeAndCanBeCleared()
    {
        var sizes = new ConcurrentQueue<int>();
        var ob = new Outbox(NewPath(), new Server().Send);
        ob.SizeChanged += sizes.Enqueue;
        var a = ob.Enqueue("POST", "/a");
        _ = ob.Enqueue("POST", "/b");
        Assert.Equal(2, ob.Count);
        Assert.Equal(2, ob.Clear());
        Assert.Equal(410, (await a).Status);
        Assert.Equal(new[] { 1, 2, 0 }, sizes);
        await ob.DisposeAsync();
    }

    [Fact]
    public async Task TypedApiChunksBigWritesAndSendsTheDocumentedBodies()
    {
        var h = new FakeHandler { Default = _ => FakeHandler.Make(200, """{"ok":true}""") };
        var http = h.Client();
        await using var ob = new Outbox(NewPath(), http);
        var api = new WhiteboardApi(http, ob);
        ob.Start();
        var objs = Enumerable.Range(0, 1201).Select(i => new JsonObject { ["id"] = $"o{i}", ["page"] = "p1", ["kind"] = "stroke" });
        Assert.True((await api.Upsert(objs)).Ok);
        Assert.True((await api.Remove(Enumerable.Range(0, 2500).Select(i => $"o{i}"))).Ok);
        Assert.True((await api.SavePages(new JsonArray(new JsonObject { ["id"] = "p1", ["bg"] = "grid" }), "p1")).Ok);
        Assert.True((await api.ScreenEvent(true, 2880, 1920)).Ok);
        Assert.True((await api.UpdateParticipant("a b", new JsonObject { ["color"] = "pattern:rainbow" })).Ok);

        var sent = h.Requests.Select(r => (Path: $"{r.Req.Method} {r.Req.RequestUri!.AbsolutePath.Replace("/api/public/whiteboard", "")}", Body: JsonNode.Parse(r.Body!)!)).ToList();
        Assert.Equal([500, 500, 201], sent.Where(x => x.Path == "POST /objects").Select(x => x.Body["objects"]!.AsArray().Count));
        Assert.Equal([1000, 1000, 500], sent.Where(x => x.Path == "POST /objects/delete").Select(x => x.Body["ids"]!.AsArray().Count));
        Assert.Equal("""{"pages":[{"id":"p1","bg":"grid"}],"currentPage":"p1"}""", sent.Single(x => x.Path == "PUT /pages").Body.ToJsonString());
        Assert.Equal("""{"kind":"fit","w":2880,"h":1920}""", sent.Single(x => x.Path == "POST /screen-events").Body.ToJsonString());
        Assert.Contains(h.Requests, r => r.Req.RequestUri!.AbsoluteUri.EndsWith("/participants/a%20b"));
    }

    [Fact]
    public void ResyncReplaysPendingWritesOverTheFetchedState()
    {
        var objects = new Dictionary<string, JsonObject>
        {
            ["keep"] = new() { ["id"] = "keep", ["page"] = "p1", ["kind"] = "stroke" },
            ["gone"] = new() { ["id"] = "gone", ["page"] = "p1", ["kind"] = "stroke" },
            ["img"] = new() { ["id"] = "img", ["page"] = "p1", ["kind"] = "image", ["x"] = 0, ["src"] = "data:image/jpeg;base64,AAA" },
            ["onP2"] = new() { ["id"] = "onP2", ["page"] = "p2", ["kind"] = "stroke" },
            ["onP3"] = new() { ["id"] = "onP3", ["page"] = "p3", ["kind"] = "stroke" },
        };
        JsonArray pages = [new JsonObject { ["id"] = "p1" }, new JsonObject { ["id"] = "p2" }, new JsonObject { ["id"] = "p3" }];
        string? current = "p1";
        var pending = new List<OutboxOp>
        {
            new() { Method = "POST", Path = "/objects", Body = JsonNode.Parse("""{"objects":[{"id":"new","page":"p1","kind":"text"},{"id":"img","page":"p1","kind":"image","x":50}]}""") },
            new() { Method = "POST", Path = "/objects/delete", Body = JsonNode.Parse("""{"ids":["gone"]}""") },
            new() { Method = "POST", Path = "/pages/clear", Body = JsonNode.Parse("""{"page":"p2"}""") },
            new() { Method = "PUT", Path = "/pages", Body = JsonNode.Parse("""{"pages":[{"id":"p1"},{"id":"p2"}]}""") },
            new() { Method = "POST", Path = "/current-page", Body = JsonNode.Parse("""{"page":"p2"}""") },
        };
        PendingMerge.Apply(pending, objects, ref pages, ref current);
        Assert.Equal(["img", "keep", "new"], objects.Keys.Order());
        Assert.Equal(50, objects["img"]["x"]!.GetValue<int>());
        Assert.Equal("data:image/jpeg;base64,AAA", objects["img"]["src"]!.GetValue<string>());
        Assert.Equal(2, pages.Count);
        Assert.Equal("p2", current);
    }
}
