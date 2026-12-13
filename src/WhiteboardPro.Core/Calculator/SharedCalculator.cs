using System.Text.Json.Nodes;
using WhiteboardPro.Core.Realtime;

namespace WhiteboardPro.Core.Calculator;

/// <summary>
/// The teacher's calculator that pupils see (pro-board.tsx calc*): either side can press keys; every
/// change goes out as <c>{ t: "calc", view }</c>, and <c>{ t: "calcon", on, docked }</c> shows or hides it.
/// </summary>
public sealed class SharedCalculator
{
    private readonly Classroom _room;

    public SharedCalculator(Classroom room, CalcEngine engine)
    {
        _room = room;
        Engine = engine;
        State = engine.Initial();
        room.PupilReady += pid =>
        {
            room.SendTo(pid, CalcOn());
            if (On) room.SendTo(pid, View());
        };
        room.PupilMessage += (pid, m) =>
        {
            if (m["t"]?.GetValue<string>() != "calc" || !engine.IsCalcState(m["view"])) return;
            State = (JsonObject)m["view"]!.DeepClone();
            room.ToAll(View(), except: pid);
            Changed?.Invoke();
        };
    }

    public CalcEngine Engine { get; }
    public JsonObject State { get; private set; }
    public bool On { get; private set; }
    public bool Docked { get; private set; } = true;
    public event Action? Changed;

    private JsonObject View() => new() { ["t"] = "calc", ["view"] = State.DeepClone() };
    private JsonObject CalcOn() => On ? new() { ["t"] = "calcon", ["on"] = true, ["docked"] = Docked } : new() { ["t"] = "calcon", ["on"] = false, ["docked"] = Docked };

    public void Toggle()
    {
        On = !On;
        _room.ToAll(CalcOn());
        if (On) _room.ToAll(View());
        Changed?.Invoke();
    }

    public void Close()
    {
        if (!On) return;
        On = false;
        _room.ToAll(new JsonObject { ["t"] = "calcon", ["on"] = false });
        Changed?.Invoke();
    }

    public void ToggleDock()
    {
        Docked = !Docked;
        _room.ToAll(new JsonObject { ["t"] = "calcon", ["on"] = true, ["docked"] = Docked });
        Changed?.Invoke();
    }

    public void Press(string keyId)
    {
        State = Engine.Press(State, keyId, "george");
        _room.ToAll(View());
        Changed?.Invoke();
    }

    public void ClearLog()
    {
        State = CalcEngine.ClearKeys(State);
        _room.ToAll(View());
        Changed?.Invoke();
    }
}
