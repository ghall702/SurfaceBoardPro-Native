using System.Text.Json;
using System.Text.Json.Nodes;

namespace WhiteboardPro.Core.Board;

/// <summary>An object change: the new state, or null to delete.</summary>
public readonly record struct Change(string Id, Obj? Obj);

/// <summary>Where board changes go: realtime to pupils and the durable outbox to the website.</summary>
public interface IBoardSync
{
    /// <summary>Send to every pupil's channel (toAll).</summary>
    void Broadcast(JsonObject message);
    void SaveObjects(IReadOnlyList<Obj> upserts);
    void DeleteObjects(IReadOnlyList<string> ids);
    void SavePages(IReadOnlyList<Page> pages, string? currentPage);
    void SetCurrentPage(string pageId);
    /// <summary>Ask pupils to reload from the website once the queued writes before it have been saved.</summary>
    void ResyncAfterSave();
}

/// <summary>
/// The teacher's board: pages, objects and undo history, with the web board's commit/persist rules
/// (pro-board.tsx). Every change is applied locally first, broadcast, then queued for saving.
/// Not thread-safe: use from the UI thread.
/// </summary>
public sealed class BoardModel(IBoardSync sync)
{
    private const int HistoryLimit = 100;
    private readonly Dictionary<string, Obj> _objects = new();
    private readonly Dictionary<string, List<Obj>> _byPage = new();
    private readonly List<List<(Change Before, Change After)>> _undo = new();
    private readonly List<List<(Change Before, Change After)>> _redo = new();
    private List<Page> _pages = [new Page { Id = "p1" }];

    public IBoardSync Sync => sync;
    public IReadOnlyList<Page> Pages => _pages;
    public string CurrentPage { get; private set; } = "p1";
    public string? SessionId { get; private set; }
    public bool AllLocked { get; set; }
    public bool EyesOnMe { get; set; }
    public JsonObject? Split { get; set; }
    public IReadOnlyDictionary<string, Obj> Objects => _objects;
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    /// <summary>Raised with the pages whose content changed (null = everything, e.g. after a resync).</summary>
    public event Action<IReadOnlyCollection<string>?>? Changed;
    public event Action? PagesChanged;
    public event Action<string>? CurrentPageChanged;
    public event Action? HistoryChanged;

    public Page? CurrentPageObj => _pages.FirstOrDefault(p => p.Id == CurrentPage) ?? _pages.FirstOrDefault();
    public Page? PageById(string id) => _pages.FirstOrDefault(p => p.Id == id);
    public Obj? Get(string id) => _objects.GetValueOrDefault(id);

    /// <summary>Objects on a page, bottom to top.</summary>
    public IReadOnlyList<Obj> ForPage(string pageId)
    {
        if (_byPage.TryGetValue(pageId, out var list)) return list;
        list = _objects.Values.Where(o => o.Page == pageId).OrderBy(o => o.Z).ToList();
        _byPage[pageId] = list;
        return list;
    }

    /// <summary>Replaces everything with GET /state (after merging pending outbox writes).</summary>
    public void Load(JsonObject state, IReadOnlyDictionary<string, Obj>? keepImagesFrom = null)
    {
        SessionId = state["sessionId"]?.GetValue<string>();
        var pages = state["pages"] is JsonArray pa ? pa.Deserialize<List<Page>>(ObjJson.Options) ?? [] : [];
        _pages = pages.Count > 0 ? pages : [new Page { Id = "p1" }];
        var cur = state["currentPage"]?.GetValue<string>();
        CurrentPage = cur is not null && _pages.Any(p => p.Id == cur) ? cur : _pages[0].Id;
        AllLocked = state["allLocked"]?.GetValue<bool>() ?? false;
        EyesOnMe = state["eyesOnMe"]?.GetValue<bool>() ?? false;
        Split = state["split"] as JsonObject;
        _objects.Clear();
        if (state["objects"] is JsonArray objs)
            foreach (var n in objs)
            {
                if (n is null) continue;
                Obj o;
                try { o = Obj.FromNode(n); } catch (JsonException) { continue; }
                if (o.Kind == ObjKind.Image && o.Src is null && keepImagesFrom?.GetValueOrDefault(o.Id)?.Src is { } src) o.Src = src;
                _objects[o.Id] = o;
            }
        _byPage.Clear();
        PagesChanged?.Invoke();
        CurrentPageChanged?.Invoke(CurrentPage);
        Changed?.Invoke(null);
    }

    /// <summary>Applies changes on screen only (live drags, pupils' objects arriving).</summary>
    public void ApplyLocal(IEnumerable<Change> changes)
    {
        var touched = new HashSet<string>();
        foreach (var (id, o) in changes)
        {
            if (_objects.TryGetValue(id, out var old)) touched.Add(old.Page);
            if (o is null) _objects.Remove(id);
            else { _objects[id] = o; touched.Add(o.Page); }
        }
        foreach (var p in touched) _byPage.Remove(p);
        if (touched.Count > 0) Changed?.Invoke(touched);
    }

    /// <summary>Broadcasts the changes to pupils and queues them for saving.</summary>
    public void Persist(IReadOnlyList<Change> changes)
    {
        var ups = changes.Where(c => c.Obj is not null).Select(c => c.Obj!).ToList();
        var dels = changes.Where(c => c.Obj is null).Select(c => c.Id).ToList();
        if (ups.Count > 0) sync.Broadcast(new JsonObject { ["t"] = "obj", ["objs"] = new JsonArray(ups.Select(o => (JsonNode)o.StripForWire().ToNode()).ToArray()) });
        if (dels.Count > 0) sync.Broadcast(new JsonObject { ["t"] = "del", ["ids"] = new JsonArray(dels.Select(i => (JsonNode)JsonValue.Create(i)!).ToArray()) });
        if (ups.Count > 0) sync.SaveObjects(ups);
        if (dels.Count > 0) sync.DeleteObjects(dels);
        if (ups.Any(o => o.Kind == ObjKind.Image && o.Src is not null)) sync.ResyncAfterSave();
    }

    /// <summary>Applies, persists and (normally) records an undo step. <paramref name="before"/> overrides the "before" states.</summary>
    public void Commit(IReadOnlyList<Change> changes, bool record = true, IReadOnlyList<Change>? before = null)
    {
        if (changes.Count == 0) return;
        var prev = before ?? changes.Select(c => new Change(c.Id, _objects.GetValueOrDefault(c.Id))).ToList();
        ApplyLocal(changes);
        Persist(changes);
        if (!record) return;
        var entry = new List<(Change, Change)>();
        // Pair each "after" with its "before" by id (before lists may be shorter or ordered differently).
        var prevById = prev.GroupBy(p => p.Id).ToDictionary(g => g.Key, g => g.First());
        foreach (var c in changes) entry.Add((prevById.TryGetValue(c.Id, out var p) ? p : new Change(c.Id, null), c));
        foreach (var p in prev.Where(p => changes.All(c => c.Id != p.Id))) entry.Add((p, new Change(p.Id, null)));
        _undo.Add(entry);
        if (_undo.Count > HistoryLimit) _undo.RemoveAt(0);
        _redo.Clear();
        HistoryChanged?.Invoke();
    }

    public bool Undo()
    {
        if (_undo.Count == 0) return false;
        var e = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        var before = e.Select(x => x.Before).ToList();
        ApplyLocal(before);
        Persist(before);
        _redo.Add(e);
        HistoryChanged?.Invoke();
        return true;
    }

    public bool Redo()
    {
        if (_redo.Count == 0) return false;
        var e = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        var after = e.Select(x => x.After).ToList();
        ApplyLocal(after);
        Persist(after);
        _undo.Add(e);
        HistoryChanged?.Invoke();
        return true;
    }

    // ---- pages ----

    public void PushPages(List<Page> next, string? current = null)
    {
        _pages = next;
        var ids = next.Select(p => p.Id).ToHashSet();
        var orphans = _objects.Values.Where(o => !ids.Contains(o.Page)).Select(o => o.Id).ToList();
        foreach (var id in orphans) _objects.Remove(id);
        _byPage.Clear();
        if (current is not null && ids.Contains(current)) CurrentPage = current;
        else if (!ids.Contains(CurrentPage)) CurrentPage = next[0].Id;
        PagesChanged?.Invoke();
        if (orphans.Count > 0) Changed?.Invoke(null);
        sync.SavePages(_pages, current ?? CurrentPage);
        sync.ResyncAfterSave();
    }

    /// <summary>Makes a page current and tells pupils (the web board's goTo).</summary>
    public void GoTo(string id)
    {
        if (id == CurrentPage || _pages.All(p => p.Id != id)) return;
        CurrentPage = id;
        sync.Broadcast(new JsonObject { ["t"] = "page", ["current"] = id });
        sync.SetCurrentPage(id);
        CurrentPageChanged?.Invoke(id);
    }

    /// <summary>Follows a page change made elsewhere without echoing it.</summary>
    public void SetCurrentQuietly(string id)
    {
        if (id == CurrentPage || _pages.All(p => p.Id != id)) return;
        CurrentPage = id;
        CurrentPageChanged?.Invoke(id);
    }

    public string AddPage(string bg = "grid")
    {
        int idx = Math.Max(0, _pages.FindIndex(p => p.Id == CurrentPage));
        var cp = _pages.ElementAtOrDefault(idx);
        var np = new Page { Id = Ids.New("p"), Bg = bg, W = cp?.W, H = cp?.W is null ? null : cp.H };
        var next = new List<Page>(_pages);
        next.Insert(idx + 1, np);
        PushPages(next, np.Id);
        GoTo(np.Id);
        return np.Id;
    }

    public string? DuplicatePage()
    {
        int idx = _pages.FindIndex(p => p.Id == CurrentPage);
        if (idx < 0) return null;
        var src = _pages[idx];
        var np = src.Clone();
        np.Id = Ids.New("p");
        var next = new List<Page>(_pages);
        next.Insert(idx + 1, np);
        var copies = ForPage(src.Id).Select(o => { var c = o.Clone(); c.Id = Ids.New(); c.Page = np.Id; c.Owner = "pro"; return c; }).ToList();
        PushPages(next, np.Id);
        if (copies.Count > 0)
        {
            ApplyLocal(copies.Select(c => new Change(c.Id, c)));
            sync.SaveObjects(copies);
            sync.ResyncAfterSave();
        }
        GoTo(np.Id);
        return np.Id;
    }

    public bool DeletePage()
    {
        if (_pages.Count <= 1) return false;
        int idx = _pages.FindIndex(p => p.Id == CurrentPage);
        var next = _pages.Where(p => p.Id != CurrentPage).ToList();
        var target = next[Math.Max(0, idx - 1)].Id;
        PushPages(next, target);
        CurrentPage = "";
        GoTo(target);
        return true;
    }

    /// <summary>
    /// PDF "Add as new pages": one picture page each, after the current page, or in its place when the
    /// current page is blank (no picture, nothing on it). Returns the first new page.
    /// </summary>
    public string? InsertPicturePages(IReadOnlyList<string> images)
    {
        if (images.Count == 0) return null;
        int idx = _pages.FindIndex(p => p.Id == CurrentPage);
        var news = images.Select(img => new Page { Id = Ids.New("p"), Bg = "plain", Img = img }).ToList();
        var cur = idx >= 0 ? _pages[idx] : null;
        bool blank = cur is not null && cur.Img is null && ForPage(cur.Id).Count == 0;
        var next = new List<Page>(_pages);
        if (blank) { next.RemoveAt(idx); next.InsertRange(idx, news); }
        else next.InsertRange(idx + 1, news);
        PushPages(next, news[0].Id);
        GoTo(news[0].Id);
        return news[0].Id;
    }

    public void SetBackground(string bg) => UpdateCurrentPage(p => p.Bg = bg);
    public void SetPageColor(string color) => UpdateCurrentPage(p => p.Color = color);

    private void UpdateCurrentPage(Action<Page> change)
    {
        var next = _pages.Select(p => { if (p.Id != CurrentPage) return p; var c = p.Clone(); change(c); return c; }).ToList();
        PushPages(next);
        Changed?.Invoke([CurrentPage]);
    }

    /// <summary>Resizes every page to a screen shape (null = default size), like "Resize pages to fit".</summary>
    public void FitPages(double? aspect)
    {
        var next = _pages.Select(p =>
        {
            var c = p.Clone();
            if (aspect is not { } a) { c.W = null; c.H = null; return c; }
            if (a >= Page.DefaultW / Page.DefaultH) { c.W = BoardLayout.JsRound(Page.DefaultH * a); c.H = Page.DefaultH; }
            else { c.W = Page.DefaultW; c.H = BoardLayout.JsRound(Page.DefaultW / a); }
            return c;
        }).ToList();
        PushPages(next);
        Changed?.Invoke(null);
    }

    /// <summary>Clears the current page (one undo step).</summary>
    public void ClearPage(string pageId)
    {
        var gone = ForPage(pageId).ToList();
        if (gone.Count == 0) return;
        Commit(gone.Select(o => new Change(o.Id, null)).ToList(), true, gone.Select(o => new Change(o.Id, o)).ToList());
    }
}
