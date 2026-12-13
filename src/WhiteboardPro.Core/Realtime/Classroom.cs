using System.Text.Json.Nodes;
using WhiteboardPro.Core.Board;
using WhiteboardPro.Core.Ink;

namespace WhiteboardPro.Core.Realtime;

/// <summary>A pupil (GET /participants), plus this app's own measurement of their round trip.</summary>
public sealed class Participant
{
    public required string Id { get; init; }
    public string? Name { get; set; }
    public string Device { get; set; } = "";
    public string Status { get; set; } = "pending";
    public string Color { get; set; } = "#111827";
    public double Width { get; set; } = 3;
    public bool CanDraw { get; set; }
    public bool CanErase { get; set; }
    public int? RttMs { get; set; }
    public double? Mbps { get; set; }
    /// <summary>Round trip measured by this app's pings (the web board's rtts map).</summary>
    public (int Rtt, DateTime At)? LocalRtt { get; set; }
    public bool Portrait { get; set; }
    public (double W, double H)? Screen { get; set; }

    public string Label => string.IsNullOrWhiteSpace(Name) ? Device : Name!;

    public static Participant From(JsonNode n) => new()
    {
        Id = n["id"]!.GetValue<string>(),
        Name = n["name"]?.GetValue<string>(),
        Device = n["device"]?.GetValue<string>() ?? "",
        Status = n["status"]?.GetValue<string>() ?? "pending",
        Color = n["color"]?.GetValue<string>() ?? "#111827",
        Width = n["width"]?.GetValue<double>() ?? 3,
        CanDraw = n["canDraw"]?.GetValue<bool>() ?? false,
        CanErase = n["canErase"]?.GetValue<bool>() ?? false,
        RttMs = n["rttMs"] is JsonValue r && r.TryGetValue<double>(out var rd) ? (int)rd : null,
        Mbps = n["mbps"] is JsonValue m && m.TryGetValue<double>(out var md) ? md : null,
    };
}

/// <summary>
/// The teacher's side of the realtime classroom (pro-board.tsx): one broadcast channel per accepted
/// pupil, named from GET /state's channelFor template; pupils' ink, erasing and moves relayed to the rest
/// of the class with the website's ownership and permission rules; pings for the net-quality bar.
/// Handlers run through <c>post</c> (the UI thread).
/// </summary>
public sealed class Classroom : IDisposable
{
    public const double PingEveryMs = 3000;

    private readonly BoardModel _model;
    private readonly LiveStore _live;
    private readonly BoardEditor _editor;
    private readonly RealtimeSocket? _socket;
    private readonly string _template;
    private readonly Action<Action> _post;
    private readonly Func<double> _now;
    private readonly Action<Action, int> _later;
    private readonly Dictionary<string, RealtimeChannel> _channels = new();
    private readonly Dictionary<string, bool> _ok = new();
    private readonly Dictionary<string, Action<JsonObject>> _sendOverride = new();
    private List<Participant> _parts = new();

    public Classroom(BoardModel model, LiveStore live, BoardEditor editor, RealtimeSocket? socket, string channelTemplate,
        Action<Action> post, Func<double> nowMs, Action<Action, int>? later = null)
    {
        _model = model; _live = live; _editor = editor; _socket = socket; _template = channelTemplate;
        _post = post; _now = nowMs;
        _later = later ?? ((a, ms) => _ = Task.Delay(ms).ContinueWith(_ => post(a), TaskScheduler.Default));
    }

    public IReadOnlyList<Participant> Participants => _parts;
    public IEnumerable<Participant> Accepted => _parts.Where(p => p.Status == "accepted");
    /// <summary>Every pupil channel joined (the "reconnecting…" pill shows when false).</summary>
    public bool AllChannelsOk => _ok.Values.All(v => v);
    public JsonObject? LastView { get; private set; }

    public event Action? ParticipantsChanged;
    public event Action<bool>? OnlineChanged;
    /// <summary>A pupil's channel (re)joined or they reported their screen: send them current tool state (calculator…).</summary>
    public event Action<string>? PupilReady;
    /// <summary>Messages the board's panels handle (calc, hmguess, toolstate, orientation…).</summary>
    public event Action<string, JsonObject>? PupilMessage;

    public string ChannelName(string participantId) => _template.Replace("{participantId}", participantId);

    // ---- sending ----

    public void ToAll(JsonObject m, string? except = null)
    {
        foreach (var pid in _channels.Keys.ToList()) if (pid != except) SendTo(pid, m);
        foreach (var (pid, send) in _sendOverride) if (pid != except) send(m);
    }

    public void SendTo(string pid, JsonObject m)
    {
        if (_channels.TryGetValue(pid, out var ch)) _ = ch.SendAsync(m);
        else if (_sendOverride.TryGetValue(pid, out var send)) send(m);
    }

    /// <summary>Tests: route a pupil's messages somewhere instead of a channel.</summary>
    internal void Attach(string pid, Action<JsonObject> send) => _sendOverride[pid] = send;

    public void Ping() => ToAll(new JsonObject { ["t"] = "ping", ["ts"] = _now() });

    public void SendView(JsonObject view)
    {
        if (LastView is not null && JsonNode.DeepEquals(LastView, view)) return;
        LastView = (JsonObject)view.DeepClone();
        ToAll(new JsonObject { ["t"] = "view", ["view"] = view.DeepClone() });
    }

    // ---- participants ----

    /// <summary>New participant list from GET /participants (or /state): joins and leaves channels to match.</summary>
    public void SetParticipants(IEnumerable<Participant> next)
    {
        var old = _parts.ToDictionary(p => p.Id);
        _parts = next.Select(p =>
        {
            if (old.TryGetValue(p.Id, out var o)) { p.LocalRtt = o.LocalRtt; p.Portrait = o.Portrait; p.Screen = o.Screen; }
            return p;
        }).ToList();
        var accepted = Accepted.Select(p => p.Id).ToHashSet();
        foreach (var pid in _channels.Keys.Where(k => !accepted.Contains(k)).ToList())
        {
            _ = _channels[pid].LeaveAsync();
            _channels.Remove(pid);
            _ok.Remove(pid);
        }
        if (_socket is not null)
            foreach (var pid in accepted.Where(a => !_channels.ContainsKey(a)))
            {
                var ch = _socket.Channel(ChannelName(pid));
                bool first = true;
                ch.Message += m => _post(() => OnMessage(pid, m));
                ch.Status += ok => _post(() =>
                {
                    if (!_channels.ContainsKey(pid)) return;
                    _ok[pid] = ok;
                    OnlineChanged?.Invoke(AllChannelsOk);
                    if (ok)
                    {
                        PupilReady?.Invoke(pid);
                        if (!first) SendTo(pid, new JsonObject { ["t"] = "resync" });
                        first = false;
                    }
                });
                _channels[pid] = ch;
                _ok[pid] = false;
            }
        ParticipantsChanged?.Invoke();
    }

    /// <summary>Optimistic local change before PATCH /participants (the web board's patchPart).</summary>
    public void Patch(string id, Action<Participant> change)
    {
        var p = _parts.FirstOrDefault(x => x.Id == id);
        if (p is null) return;
        change(p);
        SetParticipants(_parts.Where(x => x.Status is "pending" or "accepted").ToList());
    }

    // ---- receiving (onStudentMsg) ----

    public void OnMessage(string pid, JsonObject m)
    {
        var p = _parts.FirstOrDefault(x => x.Id == pid);
        if (p is null) return;
        var t = m["t"]?.GetValue<string>();
        switch (t)
        {
            case "ping":
                SendTo(pid, new JsonObject { ["t"] = "pong", ["ts"] = m["ts"]?.DeepClone() });
                return;
            case "pong":
                if (m["ts"] is JsonValue ts && ts.TryGetValue<double>(out var sent))
                {
                    p.LocalRtt = ((int)Math.Round(_now() - sent), DateTime.UtcNow);
                    ParticipantsChanged?.Invoke();
                }
                return;
            case "orientation":
                if (m["vw"] is JsonValue vw && m["vh"] is JsonValue vh && vw.TryGetValue<double>(out var w) && vh.TryGetValue<double>(out var h) && w > 0 && h > 0) p.Screen = (w, h);
                p.Portrait = m["portrait"]?.GetValue<bool>() ?? false;
                PupilReady?.Invoke(pid);
                if (LastView is not null) SendTo(pid, new JsonObject { ["t"] = "view", ["view"] = LastView.DeepClone() });
                PupilMessage?.Invoke(pid, m);
                ParticipantsChanged?.Invoke();
                return;
            case "ink": OnInk(p, m); return;
            case "erase": OnErase(p, m); return;
            case "obj": OnObj(p, m); return;
            default:
                if (t is not null) PupilMessage?.Invoke(pid, m);
                return;
        }
    }

    private void OnInk(Participant p, JsonObject m)
    {
        var id = m["id"]?.GetValue<string>();
        var page = m["page"]?.GetValue<string>();
        if (id is null || page is null) return;
        bool end = m["end"]?.GetValue<bool>() ?? false;
        // The teacher rubbed this stroke out mid-draw: keep it hidden and delete it everywhere once it ends.
        if (_editor.WasErasedLive(id))
        {
            if (end)
            {
                _editor.ForgetErasedLive(id);
                ToAll(new JsonObject { ["t"] = "del", ["ids"] = new JsonArray(id) });
                _model.Sync.DeleteObjects([id]);
            }
            return;
        }
        var color = m["color"] is JsonValue cv && cv.TryGetValue<string>(out var c) && Patterns.Base(c) == p.Color ? c : p.Color;
        var pts = ParsePts(m["pts"]);
        if (m["reset"]?.GetValue<bool>() == true) _live.Remove(id);
        _live.Add(id, page, pts, color, p.Width, false, p.Id);
        if (p.CanDraw)
        {
            var relay = (JsonObject)m.DeepClone();
            relay["color"] = color; relay["width"] = p.Width; relay["owner"] = p.Id;
            ToAll(relay, p.Id);
        }
        if (!end) return;
        if (!p.CanDraw)
        {
            _later(() => _live.Remove(id), 1500);
            return;
        }
        var ink = _live.Get(id);
        if (ink is not null && _model.Get(id) is null)
        {
            var o = new Obj { Kind = ObjKind.Stroke, Id = id, Page = ink.Page, Pts = ink.Pts.ToList(), Color = color, Width = p.Width, Z = BoardEditor.NowZ(), Owner = p.Id };
            _model.ApplyLocal([new Change(id, o)]);
        }
        _live.Remove(id);
    }

    private HashSet<string> OwnerIds(Participant p)
    {
        // A pupil's earlier joins with the same name count as theirs too (matches the server's check).
        var name = p.Name?.Trim();
        var owners = string.IsNullOrEmpty(name) ? new HashSet<string>() : _parts.Where(x => x.Name?.Trim() == name).Select(x => x.Id).ToHashSet();
        owners.Add(p.Id);
        return owners;
    }

    private void OnErase(Participant p, JsonObject m)
    {
        if (!p.CanErase || m["ids"] is not JsonArray arr) return;
        var owners = OwnerIds(p);
        var ids = arr.Select(n => n?.GetValue<string>()).Where(id => id is not null && _model.Get(id!)?.Owner is { } o && owners.Contains(o)).Select(id => id!).ToList();
        _later(() => ToAll(new JsonObject { ["t"] = "resync" }), 1500);
        _model.ApplyLocal(ids.Select(id => new Change(id, null)));
        ToAll(new JsonObject { ["t"] = "del", ["ids"] = new JsonArray(ids.Select(i => (JsonNode)JsonValue.Create(i)!).ToArray()) }, p.Id);
    }

    private void OnObj(Participant p, JsonObject m)
    {
        if (m["objs"] is not JsonArray arr) return;
        var incoming = new List<Obj>();
        foreach (var n in arr)
        {
            if (n is null) continue;
            Obj o;
            try { o = Obj.FromNode(n); } catch (System.Text.Json.JsonException) { continue; }
            if (_model.Get(o.Id)?.Owner == p.Id) incoming.Add(o);
        }
        if (incoming.Count == 0) return;
        _model.ApplyLocal(incoming.Select(o => new Change(o.Id, o)));
        ToAll(new JsonObject { ["t"] = "obj", ["objs"] = new JsonArray(incoming.Select(o => (JsonNode)o.StripForWire().ToNode()).ToArray()) }, p.Id);
    }

    public static List<Pt> ParsePts(JsonNode? n)
    {
        var list = new List<Pt>();
        if (n is not JsonArray a) return list;
        foreach (var e in a)
        {
            if (e is not JsonArray q || q.Count < 2) continue;
            if (!(q[0] is JsonValue xv && xv.TryGetValue<double>(out var x)) || !(q[1] is JsonValue yv && yv.TryGetValue<double>(out var y))) continue;
            double? pr = q.Count > 2 && q[2] is JsonValue pv && pv.TryGetValue<double>(out var pd) ? pd : null;
            list.Add(new Pt(x, y, pr));
        }
        return list;
    }

    public void Dispose()
    {
        foreach (var ch in _channels.Values) _ = ch.LeaveAsync();
        _channels.Clear();
    }
}
