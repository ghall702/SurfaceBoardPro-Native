using System.Text.Json.Nodes;
using WhiteboardPro.Core.Api;
using WhiteboardPro.Core.Board;

namespace WhiteboardPro.Core.Realtime;

/// <summary>The durable classroom writes (all go through the outbox).</summary>
public interface IClassroomWrites
{
    Task<ApiResult> UpdateParticipant(string id, JsonObject patch);
    Task<ApiResult> SetAllDrawing(bool canDraw);
    Task<ApiResult> EyesOnMe(bool on);
    Task<ApiResult> Split(JsonObject split);
    Task<ApiResult> ScreenEvent(bool fit, int w, int h);
}

public sealed record StudentTools(bool Lasso = false, bool Protractor = false, bool Ruler = false, bool HangmanTyping = false, bool Zoom = false)
{
    public JsonObject ToJson() => new() { ["lasso"] = Lasso, ["protractor"] = Protractor, ["ruler"] = Ruler, ["hangmanTyping"] = HangmanTyping, ["zoom"] = Zoom };

    /// <summary>Older sessions pre-date explicit defaults (no hangmanTyping), so their extras start safely off.</summary>
    public static StudentTools From(JsonNode? n) => n is JsonObject o && o["hangmanTyping"] is not null
        ? new(B(o["lasso"]), B(o["protractor"]), B(o["ruler"]), B(o["hangmanTyping"]), B(o["zoom"]))
        : new();

    private static bool B(JsonNode? n) => n is JsonValue v && v.TryGetValue<bool>(out var b) && b;
}

/// <summary>What a pupil is showing with their own tools (the "Using ruler" badges and read-only overlays).</summary>
public sealed class StudentToolState
{
    public bool Lasso { get; set; }
    public JsonObject? Protractor { get; set; }
    public JsonObject? Ruler { get; set; }
    public bool Any => Lasso || Protractor is not null || Ruler is not null;
}

/// <summary>
/// The teacher's classroom controls from pro-board.tsx: per-pupil settings, lock/enable all, eyes on me,
/// split view (page or hangman) with student tools, and the hangman game itself.
/// </summary>
public sealed class ClassControls
{
    private readonly Classroom _room;
    private readonly IClassroomWrites _api;
    private readonly Action<string>? _saveWord;

    public ClassControls(Classroom room, IClassroomWrites api, JsonObject state, string? savedWord = null, Action<string>? saveWord = null)
    {
        _room = room;
        _api = api;
        _saveWord = saveWord;
        AllLocked = state["allLocked"] is JsonValue al && al.TryGetValue<bool>(out var a) && a;
        EyesOnMe = state["eyesOnMe"] is JsonValue eo && eo.TryGetValue<bool>(out var e) && e;
        var split = state["split"] as JsonObject;
        SplitOn = split?["on"] is JsonValue on && on.TryGetValue<bool>(out var s) && s;
        SplitSrc = Str(split?["src"]);
        SplitWork = Str(split?["work"]);
        Tools = StudentTools.From(split?["tools"]);
        Hm = HmPublic.From(split?["hm"]);
        HmWord = savedWord ?? "";
        room.PupilMessage += OnPupil;
        // One-time migration of active boards from the old permissive defaults.
        if (split?["tools"] is not JsonObject t || t["hangmanTyping"] is null) PushSplit();
    }

    private static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    public bool AllLocked { get; private set; }
    public bool EyesOnMe { get; private set; }
    public bool SplitOn { get; private set; }
    public string? SplitSrc { get; private set; }
    public string? SplitWork { get; private set; }
    public StudentTools Tools { get; private set; }
    public HmPublic? Hm { get; private set; }
    /// <summary>The hangman answer: only ever on this computer.</summary>
    public string HmWord { get; private set; }
    public Dictionary<string, StudentToolState> PupilTools { get; } = new();

    public event Action? Changed;

    // ---- pupils ----

    /// <summary>patchPart: change locally, save, then tell that pupil to re-read their pen.</summary>
    public void Patch(string id, JsonObject patch)
    {
        _room.Patch(id, p =>
        {
            if (patch["status"] is JsonValue st) p.Status = st.GetValue<string>();
            if (patch["color"] is JsonValue c) p.Color = c.GetValue<string>();
            if (patch["width"] is JsonValue w) p.Width = w.GetValue<double>();
            if (patch["canDraw"] is JsonValue d) p.CanDraw = d.GetValue<bool>();
            if (patch["canErase"] is JsonValue er) p.CanErase = er.GetValue<bool>();
        });
        _ = After(_api.UpdateParticipant(id, patch), () => _room.SendTo(id, new JsonObject { ["t"] = "pen" }));
        Changed?.Invoke();
    }

    public void Accept(string id) => Patch(id, new JsonObject { ["status"] = "accepted", ["canDraw"] = !AllLocked });
    public void Decline(string id) => Patch(id, new JsonObject { ["status"] = "declined" });
    public void Remove(string id) => Patch(id, new JsonObject { ["status"] = "removed" });

    public void LockAll(bool locked)
    {
        AllLocked = locked;
        foreach (var p in _room.Participants) p.CanDraw = !locked;
        _ = After(_api.SetAllDrawing(!locked), () => _room.ToAll(new JsonObject { ["t"] = "pen" }));
        Changed?.Invoke();
    }

    public void ToggleEyesOnMe()
    {
        EyesOnMe = !EyesOnMe;
        _room.ToAll(new JsonObject { ["t"] = "eyes", ["on"] = EyesOnMe });
        _ = _api.EyesOnMe(EyesOnMe);
        Changed?.Invoke();
    }

    // ---- split view, student tools, hangman ----

    public JsonObject SplitJson() => new()
    {
        ["on"] = SplitOn, ["src"] = SplitSrc, ["work"] = SplitWork, ["tools"] = Tools.ToJson(), ["hm"] = Hm?.ToJson(),
    };

    private void PushSplit()
    {
        var split = SplitJson();
        _room.ToAll(new JsonObject { ["t"] = "split", ["split"] = split.DeepClone() });
        _ = _api.Split(split);
        Changed?.Invoke();
    }

    /// <summary>Turn split view on with a reference page (or "hangman") on the left, working on <paramref name="work"/>; off with on = false.</summary>
    public void ApplySplit(bool on, string? src, string? work)
    {
        SplitOn = on; SplitSrc = src; SplitWork = work;
        PushSplit();
    }

    public void SetTools(StudentTools tools) { Tools = tools; PushSplit(); }

    public bool StartHangman(string raw)
    {
        var word = Hangman.CleanWord(raw);
        if (word is null) return false;
        HmWord = word;
        _saveWord?.Invoke(word);
        Hm = Hangman.NewGame(word);
        PushSplit();
        return true;
    }

    public void GuessLetter(string letter)
    {
        if (Hm is null || HmWord.Length == 0) return;
        var next = Hangman.Guess(HmWord, Hm, letter);
        if (next == Hm) return;
        Hm = next;
        PushSplit();
    }

    public void RevealHangman()
    {
        if (Hm is null) return;
        Hm = Hangman.Reveal(HmWord, Hm);
        PushSplit();
    }

    // ---- resize pages to fit a pupil's screen ----

    public void LogScreen(bool fit, double w, double h) => _ = _api.ScreenEvent(fit, (int)Math.Round(w), (int)Math.Round(h));

    private void OnPupil(string pid, JsonObject m)
    {
        switch (m["t"]?.GetValue<string>())
        {
            case "hmguess":
                if (Tools.HangmanTyping && SplitOn && SplitSrc == "hangman") GuessLetter(m["id"]?.ToString() ?? "");
                break;
            case "toolstate":
                var kind = m["id"]?.ToString() ?? "";
                if (!PupilTools.TryGetValue(pid, out var st)) PupilTools[pid] = st = new StudentToolState();
                bool on = m["on"] is JsonValue ov && ov.TryGetValue<bool>(out var b) && b;
                if (kind == "lasso") st.Lasso = on;
                else if (kind == "protractor") st.Protractor = on ? m["view"]?.DeepClone() as JsonObject : null;
                else if (kind == "ruler") st.Ruler = on ? m["view"]?.DeepClone() as JsonObject : null;
                else return;
                Changed?.Invoke();
                break;
        }
    }

    private static async Task After(Task<ApiResult> write, Action then)
    {
        var r = await write.ConfigureAwait(false);
        if (r.Ok) then();
    }
}
