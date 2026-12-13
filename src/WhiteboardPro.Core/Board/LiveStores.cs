namespace WhiteboardPro.Core.Board;

/// <summary>Ink still being drawn (the teacher's own, or a pupil's arriving over realtime).</summary>
public sealed class LiveInk
{
    public required string Id { get; init; }
    public required string Page { get; init; }
    public List<Pt> Pts { get; } = new();
    public string Color { get; set; } = "#111827";
    public double Width { get; set; } = 2;
    public bool Hl { get; set; }
    public string? Owner { get; set; }
    /// <summary>Bumped on every change so renderers can cache outlines.</summary>
    public int Version { get; set; }
}

/// <summary>core.ts LiveStore: in-progress strokes by id.</summary>
public sealed class LiveStore
{
    private readonly Dictionary<string, LiveInk> _ink = new();
    public event Action<string>? Changed; // page id

    public void Add(string id, string page, IEnumerable<Pt> pts, string color, double width, bool hl, string? owner = null)
    {
        if (!_ink.TryGetValue(id, out var cur))
        {
            cur = new LiveInk { Id = id, Page = page, Owner = owner };
            _ink[id] = cur;
        }
        cur.Pts.AddRange(pts);
        cur.Color = color; cur.Width = width; cur.Hl = hl;
        cur.Version++;
        Changed?.Invoke(cur.Page);
    }

    public void Reset(string id, IEnumerable<Pt> pts)
    {
        if (!_ink.TryGetValue(id, out var cur)) return;
        cur.Pts.Clear();
        cur.Pts.AddRange(pts);
        cur.Version++;
        Changed?.Invoke(cur.Page);
    }

    public LiveInk? Get(string id) => _ink.GetValueOrDefault(id);

    public void Remove(string id)
    {
        if (_ink.Remove(id, out var c)) Changed?.Invoke(c.Page);
    }

    public IEnumerable<LiveInk> ForPage(string page) => _ink.Values.Where(i => i.Page == page);
    public IEnumerable<LiveInk> All => _ink.Values;
    public void Clear() { _ink.Clear(); Changed?.Invoke(""); }
}

/// <summary>core.ts LaserStore: timestamped points that fade over 2.5 s; never saved.</summary>
public sealed class LaserStore(Func<double> nowMs)
{
    public const double Life = 2500;
    public sealed record Trail(string Page, string Color, List<(double X, double Y, double T)> Pts);
    private readonly Dictionary<string, Trail> _trails = new();
    public event Action? Changed;

    public double Now => nowMs();

    public void Add(string owner, string page, string color, IEnumerable<(double X, double Y)> xy)
    {
        if (!_trails.TryGetValue(owner, out var t) || t.Page != page) _trails[owner] = t = new Trail(page, color, new());
        double now = nowMs();
        foreach (var (x, y) in xy) t.Pts.Add((x, y, now));
        Changed?.Invoke();
    }

    /// <summary>Drops faded points; true while anything is left to draw.</summary>
    public bool Prune()
    {
        double now = nowMs();
        bool changed = false;
        foreach (var (owner, t) in _trails.ToList())
        {
            int before = t.Pts.Count;
            t.Pts.RemoveAll(p => now - p.T >= Life);
            if (t.Pts.Count == 0) _trails.Remove(owner);
            if (t.Pts.Count != before) changed = true;
        }
        if (changed) Changed?.Invoke();
        return _trails.Count > 0;
    }

    public IEnumerable<Trail> ForPage(string page) => _trails.Values.Where(t => t.Page == page);
    public bool Any => _trails.Count > 0;
}
