using System.Text.Json.Nodes;
using WhiteboardPro.App.Shell;
using WhiteboardPro.Core.Board;
using WhiteboardPro.Core.Diagnostics;
using WhiteboardPro.Core.Input;
using WhiteboardPro.Core.Realtime;

namespace WhiteboardPro.App.Board;

/// <summary>Everything one open lesson needs: the model, the tools, live stores, realtime and the sync path.</summary>
internal sealed class BoardSession : IDisposable
{
    private readonly Microsoft.UI.Dispatching.DispatcherQueue _ui;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _poll, _ping, _view;
    private bool _polling, _disposed;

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
        Canvas = new BoardCanvas(Model, Editor, Live, Laser, InputSettings.From(s));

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
        _poll.Stop(); _ping.Stop(); _view.Stop();
        Editor.Cancel();
        SaveToolSettings();
        Classroom.Dispose();
        if (Socket is not null) _ = Socket.DisposeAsync().AsTask();
    }
}
