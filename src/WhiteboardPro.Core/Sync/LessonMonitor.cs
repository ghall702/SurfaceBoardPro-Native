using System.Text.Json.Nodes;
using WhiteboardPro.Core.Api;
using WhiteboardPro.Core.Board;
using WhiteboardPro.Core.Diagnostics;

namespace WhiteboardPro.Core.Sync;

/// <summary>
/// Keeps a lesson honest with the website (the Tauri board's checkIn): GET /status every 30 s and on
/// resume, network return and wake. A board closed on the website (or a different one open) ends the
/// lesson; 409 ends it; 401 asks for the key again; anything else just marks the website unreachable
/// until the next check succeeds, which then triggers a resync.
/// </summary>
public sealed class LessonMonitor(WhiteboardHttp http, Outbox outbox, string sessionId, Func<DateTime>? clock = null)
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);
    public const string ClosedMessage = "This board was closed — ended on the website, or left unused for 12 hours.";

    private readonly Func<DateTime> _now = clock ?? (() => DateTime.UtcNow);
    private int _checking;

    public bool ServerOk { get; private set; } = true;
    public DateTime LastCheckIn { get; private set; } = (clock ?? (() => DateTime.UtcNow))();
    public string SessionId => sessionId;

    public event Action<string>? Ended;
    public event Action? KeyRejected;
    /// <summary>The website is reachable again after a gap: reload the board.</summary>
    public event Action? NeedsResync;
    public event Action? Changed;

    public async Task CheckInAsync(CancellationToken ct = default)
    {
        if (Interlocked.Exchange(ref _checking, 1) == 1) return;
        try
        {
            var r = await http.SendAsync("GET", "/status", ct: ct).ConfigureAwait(false);
            if (r.Ok)
            {
                LastCheckIn = _now();
                bool active = r.Body?["active"]?.GetValue<bool>() ?? false;
                var sid = r.Body?["sessionId"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
                if (!active || (sid is not null && sid != sessionId)) { Log.Info("Check-in: the board is no longer open"); Ended?.Invoke(ClosedMessage); return; }
                bool wasDown = !ServerOk;
                ServerOk = true;
                outbox.Kick();
                Changed?.Invoke();
                if (wasDown) NeedsResync?.Invoke();
                return;
            }
            switch (r.Status)
            {
                case 409: Ended?.Invoke("This board was closed."); return;
                case 401: KeyRejected?.Invoke(); return;
                default:
                    if (ServerOk) Log.Info($"Check-in failed ({r.Status} {r.Code}); working offline");
                    ServerOk = false;
                    Changed?.Invoke();
                    return;
            }
        }
        finally { Interlocked.Exchange(ref _checking, 0); }
    }

    /// <summary>
    /// GET /state with every write still in the outbox re-applied on top (so offline work doesn't flicker
    /// away), keeping pictures this app already holds while their upload is still queued.
    /// </summary>
    public static JsonObject MergeState(JsonObject state, IReadOnlyList<OutboxOp> pending, IReadOnlyDictionary<string, Obj> current)
    {
        var merged = (JsonObject)state.DeepClone();
        var objects = new Dictionary<string, JsonObject>();
        if (merged["objects"] is JsonArray arr)
            foreach (var n in arr) if (n is JsonObject o && o["id"]?.GetValue<string>() is { } id) objects[id] = (JsonObject)o.DeepClone();
        var pages = merged["pages"] as JsonArray ?? [];
        var cur = merged["currentPage"] is JsonValue cv && cv.TryGetValue<string>(out var c) ? c : null;
        PendingMerge.Apply(pending, objects, ref pages, ref cur);
        bool uploading = pending.Any(op => op.Path == "/objects");
        if (uploading)
            foreach (var o in current.Values)
                if (o.Kind == ObjKind.Image && !objects.ContainsKey(o.Id)) objects[o.Id] = o.ToNode();
        merged["objects"] = new JsonArray(objects.Values.OrderBy(o => o["z"]?.GetValue<double>() ?? 0).Select(o => (JsonNode)o).ToArray());
        merged["pages"] = pages.Parent is null ? pages : (JsonArray)pages.DeepClone();
        merged["currentPage"] = cur;
        return merged;
    }
}

/// <summary>Notices a sleep/hibernate: a regular timer that suddenly fires much later than it should.</summary>
public sealed class WakeDetector(TimeSpan threshold)
{
    private DateTime? _last;

    /// <summary>Call from a periodic timer; true when the gap since the last tick means the PC was asleep.</summary>
    public bool Tick(DateTime now)
    {
        var last = _last;
        _last = now;
        return last is { } l && now - l > threshold;
    }
}

public enum NetQuality { Good, Fair, Poor }

/// <summary>The words and levels on the board's status pills (the web board's top-right cluster).</summary>
public static class StatusText
{
    /// <summary>The "You" dot: Poor when offline, never pinged, the last ping is over 15 s old or slower than 800 ms; Fair over 300 ms.</summary>
    public static NetQuality Quality(bool online, (int Rtt, DateTime At)? ping, DateTime now)
    {
        if (!online || ping is not { } p || (now - p.At).TotalSeconds > 15 || p.Rtt > 800) return NetQuality.Poor;
        return p.Rtt > 300 ? NetQuality.Fair : NetQuality.Good;
    }

    /// <summary>The outbox pill, or null when nothing is waiting.</summary>
    public static (string Text, string Tip, bool Offline)? Outbox(int count, bool serverOk)
    {
        if (count <= 0) return null;
        return serverOk
            ? ($"Saving {count}…", "Your changes are being saved to the website.", false)
            : ($"Offline · {count} waiting", "Can't reach the website. Your work is kept on this computer and will be saved when the connection comes back.", true);
    }

    /// <summary>The net bar's dot (lib/docs/net.ts): null when there's no recent ping.</summary>
    public static NetQuality? NetBar(int? rtt, double? mbps)
    {
        if (rtt is not { } r) return null;
        if (r > 400 || mbps is < 5) return NetQuality.Poor;
        if (r > 150 || mbps is < 20) return NetQuality.Fair;
        return NetQuality.Good;
    }

    /// <summary>A pupil's dot in the participants panel: Poor without a pong in the last 10 s.</summary>
    public static NetQuality Pupil((int Rtt, DateTime At)? ping, DateTime now)
    {
        if (ping is not { } p || (now - p.At).TotalSeconds > 10) return NetQuality.Poor;
        return p.Rtt < 150 ? NetQuality.Good : p.Rtt < 400 ? NetQuality.Fair : NetQuality.Poor;
    }

    public static string CheckIn(DateTime last, DateTime now) =>
        $"Checks in with the website every 30 s · last check-in {Math.Max(0, (int)(now - last).TotalSeconds)} s ago";
}
