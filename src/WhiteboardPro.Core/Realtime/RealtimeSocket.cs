using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using WhiteboardPro.Core.Diagnostics;

namespace WhiteboardPro.Core.Realtime;

/// <summary>
/// A small Supabase Realtime (Phoenix) client: one websocket, heartbeats, and broadcast channels that
/// rejoin by themselves (realtime.ts joinChannel): after an error, timeout or dropped connection a
/// channel tries again after 1 s, 2 s, 4 s, then every 8 s, and immediately when <see cref="Reconnect"/>
/// is called (network back, resume from sleep). Events are raised on background threads.
/// </summary>
public sealed class RealtimeSocket : IAsyncDisposable
{
    private readonly Uri _endpoint;
    private readonly string _accessToken;
    private readonly Func<IRealtimeTransport> _factory;
    private readonly TimeSpan _heartbeat, _joinTimeout;
    private readonly ConcurrentDictionary<string, RealtimeChannel> _channels = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonObject?>> _replies = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _wake = new(0, int.MaxValue);
    private IRealtimeTransport? _transport;
    private long _ref;
    private Task? _loop;
    private volatile bool _connected;

    public RealtimeSocket(string supabaseUrl, string anonKey, Func<IRealtimeTransport>? transport = null, TimeSpan? heartbeat = null, TimeSpan? joinTimeout = null)
    {
        _endpoint = EndpointFor(supabaseUrl, anonKey);
        _accessToken = anonKey;
        _factory = transport ?? (() => new WebSocketTransport());
        _heartbeat = heartbeat ?? TimeSpan.FromSeconds(25);
        _joinTimeout = joinTimeout ?? TimeSpan.FromSeconds(10);
    }

    /// <summary>wss://…/realtime/v1/websocket?apikey=…&amp;eventsPerSecond=60&amp;vsn=2.0.0, as supabase-js builds it.</summary>
    public static Uri EndpointFor(string supabaseUrl, string anonKey)
    {
        var u = supabaseUrl.TrimEnd('/');
        if (u.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) u = "wss://" + u[8..];
        else if (u.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) u = "ws://" + u[7..];
        return new Uri($"{u}/realtime/v1/websocket?apikey={Uri.EscapeDataString(anonKey)}&eventsPerSecond=60&vsn={PhoenixCodec.Vsn}");
    }

    public Uri Endpoint => _endpoint;
    public bool IsConnected => _connected;
    public event Action<bool>? ConnectionChanged;

    internal string NextRef() => Interlocked.Increment(ref _ref).ToString(System.Globalization.CultureInfo.InvariantCulture);
    internal string AccessToken => _accessToken;
    internal TimeSpan JoinTimeout => _joinTimeout;
    internal CancellationToken Stopping => _stop.Token;

    /// <summary>A broadcast channel by name (e.g. "wb-secret-participantId"); joined as soon as possible.</summary>
    public RealtimeChannel Channel(string name)
    {
        var ch = _channels.GetOrAdd("realtime:" + name, t => new RealtimeChannel(this, t));
        if (_connected) ch.RequestJoin();
        Start();
        return ch;
    }

    internal void Forget(RealtimeChannel ch) => _channels.TryRemove(ch.Topic, out _);

    public void Start() { lock (_channels) _loop ??= Task.Run(() => RunAsync(_stop.Token)); }

    /// <summary>Try now instead of waiting out a backoff (network came back, woke from sleep).</summary>
    public void Reconnect()
    {
        _wake.Release();
        foreach (var ch in _channels.Values) ch.RetryNow();
    }

    internal async Task<JsonObject?> PushAsync(PhxMessage m, bool awaitReply, CancellationToken ct)
    {
        var t = _transport;
        if (t is null || !_connected) return null;
        TaskCompletionSource<JsonObject?>? tcs = null;
        if (awaitReply && m.Ref is not null) { tcs = new(TaskCreationOptions.RunContinuationsAsynchronously); _replies[m.Ref] = tcs; }
        try { await t.SendTextAsync(PhoenixCodec.Encode(m), ct).ConfigureAwait(false); }
        catch (Exception e) when (e is not OperationCanceledException) { Drop(t, e.Message); if (m.Ref is not null) _replies.TryRemove(m.Ref, out _); return null; }
        if (tcs is null) return null;
        try { return await tcs.Task.WaitAsync(_joinTimeout, ct).ConfigureAwait(false); }
        catch (TimeoutException) { return null; }
        finally { _replies.TryRemove(m.Ref!, out _); }
    }

    internal async Task<bool> SendBinaryAsync(byte[] frame)
    {
        var t = _transport;
        if (t is null || !_connected) return false;
        try { await t.SendBinaryAsync(frame, _stop.Token).ConfigureAwait(false); return true; }
        catch (Exception e) when (e is not OperationCanceledException) { Drop(t, e.Message); return false; }
    }

    private void Drop(IRealtimeTransport t, string why)
    {
        if (!ReferenceEquals(t, _transport)) return;
        Log.Info($"Realtime connection lost: {why}");
        _ = t.DisposeAsync().AsTask();
    }

    private async Task RunAsync(CancellationToken ct)
    {
        int tries = 0;
        while (!ct.IsCancellationRequested)
        {
            var t = _factory();
            try
            {
                using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                connectCts.CancelAfter(TimeSpan.FromSeconds(15));
                await t.ConnectAsync(_endpoint, connectCts.Token).ConfigureAwait(false);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                await t.DisposeAsync().ConfigureAwait(false);
                if (tries == 0) Log.Info($"Realtime connect failed: {e.GetType().Name}: {e.Message}");
                await BackoffAsync(tries++, ct).ConfigureAwait(false);
                continue;
            }
            catch (OperationCanceledException) { await t.DisposeAsync().ConfigureAwait(false); return; }

            tries = 0;
            _transport = t;
            _connected = true;
            ConnectionChanged?.Invoke(true);
            foreach (var ch in _channels.Values) ch.RequestJoin();

            using var session = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var beat = HeartbeatAsync(t, session.Token);
            try
            {
                while (!session.IsCancellationRequested)
                {
                    var f = await t.ReceiveAsync(session.Token).ConfigureAwait(false);
                    if (f is null) break;
                    if (PhoenixCodec.Decode(f.Value) is { } m) Dispatch(m);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception e) { Log.Info($"Realtime receive ended: {e.GetType().Name}: {e.Message}"); }
            session.Cancel();
            try { await beat.ConfigureAwait(false); } catch { }
            _connected = false;
            _transport = null;
            foreach (var r in _replies.Values) r.TrySetResult(null);
            _replies.Clear();
            await t.DisposeAsync().ConfigureAwait(false);
            foreach (var ch in _channels.Values) ch.SocketLost();
            ConnectionChanged?.Invoke(false);
            if (ct.IsCancellationRequested) return;
            await BackoffAsync(tries++, ct).ConfigureAwait(false);
        }
    }

    private async Task BackoffAsync(int tries, CancellationToken ct)
    {
        var wait = TimeSpan.FromMilliseconds(Math.Min(8000, 1000 << Math.Min(tries, 4)));
        while (_wake.CurrentCount > 0) await _wake.WaitAsync(ct).ConfigureAwait(false); // forget stale kicks
        try { await _wake.WaitAsync(wait, ct).ConfigureAwait(false); } catch (OperationCanceledException) { }
    }

    private async Task HeartbeatAsync(IRealtimeTransport t, CancellationToken ct)
    {
        string? pending = null;
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(_heartbeat, ct).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
            if (pending is not null && _replies.ContainsKey(pending))
            {
                // The last heartbeat went unanswered: the connection is dead even if the socket hasn't noticed.
                Log.Info("Realtime heartbeat timed out; reconnecting");
                await t.DisposeAsync().ConfigureAwait(false);
                return;
            }
            pending = NextRef();
            var tcs = new TaskCompletionSource<JsonObject?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _replies[pending] = tcs;
            try { await t.SendTextAsync(PhoenixCodec.Encode(new PhxMessage(null, pending, "phoenix", "heartbeat", new JsonObject())), ct).ConfigureAwait(false); }
            catch (Exception) when (!ct.IsCancellationRequested) { await t.DisposeAsync().ConfigureAwait(false); return; }
            catch (OperationCanceledException) { return; }
        }
    }

    private void Dispatch(PhxMessage m)
    {
        if (m.Event == "phx_reply" && m.Ref is not null && _replies.TryRemove(m.Ref, out var tcs))
        {
            tcs.TrySetResult(m.Payload as JsonObject);
            return;
        }
        if (_channels.TryGetValue(m.Topic, out var ch)) ch.Receive(m);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var ch in _channels.Values) await ch.LeaveAsync().ConfigureAwait(false);
        _stop.Cancel();
        _wake.Release();
        if (_transport is { } t) await t.DisposeAsync().ConfigureAwait(false);
        if (_loop is not null) { try { await _loop.ConfigureAwait(false); } catch { } }
    }
}

/// <summary>One broadcast channel (topic "realtime:&lt;name&gt;"), self-healing.</summary>
public sealed class RealtimeChannel
{
    private readonly RealtimeSocket _socket;
    private readonly object _gate = new();
    private string? _joinRef;
    private int _tries;
    private bool _joining, _left;
    private CancellationTokenSource? _retry;

    internal RealtimeChannel(RealtimeSocket socket, string topic) { _socket = socket; Topic = topic; }

    public string Topic { get; }
    public bool Joined { get; private set; }

    /// <summary>A broadcast payload arrived (the "m" event's payload).</summary>
    public event Action<JsonObject>? Message;
    /// <summary>Joined (true) or lost (false), like realtime-js "SUBSCRIBED" / errors.</summary>
    public event Action<bool>? Status;

    internal void RequestJoin()
    {
        lock (_gate)
        {
            if (_left || _joining || Joined) return;
            _joining = true;
        }
        _ = JoinAsync();
    }

    private async Task JoinAsync()
    {
        var joinRef = _socket.NextRef();
        var payload = new JsonObject
        {
            ["config"] = new JsonObject
            {
                ["broadcast"] = new JsonObject { ["self"] = false, ["ack"] = false },
                ["presence"] = new JsonObject { ["key"] = "", ["enabled"] = false },
                ["postgres_changes"] = new JsonArray(),
                ["private"] = false,
            },
            ["access_token"] = _socket.AccessToken,
        };
        lock (_gate) _joinRef = joinRef;
        var reply = await _socket.PushAsync(new PhxMessage(joinRef, joinRef, Topic, "phx_join", payload), awaitReply: true, _socket.Stopping).ConfigureAwait(false);
        bool ok = reply?["status"]?.GetValue<string>() == "ok";
        lock (_gate)
        {
            _joining = false;
            if (_left) return;
            Joined = ok;
            if (ok) _tries = 0;
        }
        if (ok) Status?.Invoke(true);
        else
        {
            if (_socket.IsConnected) Log.Info($"Couldn't join a pupil channel ({reply?["response"]?.ToJsonString() ?? "no reply"})");
            Status?.Invoke(false);
            ScheduleRetry();
        }
    }

    private void ScheduleRetry()
    {
        CancellationTokenSource cts;
        int tries;
        lock (_gate)
        {
            if (_left) return;
            _retry?.Cancel();
            _retry = cts = new CancellationTokenSource();
            tries = _tries++;
        }
        var wait = TimeSpan.FromMilliseconds(Math.Min(8000, 1000 << Math.Min(tries, 4)));
        _ = Task.Delay(wait, cts.Token).ContinueWith(t => { if (!t.IsCanceled && _socket.IsConnected) RequestJoin(); }, TaskScheduler.Default);
    }

    internal void RetryNow()
    {
        lock (_gate) { _retry?.Cancel(); _retry = null; }
        if (_socket.IsConnected) RequestJoin();
    }

    internal void SocketLost()
    {
        bool was;
        lock (_gate) { was = Joined || _joining; Joined = false; _joining = false; _joinRef = null; }
        if (was) Status?.Invoke(false);
    }

    internal void Receive(PhxMessage m)
    {
        if (m.Event == "broadcast")
        {
            if (m.Payload?["event"]?.GetValue<string>() == "m" && m.Payload["payload"] is JsonObject p) Message?.Invoke(p);
            return;
        }
        if (m.Event is "phx_error" or "phx_close")
        {
            lock (_gate)
            {
                if (m.JoinRef is not null && m.JoinRef != _joinRef) return; // about an older join
                if (!Joined && !_joining) return;
                Joined = false;
                _joining = false;
            }
            Status?.Invoke(false);
            ScheduleRetry();
        }
    }

    /// <summary>Broadcasts a message to everyone else on the channel (dropped while not joined; pupils resync on rejoin).</summary>
    public Task<bool> SendAsync(JsonObject payload)
    {
        string? jr;
        lock (_gate) { if (!Joined) return Task.FromResult(false); jr = _joinRef; }
        return _socket.SendBinaryAsync(PhoenixCodec.EncodeBroadcast(jr, _socket.NextRef(), Topic, "m", payload));
    }

    public async Task LeaveAsync()
    {
        string? jr;
        lock (_gate) { _left = true; _retry?.Cancel(); jr = Joined ? _joinRef : null; Joined = false; }
        _socket.Forget(this);
        if (jr is not null) await _socket.PushAsync(new PhxMessage(jr, _socket.NextRef(), Topic, "phx_leave", new JsonObject()), awaitReply: false, CancellationToken.None).ConfigureAwait(false);
    }
}
