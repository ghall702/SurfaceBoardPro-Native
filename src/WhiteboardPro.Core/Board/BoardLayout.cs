namespace WhiteboardPro.Core.Board;

/// <summary>
/// Where pages sit on screen, matching the web board: pages stacked in one centred column (12 px gap,
/// 56 px side padding, 68 px top and bottom room for the floating toolbars), all at one scale that fits
/// the current page between the controls (never above 150%), times the user's zoom (50%–400%).
/// Screen units are DIPs relative to the board area. Pure maths, no UI.
/// </summary>
public sealed class BoardLayout
{
    public const double SidePad = 56, TopPad = 68, BottomPad = 68, Gap = 12;
    public const double MinZoom = 0.5, MaxZoom = 4;

    private readonly List<(string Id, double W, double H)> _pages = new();
    private double[] _tops = [];
    private string? _current;

    /// <summary>
    /// Split view: the reference shown read-only on the left half (a page id, or "hangman" for the game),
    /// with only the current page on the right. Null for the normal scrolling column.
    /// </summary>
    public string? Split { get; set; }
    public bool IsSplit => Split is not null;
    /// <summary>Label row above each half in split view.</summary>
    public const double SplitTop = 80, SplitBottom = 56, SplitLabel = 24;

    /// <summary>The left half of the view in split mode (for the hangman panel).</summary>
    public Box SplitLeftHalf => new(12, SplitTop + SplitLabel, ViewW / 2 - 18, ViewH - SplitTop - SplitLabel - SplitBottom);

    public double ViewW { get; private set; } = 1;
    public double ViewH { get; private set; } = 1;
    public double Zoom { get; private set; } = 1;
    public double ScrollX { get; private set; }
    public double ScrollY { get; private set; }
    public double Scale { get; private set; } = 1;
    public double ContentW { get; private set; }
    public double ContentH { get; private set; }

    public IReadOnlyList<(string Id, double W, double H)> Pages => _pages;

    /// <summary>Rebuilds after pages, the view size or the current page changed.</summary>
    public void Update(IEnumerable<Page> pages, string? currentPage, double viewW, double viewH)
    {
        _pages.Clear();
        foreach (var p in pages) _pages.Add((p.Id, p.Width, p.Height));
        ViewW = Math.Max(1, viewW);
        ViewH = Math.Max(1, viewH);
        var cur = _pages.FirstOrDefault(p => p.Id == currentPage);
        if (cur.Id is null && _pages.Count > 0) cur = _pages[0];
        _current = cur.Id;
        double pw = cur.Id is null ? Page.DefaultW : cur.W, ph = cur.Id is null ? Page.DefaultH : cur.H;
        double fit = IsSplit
            ? Math.Min(Math.Min((ViewW / 2 - 48) / pw, (ViewH - 136) / ph), 1.3)
            : Math.Min(Math.Min((ViewW - 112) / pw, (ViewH - 136) / ph), 1.5);
        Scale = Math.Max(0.05, fit) * Zoom;
        Relayout();
    }

    private void Relayout()
    {
        if (IsSplit)
        {
            ContentW = ViewW; ContentH = ViewH; ScrollX = 0; ScrollY = 0;
            _tops = new double[_pages.Count];
            return;
        }
        double maxW = _pages.Count == 0 ? 0 : _pages.Max(p => p.W) * Scale;
        ContentW = Math.Max(ViewW, maxW + SidePad * 2);
        _tops = new double[_pages.Count];
        double y = TopPad;
        for (int i = 0; i < _pages.Count; i++) { _tops[i] = y; y += _pages[i].H * Scale + (i < _pages.Count - 1 ? Gap : 0); }
        ContentH = y + BottomPad;
        Clamp();
    }

    private void Clamp()
    {
        ScrollX = Math.Clamp(ScrollX, 0, Math.Max(0, ContentW - ViewW));
        ScrollY = Math.Clamp(ScrollY, 0, Math.Max(0, ContentH - ViewH));
    }

    /// <summary>A page's rectangle on screen.</summary>
    public Box ScreenRect(int index)
    {
        var p = _pages[index];
        double w = p.W * Scale, h = p.H * Scale;
        if (IsSplit)
        {
            bool right = p.Id == _current, left = p.Id == Split && !right;
            if (!right && !left) return new Box(-1e6, -1e6, w, h); // off screen
            double centre = right ? ViewW * 3 / 4 : ViewW / 4;
            double top = SplitTop + SplitLabel, room = ViewH - top - SplitBottom;
            return new Box(centre - w / 2, top + Math.Max(0, (room - h) / 2), w, h);
        }
        return new Box((ContentW - w) / 2 - ScrollX, _tops[index] - ScrollY, w, h);
    }

    /// <summary>The reference page in split view is for looking at only.</summary>
    public bool IsReadOnly(string pageId) => IsSplit && pageId == Split && pageId != _current;

    public int IndexOf(string pageId) => _pages.FindIndex(p => p.Id == pageId);

    public Box ScreenRect(string pageId) { int i = IndexOf(pageId); return i < 0 ? default : ScreenRect(i); }

    public (double X, double Y) ToPage(string pageId, double sx, double sy)
    {
        var r = ScreenRect(pageId);
        return ((sx - r.X) / Scale, (sy - r.Y) / Scale);
    }

    public (double X, double Y) ToScreen(string pageId, double px, double py)
    {
        var r = ScreenRect(pageId);
        return (r.X + px * Scale, r.Y + py * Scale);
    }

    /// <summary>The page under a screen point, within <paramref name="slop"/> DIPs of its edge.</summary>
    public string? PageAt(double sx, double sy, double slop = 0)
    {
        for (int i = 0; i < _pages.Count; i++)
        {
            if (IsReadOnly(_pages[i].Id)) continue;
            var r = ScreenRect(i);
            if (sx >= r.X - slop && sx <= r.Right + slop && sy >= r.Y - slop && sy <= r.Bottom + slop) return _pages[i].Id;
        }
        return null;
    }

    /// <summary>The page crossing the middle of the view (the web board's "follow" rule), if any.</summary>
    public string? PageAtMiddle()
    {
        if (IsSplit) return _current;
        double mid = ViewH / 2;
        for (int i = 0; i < _pages.Count; i++)
        {
            var r = ScreenRect(i);
            if (r.Y <= mid && r.Bottom >= mid) return _pages[i].Id;
        }
        return null;
    }

    public void ScrollBy(double dx, double dy) { ScrollX += dx; ScrollY += dy; Clamp(); }
    public void ScrollTo(double x, double y) { ScrollX = x; ScrollY = y; Clamp(); }

    /// <summary>Scrolls so the page is centred vertically (and horizontally when wider than the view).</summary>
    public void CenterOn(string pageId)
    {
        int i = IndexOf(pageId);
        if (i < 0) return;
        var p = _pages[i];
        double h = p.H * Scale;
        ScrollY = _tops[i] + h / 2 - ViewH / 2;
        ScrollX = (ContentW - ViewW) / 2;
        Clamp();
    }

    /// <summary>Changes zoom keeping the page point under (cx, cy) in place, like the web board's zoomTo.</summary>
    public void ZoomTo(double next, double cx, double cy, IEnumerable<Page> pages, string? currentPage)
    {
        next = Math.Clamp(next, MinZoom, MaxZoom);
        string? anchorPage = null;
        for (int i = 0; i < _pages.Count; i++)
        {
            var r = ScreenRect(i);
            if (cy >= r.Y - 12 && cy <= r.Bottom + 12) { anchorPage = _pages[i].Id; break; }
        }
        anchorPage ??= currentPage;
        (double ux, double uy) = anchorPage is null ? (0, 0) : ToPage(anchorPage, cx, cy);
        Zoom = next;
        Update(pages, currentPage, ViewW, ViewH);
        if (anchorPage is null) return;
        var nr = ScreenRect(anchorPage);
        ScrollX += nr.X + ux * Scale - cx;
        ScrollY += nr.Y + uy * Scale - cy;
        Clamp();
    }

    /// <summary>
    /// What pupils following the teacher should see (the web board's computeView): null when the whole
    /// page is in view, otherwise the visible part of the current page in page units.
    /// </summary>
    public Box? VisibleRect(string pageId)
    {
        int i = IndexOf(pageId);
        if (i < 0) return null;
        var (W, H) = (_pages[i].W, _pages[i].H);
        var r = ScreenRect(i);
        double s = Scale;
        var rect = new Box(0, 0, W, H);
        if (Zoom > 1.02)
        {
            double x0 = Math.Max(0, -r.X / s), y0 = Math.Max(0, (72 - r.Y) / s);
            double x1 = Math.Min(W, (ViewW - r.X) / s), y1 = Math.Min(H, (ViewH - r.Y) / s);
            if (x1 - x0 > 20 && y1 - y0 > 20) rect = new Box(x0, y0, x1 - x0, y1 - y0);
        }
        if (rect.W >= W * 0.98 && rect.H >= H * 0.98) return null;
        return new Box(JsRound(rect.X), JsRound(rect.Y), JsRound(rect.W), JsRound(rect.H));
    }

    /// <summary>JavaScript Math.round (halves round up).</summary>
    public static double JsRound(double v) => Math.Floor(v + 0.5);
}
