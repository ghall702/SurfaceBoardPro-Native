using System.Diagnostics;
using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics.DirectX;
using WhiteboardPro.Core.Board;
using WhiteboardPro.Core.Diagnostics;
using WhiteboardPro.Core.Input;
using Geometry = WhiteboardPro.Core.Board.Geometry;

namespace WhiteboardPro.App.Board;

/// <summary>
/// The board surface (same design as NativeWrite's InkCanvasHost): one opaque swap chain composed from a
/// dry layer (pages and saved objects, redrawn at most once per frame and only when something changed)
/// and a wet layer (ink being drawn, drafts, lasso, laser, selection) presented straight from the pointer
/// handler for the lowest latency. Pen, touch and mouse go through <see cref="InputRouter"/>.
/// </summary>
internal sealed partial class BoardCanvas : Grid, IInputSink
{
    private readonly CanvasSwapChainPanel _panel;
    private CanvasDevice _device;
    private CanvasSwapChain? _chain;
    private CanvasRenderTarget? _dry;
    private bool _dryDirty = true, _frameScheduled, _inFrame, _wetDirty;
    private readonly BoardRenderer _renderer;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _tick, _follow;
    private readonly KineticScroller _kinetic = new();
    private bool _animating;
    private TimeSpan _lastTick;

    private uint? _inkPointer;
    private string? _inkPage;
    private Vector2 _hover;
    private bool _hoverEraser, _hoverVisible;

    public BoardCanvas(BoardModel model, BoardEditor editor, LiveStore live, LaserStore laser, InputSettings input)
    {
        Model = model; Editor = editor; Live = live; Laser = laser;
        Background = new SolidColorBrush(Theme.Workspace);
        ManipulationMode = ManipulationModes.None;
        IsTabStop = true;
        AllowFocusOnInteraction = true;
        KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;

        _device = CanvasDevice.GetSharedDevice();
        _renderer = new BoardRenderer(new ImageCache(DispatcherQueue));
        _renderer.Images.Loaded += InvalidateDry;
        _panel = new CanvasSwapChainPanel { IsHitTestVisible = false };
        Children.Add(_panel);
        Router = new InputRouter(this, input);

        _tick = DispatcherQueue.CreateTimer();
        _tick.Interval = TimeSpan.FromMilliseconds(15);
        _tick.Tick += (_, _) => OnTick();
        _follow = DispatcherQueue.CreateTimer();
        _follow.Interval = TimeSpan.FromMilliseconds(280);
        _follow.IsRepeating = false;
        _follow.Tick += (_, _) => FollowScroll();

        model.Changed += _ => InvalidateDry();
        model.PagesChanged += () => { Relayout(); InvalidateDry(); };
        model.CurrentPageChanged += _ => { Relayout(); InvalidateDry(); ViewChanged?.Invoke(); };
        editor.WetChanged += InvalidateWet;
        editor.SelectionChanged += InvalidateWet;
        live.Changed += _ => InvalidateWet();
        laser.Changed += () => { EnsureTicking(); InvalidateWet(); };

        SizeChanged += (_, e) =>
        {
            bool first = e.PreviousSize.Width == 0;
            Relayout();
            if (first) Layout.CenterOn(Model.CurrentPage);
            ResizeSurfaces();
        };
        Loaded += (_, _) => { XamlRoot.Changed += OnXamlRootChanged; ResizeSurfaces(); };
        Unloaded += (_, _) =>
        {
            if (XamlRoot is not null) XamlRoot.Changed -= OnXamlRootChanged;
            if (_frameScheduled) { _frameScheduled = false; CompositionTarget.Rendering -= OnFrame; }
            StopAnimation();
            _tick.Stop();
        };

        PointerPressed += OnPointerPressed;
        PointerMoved += OnPointerMoved;
        PointerReleased += OnPointerReleased;
        PointerCanceled += OnPointerCanceled;
        PointerCaptureLost += OnPointerCanceled;
        PointerExited += OnPointerExited;
        PointerWheelChanged += OnWheel;
    }

    public BoardModel Model { get; }
    public BoardEditor Editor { get; }
    public LiveStore Live { get; }
    public LaserStore Laser { get; }
    public InputRouter Router { get; }
    public BoardLayout Layout { get; } = new();
    public ImageCache Images => _renderer.Images;
    public CanvasDevice Device => _device;
    public double NowMs => _clock.Elapsed.TotalMilliseconds;

    /// <summary>Text box being edited (hidden from the canvas while the editor shows it).</summary>
    public string? EditingId { get; set; }
    /// <summary>The view (scroll, zoom, page) changed: update overlays and tell following pupils.</summary>
    public event Action? ViewChanged;
    /// <summary>Right-click / long-press at a page point.</summary>
    public event Action<string, double, double, Vector2>? ContextMenuRequested;
    public event Action? Tapped2;

    private float RasterScale => (float)(XamlRoot?.RasterizationScale ?? 1.0);

    public void Relayout() => Layout.Update(Model.Pages, Model.CurrentPage, ActualWidth, ActualHeight);

    private void OnXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => ResizeSurfaces();

    // ---- view ----

    public void ZoomBy(double factor) => ZoomTo(Layout.Zoom * factor, ActualWidth / 2, ActualHeight / 2);

    public void ZoomTo(double zoom, double cx, double cy)
    {
        Layout.ZoomTo(zoom, cx, cy, Model.Pages, Model.CurrentPage);
        InvalidateDry();
        ViewChanged?.Invoke();
    }

    public void ScrollToPage(string id)
    {
        Relayout();
        Layout.CenterOn(id);
        InvalidateDry();
        ViewChanged?.Invoke();
    }

    private void ScrollBy(double dx, double dy)
    {
        Layout.ScrollBy(dx, dy);
        InvalidateDry();
        ViewChanged?.Invoke();
        _follow.Stop();
        _follow.Start();
    }

    /// <summary>Like the web board: after scrolling stops, the page in the middle becomes current.</summary>
    private void FollowScroll()
    {
        if (Layout.PageAtMiddle() is { } id && id != Model.CurrentPage) Model.GoTo(id);
    }

    // ---- surfaces ----

    private void ResizeSurfaces()
    {
        float w = (float)ActualWidth, h = (float)ActualHeight;
        if (w < 1 || h < 1 || XamlRoot is null) return;
        float dpi = 96f * RasterScale;
        try
        {
            if (_chain is null)
            {
                _chain = new CanvasSwapChain(_device, w, h, dpi, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, CanvasAlphaMode.Ignore);
                _panel.SwapChain = _chain;
            }
            else _chain.ResizeBuffers(w, h, dpi);
            _dry?.Dispose();
            _dry = new CanvasRenderTarget(_device, w, h, dpi);
        }
        catch (Exception ex) when (_device.IsDeviceLost(ex.HResult)) { RecoverDevice(); return; }
        InvalidateDry();
    }

    private void RecoverDevice()
    {
        Log.Info("GPU device lost; recreating the board surface");
        _renderer.Images.Clear();
        _dry?.Dispose(); _dry = null;
        _chain?.Dispose(); _chain = null;
        _panel.SwapChain = null;
        try { _device.RaiseDeviceLost(); } catch { }
        _device = CanvasDevice.GetSharedDevice();
        DispatcherQueue.TryEnqueue(ResizeSurfaces);
    }

    public void InvalidateDry()
    {
        _dryDirty = true;
        if (_frameScheduled) return;
        _frameScheduled = true;
        CompositionTarget.Rendering += OnFrame;
    }

    private void OnFrame(object? sender, object e)
    {
        CompositionTarget.Rendering -= OnFrame;
        _frameScheduled = false;
        _inFrame = true;
        try { if (_dryDirty) RenderDry(); }
        finally { _inFrame = false; }
        PresentWet();
    }

    private void RenderDry()
    {
        if (_dry is null) return;
        _dryDirty = false;
        try
        {
            using var ds = _dry.CreateDrawingSession();
            ds.Clear(Theme.Workspace);
            ds.Antialiasing = CanvasAntialiasing.Antialiased;
            for (int i = 0; i < Layout.Pages.Count; i++)
            {
                var r = Layout.ScreenRect(i);
                if (r.Bottom < -8 || r.Y > ActualHeight + 8) continue;
                var page = Model.Pages[i];
                var rect = new Windows.Foundation.Rect(r.X, r.Y, r.W, r.H);
                if (page.Id == Model.CurrentPage)
                    ds.DrawRoundedRectangle(new Windows.Foundation.Rect(r.X - 5, r.Y - 5, r.W + 10, r.H + 10), 3, 3, Windows.UI.Color.FromArgb(102, 0x25, 0x63, 0xeb), 2);
                ds.FillRectangle(new Windows.Foundation.Rect(r.X, r.Y + 1, r.W, r.H + 1), Windows.UI.Color.FromArgb(18, 15, 23, 42)); // shadow-sm
                using (ds.CreateLayer(1, rect))
                {
                    var old = ds.Transform;
                    ds.Transform = Matrix3x2.CreateScale((float)Layout.Scale) * Matrix3x2.CreateTranslation((float)r.X, (float)r.Y);
                    _renderer.DrawBackground(ds, page, _device);
                    foreach (var o in Model.ForPage(page.Id))
                        if (o.Id != EditingId) _renderer.DrawObject(ds, _device, o);
                    ds.Transform = old;
                }
            }
        }
        catch (Exception ex) when (_device.IsDeviceLost(ex.HResult)) { RecoverDevice(); }
        catch (Exception ex) { Log.Error("Drawing the board failed", ex); }
    }

    private void PresentWet()
    {
        _wetDirty = false;
        if (_chain is null || _dry is null) return;
        try
        {
            using (var ds = _chain.CreateDrawingSession(Theme.Workspace))
            {
                ds.DrawImage(_dry, 0, 0);
                DrawWet(ds);
            }
            _chain.Present(0);
        }
        catch (Exception ex) when (_device.IsDeviceLost(ex.HResult)) { RecoverDevice(); }
    }

    /// <summary>Present wet ink straight from the pointer handler (the "Low-latency ink" setting).</summary>
    public bool LowLatency { get; set; } = true;

    public void InvalidateWet()
    {
        if (_wetDirty || _inFrame) return;
        if (_frameScheduled) return; // the pending frame presents anyway
        if (!LowLatency)
        {
            // Wait for the next compositor frame instead of presenting from the pointer handler.
            _frameScheduled = true;
            CompositionTarget.Rendering += OnFrame;
            return;
        }
        _wetDirty = true;
        PresentWet();
    }

    private void DrawWet(CanvasDrawingSession ds)
    {
        float s = (float)Layout.Scale;
        for (int i = 0; i < Layout.Pages.Count; i++)
        {
            var r = Layout.ScreenRect(i);
            if (r.Bottom < -8 || r.Y > ActualHeight + 8) continue;
            var pid = Model.Pages[i].Id;
            var old = ds.Transform;
            ds.Transform = Matrix3x2.CreateScale(s) * Matrix3x2.CreateTranslation((float)r.X, (float)r.Y);
            using (ds.CreateLayer(1, new Windows.Foundation.Rect(0, 0, Model.Pages[i].Width, Model.Pages[i].Height)))
            {
                foreach (var li in Live.ForPage(pid)) _renderer.DrawLive(ds, _device, li);
                if (Editor.Draft is { } d && d.Page == pid) _renderer.DrawObject(ds, _device, d);
                BoardRenderer.DrawLaser(ds, Laser, pid);
            }
            if (Editor.LassoPath is { } lp && lp.Page == pid) BoardRenderer.DrawLasso(ds, lp.Poly, s);
            ds.Transform = old;
            DrawSelection(ds, pid, r);
        }
        if (_hoverVisible && _hoverEraser)
            ds.DrawCircle(_hover, (float)(BoardEditor.EraserTolerance * s), Windows.UI.Color.FromArgb(160, 100, 116, 139), 1);
        _renderer.PruneLive(Live);
    }

    private void DrawSelection(CanvasDrawingSession ds, string pid, Box pageRect)
    {
        var sel = Editor.Selected.Select(Model.Get).Where(o => o is not null && o.Page == pid).ToList();
        // One box object or a group: the overlay draws the frame and handles (SelectionBox / MultiBox).
        if (sel.Count != 1 || Handles.HasHandles(sel[0]!)) return;
        float s = (float)Layout.Scale;
        var stroke = new CanvasStrokeStyle { DashStyle = CanvasDashStyle.Dash };
        foreach (var o in sel)
        {
            var b = Geometry.BBox(o!);
            var rect = new Windows.Foundation.Rect(pageRect.X + b.X * s - 4, pageRect.Y + b.Y * s - 4, b.W * s + 8, b.H * s + 8);
            var old = ds.Transform;
            if (o!.RotV != 0) ds.Transform = Matrix3x2.CreateRotation((float)o.RotV, new Vector2((float)(rect.X + rect.Width / 2), (float)(rect.Y + rect.Height / 2))) * old;
            ds.DrawRectangle(rect, Theme.Primary, 1.5f, stroke);
            ds.Transform = old;
        }
    }

    // ---- ticking (ink flush, hold-to-straighten, laser fade, inertia) ----

    private void EnsureTicking()
    {
        if (!_tick.IsRunning) _tick.Start();
    }

    private void OnTick()
    {
        bool busy = false;
        if (Editor.NeedsTicks) { Editor.Tick(NowMs); busy = true; }
        if (Laser.Any) { Laser.Prune(); InvalidateWet(); busy = true; }
        if (!busy) _tick.Stop();
    }

    private void StartAnimation()
    {
        if (_animating) return;
        _animating = true;
        _lastTick = TimeSpan.Zero;
        CompositionTarget.Rendering += OnRendering;
    }

    private void StopAnimation()
    {
        if (!_animating) return;
        _animating = false;
        CompositionTarget.Rendering -= OnRendering;
    }

    private void OnRendering(object? sender, object e)
    {
        var t = ((RenderingEventArgs)e).RenderingTime;
        float dt = _lastTick == TimeSpan.Zero ? 1 / 60f : (float)(t - _lastTick).TotalSeconds;
        _lastTick = t;
        if (dt <= 0) return;
        var d = _kinetic.Step(dt);
        if (d != Vector2.Zero) ScrollBy(-d.X, -d.Y);
        if (!_kinetic.IsActive) StopAnimation();
    }

    // ---- IInputSink ----

    private static double PressureOf(PointerSample s, PointerKind kind) =>
        kind == PointerKind.Pen && !float.IsNaN(s.Pressure) && s.Pressure > 0 ? s.Pressure : 0.5;

    private PointerKind _inkKind;

    public void InkBegin(uint pointerId, PointerKind kind, InkIntent intent, PointerSample sample)
    {
        _kinetic.Stop();
        Relayout();
        var page = Layout.PageAt(sample.Position.X, sample.Position.Y);
        if (page is null) { _inkPointer = null; return; } // started on the workspace, not a page
        _inkPointer = pointerId;
        _inkPage = page;
        _inkKind = kind;
        var (x, y) = Layout.ToPage(page, sample.Position.X, sample.Position.Y);
        var si = intent switch { InkIntent.Eraser => StrokeIntent.Eraser, InkIntent.Lasso => StrokeIntent.Lasso, _ => StrokeIntent.ActiveTool };
        Editor.Down(page, x, y, PressureOf(sample, kind), NowMs, si);
        EnsureTicking();
        InvalidateWet();
    }

    public void InkContinue(uint pointerId, ReadOnlySpan<PointerSample> samples)
    {
        if (_inkPointer != pointerId || _inkPage is null) return;
        var pts = new List<Pt>(samples.Length);
        foreach (var s in samples)
        {
            var (x, y) = Layout.ToPage(_inkPage, s.Position.X, s.Position.Y);
            pts.Add(new Pt(x, y, PressureOf(s, _inkKind)));
        }
        Editor.Move(pts, NowMs);
        InvalidateWet();
    }

    public void InkEnd(uint pointerId, bool discard)
    {
        if (_inkPointer != pointerId) return;
        _inkPointer = null;
        _inkPage = null;
        if (discard) Editor.Cancel(); else Editor.Up(NowMs);
        InvalidateWet();
    }

    public void GestureStarted() => _kinetic.Stop();
    public void Pan(Vector2 deltaDip) => ScrollBy(-deltaDip.X, -deltaDip.Y);

    public void Manipulate(Vector2 previousCentroid, Vector2 centroid, float scale)
    {
        if (Math.Abs(scale - 1) > 0.0001f) Layout.ZoomTo(Layout.Zoom * scale, centroid.X, centroid.Y, Model.Pages, Model.CurrentPage);
        ScrollBy(-(centroid.X - previousCentroid.X), -(centroid.Y - previousCentroid.Y));
    }

    public void GestureEnded(Vector2 velocity)
    {
        if (velocity == Vector2.Zero || Theme.ReduceMotion) return;
        _kinetic.Start(velocity);
        if (_kinetic.IsActive) StartAnimation();
    }

    public void Tap(Vector2 position, PointerKind kind)
    {
        if (Editor.Selected.Count > 0) Editor.Select([]);
        Tapped2?.Invoke();
    }

    public void ContextRequested(Vector2 position)
    {
        Relayout();
        if (Layout.PageAt(position.X, position.Y) is { } page)
        {
            var (x, y) = Layout.ToPage(page, position.X, position.Y);
            ContextMenuRequested?.Invoke(page, x, y, position);
        }
    }

    public void Hover(Vector2? position, bool eraser)
    {
        bool show = position is not null && (eraser || Editor.Tool == Tool.Eraser);
        if (!show && !_hoverVisible) return;
        _hoverVisible = show;
        _hoverEraser = show;
        if (position is { } p) _hover = p;
        InvalidateWet();
    }

    public void ZoomAt(Vector2 focal, float factor) => ZoomTo(Layout.Zoom * factor, focal.X, focal.Y);

    // ---- pointer plumbing (from NativeWrite) ----

    private static PointerKind KindOf(PointerDeviceType t) => t switch
    {
        PointerDeviceType.Pen => PointerKind.Pen,
        PointerDeviceType.Touch => PointerKind.Touch,
        _ => PointerKind.Mouse,
    };

    private PointerInputEvent Build(PointerRoutedEventArgs e, PointerAction action, bool includeHistory)
    {
        var kind = KindOf(e.Pointer.PointerDeviceType);
        var current = e.GetCurrentPoint(this);
        PointerSample[] samples;
        if (includeHistory)
        {
            var pts = e.GetIntermediatePoints(this);
            samples = new PointerSample[Math.Max(1, pts.Count)];
            if (pts.Count == 0) samples[0] = ToSample(current, kind);
            else for (int i = 0; i < pts.Count; i++) samples[pts.Count - 1 - i] = ToSample(pts[i], kind);
        }
        else samples = [ToSample(current, kind)];

        var props = current.Properties;
        float contact = 0;
        if (kind == PointerKind.Touch)
        {
            var r = props.ContactRect;
            contact = (float)Math.Max(r.Width, r.Height);
        }
        return new PointerInputEvent
        {
            PointerId = e.Pointer.PointerId,
            Kind = kind,
            Action = action,
            Samples = samples,
            IsEraser = props.IsEraser || props.IsInverted,
            IsBarrelButtonPressed = props.IsBarrelButtonPressed,
            IsLeftButton = props.IsLeftButtonPressed || (kind == PointerKind.Mouse && action == PointerAction.Up),
            IsRightButton = props.IsRightButtonPressed,
            IsMiddleButton = props.IsMiddleButtonPressed,
            ContactSizeDip = contact,
            TouchConfident = kind != PointerKind.Touch || props.TouchConfidence,
        };
    }

    private static PointerSample ToSample(PointerPoint p, PointerKind kind)
    {
        var pr = p.Properties;
        float pressure = kind == PointerKind.Pen ? pr.Pressure : float.NaN;
        return new PointerSample(new Vector2((float)p.Position.X, (float)p.Position.Y), pressure, pr.XTilt, pr.YTilt, p.Timestamp);
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        CapturePointer(e.Pointer);
        Focus(FocusState.Pointer);
        Router.Process(Build(e, PointerAction.Down, includeHistory: false));
        e.Handled = true;
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        var action = e.Pointer.IsInContact ? PointerAction.Move : PointerAction.Hover;
        if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse && !e.Pointer.IsInContact) action = PointerAction.Move;
        Router.Process(Build(e, action, includeHistory: e.Pointer.IsInContact));
        e.Handled = true;
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        Router.Process(Build(e, PointerAction.Up, includeHistory: true));
        ReleasePointerCapture(e.Pointer);
        e.Handled = true;
    }

    private void OnPointerCanceled(object sender, PointerRoutedEventArgs e) => Router.Process(Build(e, PointerAction.Cancel, includeHistory: false));

    private void OnPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (!e.Pointer.IsInContact) Router.Process(Build(e, PointerAction.Leave, includeHistory: false));
    }

    private void OnWheel(object sender, PointerRoutedEventArgs e)
    {
        var p = e.GetCurrentPoint(this);
        var mods = e.KeyModifiers;
        Router.ProcessWheel(new Vector2((float)p.Position.X, (float)p.Position.Y), p.Properties.MouseWheelDelta,
            p.Properties.IsHorizontalMouseWheel, mods.HasFlag(Windows.System.VirtualKeyModifiers.Control), mods.HasFlag(Windows.System.VirtualKeyModifiers.Shift));
        e.Handled = true;
    }
}
