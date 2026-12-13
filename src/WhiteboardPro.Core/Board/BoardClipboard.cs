namespace WhiteboardPro.Core.Board;

/// <summary>The board's own clipboard (pro-board.tsx copySelected / pasteClip): copy on one page, paste on any.</summary>
public sealed class BoardClipboard
{
    private List<Obj> _items = new();

    public bool HasItems => _items.Count > 0;

    public bool Copy(IEnumerable<Obj> selected)
    {
        var xs = selected.Select(o => o.Clone()).ToList();
        if (xs.Count == 0) return false;
        _items = xs;
        return true;
    }

    /// <summary>Fresh copies for <paramref name="page"/>: new ids, on top, owned by the teacher, nudged 24 when pasted onto the same page.</summary>
    public List<Obj> PasteOnto(string page, double z)
    {
        bool samePage = _items.All(o => o.Page == page);
        return _items.Select((o, i) =>
        {
            var c = o.Clone();
            c.Id = Ids.New(o.Kind == ObjKind.Image ? "i" : "k");
            c.Page = page;
            c.Z = z + i;
            c.Owner = "pro";
            return samePage ? Geometry.Translate(c, 24, 24) : c;
        }).ToList();
    }
}
