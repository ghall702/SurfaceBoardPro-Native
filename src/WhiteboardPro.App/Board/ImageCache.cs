using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.Graphics.Canvas;
using Microsoft.UI.Dispatching;
using WhiteboardPro.Core.Diagnostics;

namespace WhiteboardPro.App.Board;

/// <summary>Decodes data-URL pictures (page backgrounds, images) to GPU bitmaps once, in the background.</summary>
internal sealed class ImageCache(DispatcherQueue ui)
{
    private readonly Dictionary<string, CanvasBitmap?> _bitmaps = new();
    private readonly HashSet<string> _loading = new();
    private CanvasDevice? _device;

    public event Action? Loaded;

    /// <summary>The bitmap if ready; otherwise starts loading it and returns null.</summary>
    public CanvasBitmap? Get(CanvasDevice device, string src)
    {
        if (!ReferenceEquals(device, _device)) { Clear(); _device = device; }
        if (_bitmaps.TryGetValue(src, out var bmp)) return bmp;
        if (_loading.Add(src)) _ = LoadAsync(device, src);
        return null;
    }

    private async Task LoadAsync(CanvasDevice device, string src)
    {
        CanvasBitmap? bmp = null;
        try
        {
            var bytes = await Task.Run(() => Decode(src));
            if (bytes is not null)
            {
                using var stream = new MemoryStream(bytes).AsRandomAccessStream();
                bmp = await CanvasBitmap.LoadAsync(device, stream);
            }
        }
        catch (Exception e) { Log.Warn($"Couldn't decode a picture: {e.GetType().Name}: {e.Message}"); }
        ui.TryEnqueue(() =>
        {
            _loading.Remove(src);
            if (!ReferenceEquals(device, _device) || _bitmaps.ContainsKey(src)) { bmp?.Dispose(); return; }
            _bitmaps[src] = bmp;
            Loaded?.Invoke();
        });
    }

    /// <summary>Loads every picture now (for exporting), so the next draw has them all.</summary>
    public async Task PreloadAsync(CanvasDevice device, IEnumerable<string> srcs)
    {
        if (!ReferenceEquals(device, _device)) { Clear(); _device = device; }
        foreach (var src in srcs.Distinct())
        {
            if (_bitmaps.ContainsKey(src)) continue;
            CanvasBitmap? bmp = null;
            try
            {
                var bytes = await Task.Run(() => Decode(src));
                if (bytes is not null)
                {
                    using var stream = new MemoryStream(bytes).AsRandomAccessStream();
                    bmp = await CanvasBitmap.LoadAsync(device, stream);
                }
            }
            catch (Exception e) { Log.Warn($"Couldn't decode a picture: {e.GetType().Name}: {e.Message}"); }
            if (_bitmaps.ContainsKey(src)) bmp?.Dispose(); else _bitmaps[src] = bmp;
        }
    }

    public static byte[]? Decode(string src)
    {
        if (!src.StartsWith("data:", StringComparison.Ordinal)) return null;
        int comma = src.IndexOf(',');
        if (comma < 0 || !src.AsSpan(0, comma).Contains(";base64", StringComparison.Ordinal)) return null;
        return Convert.FromBase64String(src[(comma + 1)..]);
    }

    public void Clear()
    {
        foreach (var b in _bitmaps.Values) b?.Dispose();
        _bitmaps.Clear();
        _loading.Clear();
    }

    /// <summary>Forgets pictures no longer on the board (call after a resync).</summary>
    public void Retain(IEnumerable<string> live)
    {
        var keep = live.ToHashSet();
        foreach (var k in _bitmaps.Keys.Where(k => !keep.Contains(k)).ToList()) { _bitmaps[k]?.Dispose(); _bitmaps.Remove(k); }
    }
}
