using System.Text.Json.Nodes;
using WhiteboardPro.App.Shell;
using WhiteboardPro.Core.Board;
using WhiteboardPro.Core.Input;

namespace WhiteboardPro.App.Board;

/// <summary>Everything one open lesson needs: the model, the tools, live stores and the sync path.</summary>
internal sealed class BoardSession : IDisposable
{
    public BoardSession(MainWindow window, JsonObject state)
    {
        Window = window;
        Sync = new BoardSync(AppServices.Api, Broadcast);
        Model = new BoardModel(Sync);
        Live = new LiveStore();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Laser = new LaserStore(() => clock.Elapsed.TotalMilliseconds);
        var s = AppServices.Settings;
        Editor = new BoardEditor(Model, Live, Laser, new Core.Ink.Patterns.Continuation(s.PatternNext))
        {
            Straighten = s.Straighten,
        };
        Model.Load(state);
        Canvas = new BoardCanvas(Model, Editor, Live, Laser, InputSettings.From(s));
    }

    public MainWindow Window { get; }
    public BoardSync Sync { get; }
    public BoardModel Model { get; }
    public BoardEditor Editor { get; }
    public LiveStore Live { get; }
    public LaserStore Laser { get; }
    public BoardCanvas Canvas { get; }

    /// <summary>Messages to every pupil. Realtime arrives in milestone 4; until then this is a no-op.</summary>
    public event Action<JsonObject>? Outgoing;

    private void Broadcast(JsonObject m) => Outgoing?.Invoke(m);

    public void SaveToolSettings()
    {
        var s = AppServices.Settings;
        s.Straighten = Editor.Straighten;
        s.PatternNext = Editor.PatternNext.Next;
        AppServices.SaveSettings();
    }

    public void Dispose()
    {
        Editor.Cancel();
        SaveToolSettings();
    }
}
