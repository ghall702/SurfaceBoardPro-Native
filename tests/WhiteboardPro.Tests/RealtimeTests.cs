using System.Collections.Concurrent;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using WhiteboardPro.Core.Realtime;

namespace WhiteboardPro.Tests;

/// <summary>An in-memory Supabase Realtime server for one connection.</summary>
internal sealed class FakeRealtime
{
    public readonly ConcurrentQueue<PhxMessage> FromClient = new();
    public readonly ConcurrentQueue<byte[]> BinaryFromClient = new();
    public readonly ConcurrentQueue<Uri> Connects = new();
    public Func<PhxMessage, bool> AcceptJoin = _ => true;
    public bool AnswerHeartbeats = true;
    public bool RefuseConnect;
    public Transport? Current;

    public IRealtimeTransport Create() => Current = new Transport(this);

    public sealed class Transport(FakeRealtime server) : IRealtimeTransport
    {
        private readonly Channel<Frame?> _in = Channel.CreateUnbounded<Frame?>();
        public bool Closed;

        public Task ConnectAsync(Uri uri, CancellationToken ct)
        {
            server.Connects.Enqueue(uri);
            if (server.RefuseConnect) throw new System.Net.WebSockets.WebSocketException("refused");
            return Task.CompletedTask;
        }

        public Task SendTextAsync(string text, CancellationToken ct)
        {
            if (Closed) throw new System.Net.WebSockets.WebSocketException("closed");
            var m = PhoenixCodec.Decode(new Frame(text, null))!;
            server.FromClient.Enqueue(m);
            if (m.Event == "phx_join")
            {
                bool ok = server.AcceptJoin(m);
                Push(PhoenixCodec.Encode(new PhxMessage(m.JoinRef, m.Ref, m.Topic, "phx_reply",
                    ok ? new JsonObject { ["status"] = "ok", ["response"] = new JsonObject { ["postgres_changes"] = new JsonArray() } }
                       : new JsonObject { ["status"] = "error", ["response"] = new JsonObject { ["reason"] = "nope" } })));
            }
            else if (m.Event == "heartbeat" && server.AnswerHeartbeats)
                Push(PhoenixCodec.Encode(new PhxMessage(null, m.Ref, "phoenix", "phx_reply", new JsonObject { ["status"] = "ok", ["response"] = new JsonObject() })));
            return Task.CompletedTask;
        }

        public Task SendBinaryAsync(byte[] data, CancellationToken ct)
        {
            if (Closed) throw new System.Net.WebSockets.WebSocketException("closed");
            server.BinaryFromClient.Enqueue(data);
            return Task.CompletedTask;
        }

        public void Push(string text) => _in.Writer.TryWrite(new Frame(text, null));
        public void PushBinary(byte[] b) => _in.Writer.TryWrite(new Frame(null, b));
        public void Drop() { Closed = true; _in.Writer.TryWrite(null); }

        public async Task<Frame?> ReceiveAsync(CancellationToken ct) => await _in.Reader.ReadAsync(ct);

        public ValueTask DisposeAsync() { Closed = true; _in.Writer.TryWrite(null); return ValueTask.CompletedTask; }
    }

    /// <summary>A pupil's broadcast as Supabase delivers it (binary user broadcast).</summary>
    public static byte[] PupilBroadcast(string topic, JsonObject payload)
    {
        var t = Encoding.UTF8.GetBytes(topic); var e = Encoding.UTF8.GetBytes("m"); var p = Encoding.UTF8.GetBytes(payload.ToJsonString());
        var b = new byte[5 + t.Length + e.Length + p.Length];
        b[0] = 4; b[1] = (byte)t.Length; b[2] = (byte)e.Length; b[3] = 0; b[4] = 1;
        t.CopyTo(b, 5); e.CopyTo(b, 5 + t.Length); p.CopyTo(b, 5 + t.Length + e.Length);
        return b;
    }
}

public class RealtimeTests
{
    private static readonly JsonObject Capture = JsonNode.Parse(TestUtil.Fixture("realtime-js-frames.json"))!.AsObject();

    private static async Task Until(Func<bool> cond, int ms = 5000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (!cond()) { if (DateTime.UtcNow > until) throw new TimeoutException("condition not met"); await Task.Delay(5); }
    }

    [Fact]
    public void ConnectsWhereSupabaseJsDoes()
    {
        var u = RealtimeSocket.EndpointFor("https://abc.supabase.co", "anon-key-123");
        Assert.Equal("wss://abc.supabase.co" + Capture["url"]!.GetValue<string>(), u.ToString());
    }

    [Fact]
    public void JoinFrameMatchesRealtimeJs_PlusTheAccessTokenSupabaseJsAdds()
    {
        var theirs = JsonNode.Parse(Capture["clientSent"]![0]!["text"]!.GetValue<string>())!.AsArray();
        var m = PhoenixCodec.Decode(new Frame(theirs.ToJsonString(), null))!;
        Assert.Equal(("6", "6", "realtime:wb-secret-pupil1", "phx_join"), (m.JoinRef, m.Ref, m.Topic, m.Event));
        Assert.Equal(PhoenixCodec.Encode(m), theirs.ToJsonString());
    }

    [Fact]
    public void BroadcastFramesAreByteForByteTheSame()
    {
        var theirs = Convert.FromBase64String(Capture["clientSent"]![1]!["binary"]!.GetValue<string>());
        var ours = PhoenixCodec.EncodeBroadcast("6", "7", "realtime:wb-secret-pupil1", "m", JsonNode.Parse("""{"t":"obj","objs":[{"id":"a","text":"£ café ✓"}]}""")!);
        Assert.Equal(theirs, ours);
        Assert.Equal("[null,\"8\",\"phoenix\",\"heartbeat\",{}]", PhoenixCodec.Encode(new PhxMessage(null, "8", "phoenix", "heartbeat", new JsonObject())));
        Assert.Equal(Capture["clientSent"]![2]!["text"]!.GetValue<string>(), PhoenixCodec.Encode(new PhxMessage(null, "8", "phoenix", "heartbeat", new JsonObject())));
    }

    [Fact]
    public void DecodesBothFormsOfIncomingBroadcast()
    {
        var bin = PhoenixCodec.Decode(new Frame(null, Convert.FromBase64String(Capture["serverBinaryBroadcast"]!.GetValue<string>())))!;
        Assert.Equal(("realtime:wb-secret-pupil1", "broadcast"), (bin.Topic, bin.Event));
        Assert.True(JsonNode.DeepEquals(Capture["received"]![0], bin.Payload!["payload"]));
        var txt = PhoenixCodec.Decode(new Frame(Capture["serverTextBroadcast"]!.GetValue<string>(), null))!;
        Assert.True(JsonNode.DeepEquals(Capture["received"]![1], txt.Payload!["payload"]));
        Assert.Null(PhoenixCodec.Decode(new Frame("garbage", null)));
    }

    [Fact]
    public async Task JoinsReceivesSendsAndHeartbeats()
    {
        var server = new FakeRealtime();
        await using var socket = new RealtimeSocket("https://x.supabase.co", "anon", server.Create, heartbeat: TimeSpan.FromMilliseconds(50));
        var ch = socket.Channel("wb-s-p1");
        var got = new ConcurrentQueue<JsonObject>();
        ch.Message += got.Enqueue;
        await Until(() => ch.Joined);
        var join = server.FromClient.First(m => m.Event == "phx_join");
        Assert.Equal("anon", join.Payload!["access_token"]!.GetValue<string>());
        Assert.False(join.Payload["config"]!["broadcast"]!["self"]!.GetValue<bool>());

        server.Current!.PushBinary(FakeRealtime.PupilBroadcast("realtime:wb-s-p1", new JsonObject { ["t"] = "ping", ["ts"] = 1 }));
        await Until(() => got.Count == 1);
        Assert.True(await ch.SendAsync(new JsonObject { ["t"] = "pong", ["ts"] = 1 }));
        var frame = server.BinaryFromClient.Single();
        Assert.Equal(3, frame[0]);
        Assert.EndsWith("{\"t\":\"pong\",\"ts\":1}", Encoding.UTF8.GetString(frame));
        await Until(() => server.FromClient.Count(m => m.Event == "heartbeat") >= 2);
    }

    [Fact]
    public async Task RejoinsAfterTheConnectionDrops()
    {
        var server = new FakeRealtime();
        await using var socket = new RealtimeSocket("https://x.supabase.co", "anon", server.Create, heartbeat: TimeSpan.FromSeconds(30));
        var ch = socket.Channel("wb-s-p1");
        var status = new ConcurrentQueue<bool>();
        ch.Status += status.Enqueue;
        await Until(() => ch.Joined);
        server.Current!.Drop();
        await Until(() => status.Contains(false));
        socket.Reconnect(); // network back: don't wait out the backoff
        await Until(() => ch.Joined && server.Connects.Count == 2);
        // The first join's "true" may land before or after the handler is attached; what matters is down once, then up.
        Assert.Equal(new[] { false, true }, status.SkipWhile(ok => ok).ToArray());
    }

    [Fact]
    public async Task ReconnectsWhenHeartbeatsGoUnanswered()
    {
        var server = new FakeRealtime { AnswerHeartbeats = false };
        await using var socket = new RealtimeSocket("https://x.supabase.co", "anon", server.Create, heartbeat: TimeSpan.FromMilliseconds(40));
        var ch = socket.Channel("wb-s-p1");
        await Until(() => ch.Joined);
        await Until(() => server.Connects.Count >= 2, 8000);
    }

    [Fact]
    public async Task RetriesAJoinTheServerRefuses()
    {
        var server = new FakeRealtime();
        int attempts = 0;
        server.AcceptJoin = _ => ++attempts >= 2;
        await using var socket = new RealtimeSocket("https://x.supabase.co", "anon", server.Create, heartbeat: TimeSpan.FromSeconds(30));
        var ch = socket.Channel("wb-s-p1");
        await Until(() => ch.Joined, 4000); // second try after 1 s
        Assert.Equal(2, attempts);
    }

    [Fact]
    public async Task RejoinsAfterAChannelError()
    {
        var server = new FakeRealtime();
        await using var socket = new RealtimeSocket("https://x.supabase.co", "anon", server.Create, heartbeat: TimeSpan.FromSeconds(30));
        var ch = socket.Channel("wb-s-p1");
        await Until(() => ch.Joined);
        var join = server.FromClient.First(m => m.Event == "phx_join");
        server.Current!.Push(PhoenixCodec.Encode(new PhxMessage(join.JoinRef, null, join.Topic, "phx_error", new JsonObject())));
        await Until(() => !ch.Joined);
        await Until(() => ch.Joined, 4000);
        Assert.Equal(2, server.FromClient.Count(m => m.Event == "phx_join"));
    }

    [Fact]
    public async Task ChannelsJoinOnceTheSocketComesUp()
    {
        var server = new FakeRealtime { RefuseConnect = true };
        await using var socket = new RealtimeSocket("https://x.supabase.co", "anon", server.Create, heartbeat: TimeSpan.FromSeconds(30));
        var ch = socket.Channel("wb-s-p1");
        await Until(() => server.Connects.Count >= 1);
        Assert.False(ch.Joined);
        Assert.False(await ch.SendAsync(new JsonObject { ["t"] = "x" })); // dropped while offline
        server.RefuseConnect = false;
        socket.Reconnect();
        await Until(() => ch.Joined, 4000);
    }
}
