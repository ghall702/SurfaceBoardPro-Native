using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.Graphics.Canvas;
using Windows.Data.Pdf;
using Windows.Storage;
using WhiteboardPro.Core.Board;

namespace WhiteboardPro.App.Services;

/// <summary>PDF pages to board pictures with Windows' own PDF renderer (export.ts pdfToImages): each page letterboxed on white at 2× the default page, JPEG 0.85.</summary>
internal sealed class PdfImport(PdfDocument doc, string path)
{
    public string Path => path;
    public int Pages => (int)doc.PageCount;

    public static async Task<PdfImport?> OpenAsync(string path)
    {
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            return new PdfImport(await PdfDocument.LoadFromFileAsync(file), path);
        }
        catch (Exception e) { Core.Diagnostics.Log.Warn($"Couldn't open PDF: {e.Message}"); return null; }
    }

    /// <summary>Renders pages <paramref name="from"/>..<paramref name="to"/> (1-based) as data URLs.</summary>
    public async Task<List<string>> RenderAsync(CanvasDevice device, int from, int to, Action<int, int>? progress = null)
    {
        const double W = Page.DefaultW * 2, H = Page.DefaultH * 2;
        var out_ = new List<string>();
        int total = to - from + 1;
        for (int n = from; n <= to; n++)
        {
            using var page = doc.GetPage((uint)(n - 1));
            double s = Math.Min(W / page.Size.Width, H / page.Size.Height);
            uint dw = (uint)Math.Max(1, Math.Round(page.Size.Width * s)), dh = (uint)Math.Max(1, Math.Round(page.Size.Height * s));
            using var raw = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            await page.RenderToStreamAsync(raw, new PdfPageRenderOptions { DestinationWidth = dw, DestinationHeight = dh, BackgroundColor = Microsoft.UI.Colors.White });
            raw.Seek(0);
            using var bmp = await CanvasBitmap.LoadAsync(device, raw, 96);
            using var target = new CanvasRenderTarget(device, (float)W, (float)H, 96);
            using (var ds = target.CreateDrawingSession())
            {
                ds.Clear(Microsoft.UI.Colors.White);
                ds.DrawImage(bmp, new Windows.Foundation.Rect((W - dw) / 2, (H - dh) / 2, dw, dh));
            }
            using var ms = new MemoryStream();
            await target.SaveAsync(ms.AsRandomAccessStream(), CanvasBitmapFileFormat.Jpeg, 0.85f);
            out_.Add("data:image/jpeg;base64," + Convert.ToBase64String(ms.ToArray()));
            progress?.Invoke(out_.Count, total);
        }
        return out_;
    }
}
