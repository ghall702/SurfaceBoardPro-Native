using System.Numerics;
using WhiteboardPro.Core.Input;
using WhiteboardPro.Core.Settings;

namespace WhiteboardPro.Tests;

/// <summary>The brief's input rules, on top of the router shared with NativeWrite.</summary>
public class WhiteboardInputTests
{
    private sealed class Sink : IInputSink
    {
        public readonly List<string> Log = new();
        public void InkBegin(uint id, PointerKind k, InkIntent i, PointerSample s) => Log.Add($"begin:{k}:{i}");
        public void InkContinue(uint id, ReadOnlySpan<PointerSample> s) => Log.Add("ink");
        public void InkEnd(uint id, bool discard) => Log.Add(discard ? "discard" : "end");
        public void GestureStarted() => Log.Add("gstart");
        public void Pan(Vector2 d) => Log.Add("pan");
        public void Manipulate(Vector2 a, Vector2 b, float s) => Log.Add("manip");
        public void GestureEnded(Vector2 v) => Log.Add("gend");
        public void Tap(Vector2 p, PointerKind k) => Log.Add("tap");
        public void ContextRequested(Vector2 p) => Log.Add("context");
        public void Hover(Vector2? p, bool e) { }
        public void ZoomAt(Vector2 f, float factor) => Log.Add("zoom");
    }

    private ulong _t = 5_000_000;

    private PointerInputEvent E(uint id, PointerKind k, PointerAction a, float x, float y, ulong atMs = 8, float contact = 10,
        bool left = false, bool middle = false, bool eraser = false, bool barrel = false)
    {
        _t += atMs * 1000;
        return new PointerInputEvent
        {
            PointerId = id, Kind = k, Action = a, ContactSizeDip = contact, IsLeftButton = left, IsMiddleButton = middle, IsEraser = eraser, IsBarrelButtonPressed = barrel,
            Samples = [new PointerSample(new Vector2(x, y), k == PointerKind.Pen ? 0.6f : float.NaN, 0, 0, _t)],
        };
    }

    private static InputRouter Router(Sink s, AppSettings? settings = null) => new(s, InputSettings.From(settings ?? new AppSettings()));

    [Fact]
    public void TouchIsNeverInkByDefault()
    {
        var s = new Sink(); var r = Router(s);
        r.Process(E(9, PointerKind.Touch, PointerAction.Down, 0, 0, 2000));
        r.Process(E(9, PointerKind.Touch, PointerAction.Move, 0, 60));
        r.Process(E(9, PointerKind.Touch, PointerAction.Up, 0, 90));
        Assert.DoesNotContain(s.Log, l => l.StartsWith("begin"));
        Assert.Contains("pan", s.Log);
    }

    [Fact]
    public void TouchWithin250msOfPenUpIsPalm_ButNotAfter()
    {
        var s = new Sink(); var r = Router(s);
        r.Process(E(1, PointerKind.Pen, PointerAction.Down, 0, 0));
        r.Process(E(1, PointerKind.Pen, PointerAction.Up, 10, 0));
        r.Process(E(1, PointerKind.Pen, PointerAction.Leave, 10, 0, 1));
        r.Process(E(7, PointerKind.Touch, PointerAction.Down, 50, 50, 200));
        r.Process(E(7, PointerKind.Touch, PointerAction.Move, 50, 120));
        r.Process(E(7, PointerKind.Touch, PointerAction.Up, 50, 150));
        Assert.DoesNotContain("gstart", s.Log);
        r.Process(E(8, PointerKind.Touch, PointerAction.Down, 50, 50, 1200));
        Assert.Contains("gstart", s.Log);
    }

    [Fact]
    public void PenInRangeInTheLastSecondRejectsTouch()
    {
        var s = new Sink(); var r = Router(s);
        r.Process(E(1, PointerKind.Pen, PointerAction.Hover, 0, 0, 2000));
        r.Process(E(7, PointerKind.Touch, PointerAction.Down, 50, 50, 900));
        Assert.DoesNotContain("gstart", s.Log);
        r.Process(E(7, PointerKind.Touch, PointerAction.Up, 50, 50));
        r.Process(E(8, PointerKind.Touch, PointerAction.Down, 50, 50, 1200)); // pen went quiet over a second ago
        Assert.Contains("gstart", s.Log);
    }

    [Fact]
    public void BigContactIsPalm_UnlessPalmRejectionIsOff()
    {
        var s = new Sink(); var r = Router(s);
        r.Process(E(7, PointerKind.Touch, PointerAction.Down, 50, 50, 2000, contact: 51));
        Assert.DoesNotContain("gstart", s.Log);
        var s2 = new Sink(); var r2 = Router(s2, new AppSettings { PalmRejection = false });
        r2.Process(E(7, PointerKind.Touch, PointerAction.Down, 50, 50, 2000, contact: 80));
        Assert.Contains("gstart", s2.Log);
    }

    [Fact]
    public void FingerDrawsWhenTurnedOn()
    {
        var s = new Sink(); var r = Router(s, new AppSettings { FingerDraws = true });
        r.Process(E(7, PointerKind.Touch, PointerAction.Down, 50, 50, 2000));
        Assert.Contains("begin:Touch:ActiveTool", s.Log);
    }

    [Fact]
    public void MouseLeftDrawsMiddlePans()
    {
        var s = new Sink(); var r = Router(s);
        r.Process(E(1, PointerKind.Mouse, PointerAction.Down, 0, 0, left: true));
        r.Process(E(1, PointerKind.Mouse, PointerAction.Up, 9, 0));
        Assert.Equal("begin:Mouse:ActiveTool", s.Log[0]);
        s.Log.Clear();
        r.Process(E(1, PointerKind.Mouse, PointerAction.Down, 0, 0, middle: true));
        r.Process(E(1, PointerKind.Mouse, PointerAction.Move, 0, 40));
        r.Process(E(1, PointerKind.Mouse, PointerAction.Up, 0, 50));
        Assert.Equal(["gstart", "pan"], s.Log.Take(2));
    }

    [Theory]
    [InlineData(BarrelAction.Eraser, "begin:Pen:Eraser")]
    [InlineData(BarrelAction.Lasso, "begin:Pen:Lasso")]
    [InlineData(BarrelAction.None, "begin:Pen:ActiveTool")]
    public void BarrelButtonIsConfigurable_EraserEndAlwaysErases(BarrelAction barrel, string expected)
    {
        var s = new Sink(); var r = Router(s, new AppSettings { Barrel = barrel });
        r.Process(E(1, PointerKind.Pen, PointerAction.Down, 0, 0, barrel: true));
        r.Process(E(1, PointerKind.Pen, PointerAction.Up, 0, 0));
        r.Process(E(2, PointerKind.Pen, PointerAction.Down, 0, 0, eraser: true));
        Assert.Equal([expected, "ink", "end", "begin:Pen:Eraser"], s.Log);
    }
}
