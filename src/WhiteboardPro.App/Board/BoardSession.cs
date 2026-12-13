using System.Text.Json.Nodes;
using WhiteboardPro.App.Shell;
using WhiteboardPro.Core.Board;
using WhiteboardPro.Core.Diagnostics;
using WhiteboardPro.Core.Input;
using WhiteboardPro.Core.Realtime;
using WhiteboardPro.Core.Sync;

namespace WhiteboardPro.App.Board;

/// <summary>Everything one open lesson needs: the model, the tools, live stores, realtime and the sync path.</summary>
internal sealed class BoardSession : IDisposable
{
    private readonly Microsoft.UI.Dispatching.DispatcherQueue _ui;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _poll, _ping, _view, _heartbeat, _wakeTick, _ownPing;
    private readonly WakeDetector _wake = new(TimeSpan.FromSeconds(20));
    private bool _polling, _disposed, _resyncing, _online = true;
    private DateTime? _hiddenAt;

    public BoardSession(MainWindow window, JsonObject state)
    {
        Window = window;
        _ui = window.DispatcherQueue;
        Sync = new BoardSync(AppServices.Api, m => Broadcast(m));
        Model = new BoardModel(Sync);
        Live = new LiveStore();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Laser = new LaserStore(() => clock.Elapsed.TotalMilliseconds);
        var s = AppServices.Settings;
        Editor = new BoardEditor(Model, Live, Laser, new Core.Ink.Patterns.Continuation(s.PatternNext)) { Straighten = s.Straighten };
        Model.Load(state);
        Canvas = new BoardCanvas(Model, Editor, Live, Laser, InputSettings.From(s)) { LowLatency = s.LowLatency };

        var rt = state["realtime"] as JsonObject;
        var url = rt?["url"]?.GetValue<string>();
        var anon = rt?["anonKey"]?.GetValue<string>();
        var template = rt?["channelFor"]?.GetValue<string>() ?? "";
        if (!string.IsNullOrEmpty(url) && !string.IsNullOrEmpty(anon) && template.Contains("{participantId}"))
        {
            Socket = new RealtimeSocket(url, anon);
            Socket.ConnectionChanged += ok => Log.Info(ok ? "Realtime connected" : "Realtime disconnected");
        }
        else Log.Warn("GET /state had no realtime settings; pupils won't see live ink");
        Classroom = new Classroom(Model, Live, Editor, Socket, template, a => _ui.TryEnqueue(() => { if (!_disposed) a(); }), () => clock.Elapsed.TotalMilliseconds);
        if (state["participants"] is JsonArray parts) Classroom.SetParticipants(parts.Where(p => p is not null).Select(p => Participant.From(p!)));
        Controls = new ClassControls(Classroom, AppServices.Api, state, s.HangmanWord, w => { AppServices.Settings.HangmanWord = w; AppServices.SaveSettings(); });
        Overlay = new BoardOverlay(this);
        Calc = new Core.Calculator.SharedCalculator(Classroom, AppServices.CalcEngine);

        // Participants every 2 s (not while writes are queued, so a stale list never undoes a change),
        // pings every 3 s for the net-quality bar, and the follow view after scrolling settles.
        _poll = Timer(2000, () => _ = PollParticipantsAsync());
        _ping = Timer(3000, Classroom.Ping);
        _view = _ui.CreateTimer();
        _view.Interval = TimeSpan.FromMilliseconds(80);
        _view.IsRepeating = false;
        _view.Tick += (_, _) => PushView();
        Canvas.ViewChanged += () => { _view.Stop(); _view.Start(); };
        Model.CurrentPageChanged += _ => { _view.Stop(); _view.Start(); };

        // ---- reliability: heartbeat, wake/network/visibility check-ins, resync ----
        Monitor = new LessonMonitor(AppServices.Http, AppServices.Outbox, state["sessionId"]?.GetValue<string>() ?? "");
        Monitor.Ended += why => _ui.TryEnqueue(() => { if (!_disposed) Window.BoardEnded(why); });
        Monitor.KeyRejected += () => _ui.TryEnqueue(() => { if (!_disposed) Window.KeyRejected(); });
        Monitor.NeedsResync += () => _ui.TryEnqueue(() => _ = ResyncAsync());
        Monitor.Changed += () => _ui.TryEnqueue(RaiseStatus);
        AppServices.Outbox.SizeChanged += OnOutboxSize;
        if (Socket is not null) Socket.ConnectionChanged += _ => _ui.TryEnqueue(RaiseStatus);
        Classroom.OnlineChanged += _ => RaiseStatus();
        _heartbeat = Timer((int)LessonMonitor.Interval.TotalMilliseconds, () => _ = Monitor.CheckInAsync());
        _wakeTick = Timer(5000, () => { if (_wake.Tick(DateTime.UtcNow)) CameBack("woke from sleep"); });
        _ownPing = Timer(5000, () => _ = OwnPingAsync());
        _ = OwnPingAsync();
        Windows.Networking.Connectivity.NetworkInformation.NetworkStatusChanged += OnNetworkChanged;
        Window.VisibilityChanged += OnVisibilityChanged;
        Socket?.Start();
    }

    public LessonMonitor Monitor { get; }
    /// <summary>Your own round trip to the website (the "You" dot).</summary>
    public (int Rtt, DateTime At)? OwnPing { get; private set; }
    public bool Online => _online;
    /// <summary>Something on the status pills changed.</summary>
    public event Action? StatusChanged;

    private void RaiseStatus() { if (!_disposed) StatusChanged?.Invoke(); }
    private void OnOutboxSize(int _) => _ui.TryEnqueue(RaiseStatus);

    private async Task OwnPingAsync()
    {
        var rtt = await AppServices.Http.PingAsync();
        if (_disposed) return;
        _online = rtt is not null;
        if (rtt is int ms) OwnPing = (ms, DateTime.UtcNow);
        RaiseStatus();
    }

    private void OnNetworkChanged(object? sender)
    {
        var profile = Windows.Networking.Connectivity.NetworkInformation.GetInternetConnectionProfile();
        bool up = profile?.GetNetworkConnectivityLevel() == Windows.Networking.Connectivity.NetworkConnectivityLevel.InternetAccess;
        _ui.TryEnqueue(() => { if (up) CameBack("network back"); else { _online = false; RaiseStatus(); } });
    }

    private void OnVisibilityChanged(object sender, Microsoft.UI.Xaml.WindowVisibilityChangedEventArgs e)
    {
        if (!e.Visible) { _hiddenAt = DateTime.UtcNow; return; }
        if (_hiddenAt is { } at && DateTime.UtcNow - at > TimeSpan.FromSeconds(20)) CameBack("shown again");
        _hiddenAt = null;
    }

    /// <summary>Resumed, woke or the network returned: check in, reconnect realtime, retry the outbox, reload.</summary>
    public void CameBack(string why)
    {
        if (_disposed) return;
        Log.Info($"Checking in ({why})");
        Reconnect();
        AppServices.Outbox.Kick();
        _ = Monitor.CheckInAsync();
        _ = OwnPingAsync();
        _ = ResyncAsync();
    }

    /// <summary>Reload the board from GET /state with queued writes laid on top, then tell pupils to reload.</summary>
    public async Task ResyncAsync()
    {
        if (_resyncing || _disposed) return;
        _resyncing = true;
        try
        {
            var state = await AppServices.Api.StateAsync();
            if (_disposed) return;
            if (state["sessionId"]?.GetValue<string>() is { } sid && sid != Monitor.SessionId) { Window.BoardEnded(LessonMonitor.ClosedMessage); return; }
            var merged = LessonMonitor.MergeState(state, AppServices.Outbox.Pending(), Model.Objects);
            Editor.Cancel();
            Model.Load(merged, keepImagesFrom: Model.Objects);
            Classroom.ToAll(new JsonObject { ["t"] = "resync" });
            if (AppServices.Outbox.Count == 0 && merged["participants"] is JsonArray parts)
                Classroom.SetParticipants(parts.Where(p => p is not null).Select(p => Participant.From(p!)));
            Log.Info("Resynced from the website");
        }
        catch (Core.Api.ApiException e) { Log.Info($"Resync skipped: {e.Message}"); }
        finally { _resyncing = false; }
    }

    private Microsoft.UI.Dispatching.DispatcherQueueTimer Timer(int ms, Action tick)
    {
        var t = _ui.CreateTimer();
        t.Interval = TimeSpan.FromMilliseconds(ms);
        t.Tick += (_, _) => tick();
        t.Start();
        return t;
    }

    public MainWindow Window { get; }
    public BoardSync Sync { get; }
    public BoardModel Model { get; }
    public BoardEditor Editor { get; }
    public LiveStore Live { get; }
    public LaserStore Laser { get; }
    public BoardCanvas Canvas { get; }
    public RealtimeSocket? Socket { get; }
    public Classroom Classroom { get; }
    public ClassControls Controls { get; }
    public BoardOverlay Overlay { get; }
    public Core.Calculator.SharedCalculator Calc { get; }

    /// <summary>Sends to every pupil (BoardSync calls this from any thread).</summary>
    public void Broadcast(JsonObject m)
    {
        if (_ui.HasThreadAccess) Classroom.ToAll(m);
        else _ui.TryEnqueue(() => { if (!_disposed) Classroom.ToAll(m); });
    }

    private async Task PollParticipantsAsync()
    {
        if (_polling || AppServices.Outbox.Count > 0) return;
        _polling = true;
        try
        {
            var list = await AppServices.Api.ParticipantsAsync();
            if (!_disposed && AppServices.Outbox.Count == 0) Classroom.SetParticipants(list.Where(p => p is not null).Select(p => Participant.From(p!)));
        }
        catch (Core.Api.ApiException) { /* offline or no board: the heartbeat deals with it */ }
        finally { _polling = false; }
    }

    private void PushView()
    {
        var page = Model.CurrentPage;
        var rect = Canvas.Layout.VisibleRect(page);
        var view = new JsonObject
        {
            ["page"] = page,
            ["rect"] = rect is { } r ? new JsonObject { ["x"] = r.X, ["y"] = r.Y, ["w"] = r.W, ["h"] = r.H } : null,
        };
        Classroom.SendView(view);
    }

    /// <summary>The network came back or the PC woke: reconnect realtime now.</summary>
    public void Reconnect() => Socket?.Reconnect();

    /// <summary>The pen settings changed in the Settings dialog: apply them to the canvas now.</summary>
    public void ApplyInputSettings()
    {
        Canvas.Router.Settings = InputSettings.From(AppServices.Settings);
        Canvas.LowLatency = AppServices.Settings.LowLatency;
    }

    public void SaveToolSettings()
    {
        var s = AppServices.Settings;
        s.Straighten = Editor.Straighten;
        s.PatternNext = Editor.PatternNext.Next;
        AppServices.SaveSettings();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _poll.Stop(); _ping.Stop(); _view.Stop(); _heartbeat.Stop(); _wakeTick.Stop(); _ownPing.Stop();
        AppServices.Outbox.SizeChanged -= OnOutboxSize;
        Windows.Networking.Connectivity.NetworkInformation.NetworkStatusChanged -= OnNetworkChanged;
        Window.VisibilityChanged -= OnVisibilityChanged;
        Editor.Cancel();
        SaveToolSettings();
        Classroom.Dispose();
        if (Socket is not null) _ = Socket.DisposeAsync().AsTask();
    }
}
