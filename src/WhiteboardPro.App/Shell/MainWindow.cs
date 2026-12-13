using System.Text.Json.Nodes;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WhiteboardPro.Core.Diagnostics;
using WhiteboardPro.Core.Setup;

namespace WhiteboardPro.App.Shell;

/// <summary>
/// The one window. Flow (as the Tauri app's App.tsx): key setup → idle ("Start whiteboard") → board,
/// with an offline screen that retries every 5 s. Also owns dialogs (WinUI allows one ContentDialog at
/// a time, so they're queued), the close guard and the update check.
/// </summary>
public sealed class MainWindow : Window
{
    private readonly Grid _root = new();
    private readonly StartView _start = new();
    private readonly SemaphoreSlim _dialogGate = new(1, 1);
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _retry;
    private StartPhase _phase;
    private string? _note;
    private bool _closing, _exiting;
    private UIElement? _board;

    public MainWindow()
    {
        Title = "Whiteboard Pro";
        Content = _root;
        _root.Background = Theme.Brush(Theme.Workspace);
        _root.Children.Add(_start);
        Hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "WhiteboardPro.ico"));
        if (AppWindow.Presenter is OverlappedPresenter op) { op.Maximize(); op.PreferredMinimumWidth = 900; op.PreferredMinimumHeight = 600; }
        AppWindow.Closing += OnClosing;

        _retry = DispatcherQueue.CreateTimer();
        _retry.Interval = StartupFlow.OfflineRetry;
        _retry.Tick += (_, _) => { if (_phase == StartPhase.Offline) _ = LoadAsync(); };

        _start.KeySaved += () => { _note = null; AppServices.Outbox.Resume(); _ = LoadAsync(); };
        PendingWrites = () => AppServices.Outbox.Count;
        var outbox = AppServices.Outbox;
        outbox.KeyRejected += () => DispatcherQueue.TryEnqueue(KeyRejected);
        outbox.SessionGone += () => DispatcherQueue.TryEnqueue(() => { if (_board is not null) BoardEnded("The lesson was ended on the website."); });
        outbox.Start();
        _start.StartRequested += () => _ = StartBoardAsync();
        _root.Loaded += (_, _) =>
        {
            _ = LoadAsync();
            _ = Services.Updater.CheckOnStartupAsync(this);
        };
    }

    public nint Hwnd { get; }
    public bool LessonOpen => _board is not null;

    /// <summary>Number of writes still waiting in the outbox (for the close guard).</summary>
    public Func<int>? PendingWrites { get; set; }

    // ---- Phases -----------------------------------------------------------------------------

    private async Task LoadAsync()
    {
        if (_phase != StartPhase.Offline) _start.ShowLoading();
        StartOutcome r;
        try { r = await StartupFlow.LoadAsync(AppServices.Http, AppServices.Keys); }
        catch (Exception e) { Log.Error("Loading failed", e); r = new StartOutcome(StartPhase.Offline); }
        Apply(r);
    }

    private async Task StartBoardAsync()
    {
        _start.ShowIdle(null, busy: true);
        StartOutcome r;
        try { r = await StartupFlow.StartAsync(AppServices.Http, AppServices.Keys); }
        catch (Exception e) { Log.Error("Starting failed", e); r = new StartOutcome(StartPhase.Idle, Note: "Couldn't start the board. Check the connection and try again."); }
        Apply(r);
    }

    private void Apply(StartOutcome r)
    {
        _phase = r.Phase;
        if (r.Note is not null) _note = r.Note;
        if (r.Phase == StartPhase.Offline) _retry.Start(); else _retry.Stop();
        switch (r.Phase)
        {
            case StartPhase.Setup:
                _start.ShowSetup(_note, new KeySetup(AppServices.Http, AppServices.Keys, AppServices.Settings, AppServices.SaveSettings));
                _note = null;
                break;
            case StartPhase.Offline: _start.ShowOffline(_note); break;
            case StartPhase.Idle: _start.ShowIdle(_note); break;
            case StartPhase.Board: ShowBoard(r.State!); break;
        }
    }

    private void ShowBoard(JsonObject state)
    {
        Log.Info($"Joining board {state["sessionId"]}");
        _board = Board.BoardFactory.Create(this, state);
        _root.Children.Add(_board);
        _start.Visibility = Visibility.Collapsed;
        Platform.KeepAwake.Set(true);
    }

    /// <summary>The board ended (on the website, idle for 12 h, or "End session"): back to the idle screen.</summary>
    public void BoardEnded(string? why)
    {
        if (_board is not null) { _root.Children.Remove(_board); (_board as IDisposable)?.Dispose(); _board = null; }
        Platform.KeepAwake.Set(false);
        _note = why;
        _start.Visibility = Visibility.Visible;
        Apply(new StartOutcome(StartPhase.Idle, Note: why));
    }

    /// <summary>The website stopped accepting the key: ask for a new one. Nothing drawn is lost (the outbox is paused, not cleared).</summary>
    public void KeyRejected()
    {
        if (_board is not null) { _root.Children.Remove(_board); (_board as IDisposable)?.Dispose(); _board = null; }
        Platform.KeepAwake.Set(false);
        _start.Visibility = Visibility.Visible;
        _note = "The website stopped accepting this computer's key (it may have been revoked). Paste a new one — nothing you drew is lost.";
        Apply(new StartOutcome(StartPhase.Setup));
    }

    public void SignOut()
    {
        new KeySetup(AppServices.Http, AppServices.Keys, AppServices.Settings, AppServices.SaveSettings).SignOut();
        if (_board is not null) { _root.Children.Remove(_board); (_board as IDisposable)?.Dispose(); _board = null; }
        Platform.KeepAwake.Set(false);
        _start.Visibility = Visibility.Visible;
        Apply(new StartOutcome(StartPhase.Setup));
    }

    // ---- Dialogs ----------------------------------------------------------------------------

    public async Task<ContentDialogResult> ShowDialogAsync(ContentDialog dialog)
    {
        await _dialogGate.WaitAsync();
        try
        {
            dialog.XamlRoot = _root.XamlRoot;
            dialog.RequestedTheme = ElementTheme.Light;
            return await dialog.ShowAsync();
        }
        finally { _dialogGate.Release(); }
    }

    public Task ShowMessageAsync(string title, string message) =>
        ShowDialogAsync(new ContentDialog { Title = title, Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap }, CloseButtonText = "OK" });

    public async Task<bool> ConfirmAsync(string title, string message, string yes, string no = "Cancel", bool danger = false)
    {
        var d = new ContentDialog { Title = title, Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap }, PrimaryButtonText = yes, CloseButtonText = no, DefaultButton = danger ? ContentDialogButton.Close : ContentDialogButton.Primary };
        return await ShowDialogAsync(d) == ContentDialogResult.Primary;
    }

    // ---- Close guard ------------------------------------------------------------------------

    private async void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_exiting) return;
        int n = PendingWrites?.Invoke() ?? 0;
        if (n <= 0) { Shutdown(); return; }
        args.Cancel = true;
        if (_closing) return;
        _closing = true;
        try
        {
            var close = await ConfirmAsync("Still saving",
                $"{n} change{(n == 1 ? " is" : "s are")} still being saved to the website.\n\nClose anyway? They're kept on this computer and sent next time you open Whiteboard Pro.",
                "Close anyway", "Keep open", danger: true);
            if (close) { _exiting = true; Shutdown(); Close(); }
        }
        finally { _closing = false; }
    }

    private void Shutdown()
    {
        (_board as IDisposable)?.Dispose();
        Platform.KeepAwake.Set(false);
        Log.Info("Closing");
    }

    public void ExitForUpdate()
    {
        _exiting = true;
        Shutdown();
        Application.Current.Exit();
    }
}
