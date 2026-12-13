using System.Numerics;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.Graphics.Canvas;
using WhiteboardPro.Core.Board;

namespace WhiteboardPro.App.Board;

internal sealed partial class BoardCanvas
{
    /// <summary>One page as a JPEG at <paramref name="k"/>× (export.ts renders at 2×, quality 0.92).</summary>
    public async Task<(byte[] Jpeg, int W, int H)> RenderPageJpegAsync(Page page, float k = 2, float quality = 0.92f)
    {
        var objs = Model.ForPage(page.Id).ToList();
        var srcs = new List<string>();
        if (page.Img is { } img) srcs.Add(img);
        srcs.AddRange(objs.Where(o => o.Kind == ObjKind.Image && o.Src is not null).Select(o => o.Src!));
        await Images.PreloadAsync(_device, srcs);

        double pw = page.W ?? Page.DefaultW, ph = page.H ?? Page.DefaultH;
        int w = (int)Math.Round(pw * k), h = (int)Math.Round(ph * k);
        using var target = new CanvasRenderTarget(_device, w, h, 96);
        using (var ds = target.CreateDrawingSession())
        {
            ds.Clear(Microsoft.UI.Colors.White);
            ds.Antialiasing = CanvasAntialiasing.Antialiased;
            ds.Transform = Matrix3x2.CreateScale(k);
            _renderer.DrawBackground(ds, page, _device);
            foreach (var o in objs) _renderer.DrawObject(ds, _device, o);
        }
        using var ms = new MemoryStream();
        await target.SaveAsync(ms.AsRandomAccessStream(), CanvasBitmapFileFormat.Jpeg, quality);
        return (ms.ToArray(), w, h);
    }

    /// <summary>Re-encodes a picture for the board like compressImage: white behind, ≤1600 px, JPEG under ~170 KB of data URL.</summary>
    public async Task<(string Src, int W, int H)?> CompressImageAsync(byte[] bytes, int budget = 170_000)
    {
        CanvasBitmap bmp;
        try { using var s = new MemoryStream(bytes).AsRandomAccessStream(); bmp = await CanvasBitmap.LoadAsync(_device, s, 96); }
        catch { return null; }
        using (bmp)
        {
            double nw = bmp.SizeInPixels.Width, nh = bmp.SizeInPixels.Height;
            double max = 1600;
            (string, int, int) best = ("", 1, 1);
            for (int attempt = 0; attempt < 6; attempt++)
            {
                double kk = Math.Min(1, max / Math.Max(nw, nh));
                int cw = Math.Max(1, (int)Math.Round(nw * kk)), ch = Math.Max(1, (int)Math.Round(nh * kk));
                using var target = new CanvasRenderTarget(_device, cw, ch, 96);
                using (var ds = target.CreateDrawingSession())
                {
                    ds.Clear(Microsoft.UI.Colors.White);
                    ds.DrawImage(bmp, new Windows.Foundation.Rect(0, 0, cw, ch));
                }
                foreach (var q in new[] { 0.85f, 0.72f, 0.6f })
                {
                    using var ms = new MemoryStream();
                    await target.SaveAsync(ms.AsRandomAccessStream(), CanvasBitmapFileFormat.Jpeg, q);
                    best = ("data:image/jpeg;base64," + Convert.ToBase64String(ms.ToArray()), cw, ch);
                    if (best.Item1.Length <= budget) return best;
                }
                max = Math.Round(max * 0.78);
            }
            return best;
        }
    }
}
