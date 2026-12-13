using System.Globalization;
using System.Text;

namespace WhiteboardPro.Core.Export;

/// <summary>
/// The smallest PDF that does what the web's jsPDF export does: one A4 landscape page per board page,
/// each a JPEG letterboxed in the middle. No fonts, no compression of its own (JPEG already is).
/// </summary>
public static class PdfWriter
{
    public const double A4W = 297, A4H = 210; // mm, landscape
    private const double Pt = 72 / 25.4;

    public sealed record Image(byte[] Jpeg, int PixelW, int PixelH, double PageW, double PageH);

    /// <summary>Where a board page of the given size sits on the A4 sheet (mm): letterboxed, centred.</summary>
    public static (double X, double Y, double W, double H) Place(double pageW, double pageH)
    {
        double s = Math.Min(A4W / pageW, A4H / pageH), w = pageW * s, h = pageH * s;
        return ((A4W - w) / 2, (A4H - h) / 2, w, h);
    }

    public static string FileName(DateTime local) => $"whiteboard-{local:yyyy-MM-dd}-{local:HHmm}.pdf";

    public static void Write(Stream output, IReadOnlyList<Image> pages)
    {
        if (pages.Count == 0) throw new ArgumentException("A PDF needs at least one page", nameof(pages));
        var offsets = new List<long>();
        long pos = 0;
        void Raw(byte[] b) { output.Write(b); pos += b.Length; }
        void Text(string s) => Raw(Encoding.ASCII.GetBytes(s));
        string N(double v) => Math.Round(v, 3).ToString("0.###", CultureInfo.InvariantCulture);
        void Begin(int id) { while (offsets.Count < id) offsets.Add(0); offsets[id - 1] = pos; Text($"{id} 0 obj\n"); }

        Text("%PDF-1.4\n");
        Raw([(byte)'%', 0xE2, 0xE3, 0xCF, 0xD3, (byte)'\n']);
        // 1 catalog, 2 pages, then per page: page, content, image
        int n = pages.Count;
        int PageId(int i) => 3 + i * 3;
        Begin(1); Text("<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        Begin(2);
        Text("<< /Type /Pages /Kids [" + string.Join(" ", Enumerable.Range(0, n).Select(i => $"{PageId(i)} 0 R")) + $"] /Count {n} >>\nendobj\n");
        double pw = A4W * Pt, ph = A4H * Pt;
        for (int i = 0; i < n; i++)
        {
            var img = pages[i];
            int page = PageId(i), content = page + 1, xobj = page + 2;
            Begin(page);
            Text($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {N(pw)} {N(ph)}] /Resources << /XObject << /Im{i} {xobj} 0 R >> >> /Contents {content} 0 R >>\nendobj\n");
            var (x, y, w, h) = Place(img.PageW, img.PageH);
            // PDF origin is bottom-left.
            var ops = $"q {N(w * Pt)} 0 0 {N(h * Pt)} {N(x * Pt)} {N((A4H - y - h) * Pt)} cm /Im{i} Do Q\n";
            Begin(content);
            Text($"<< /Length {ops.Length} >>\nstream\n{ops}endstream\nendobj\n");
            Begin(xobj);
            Text($"<< /Type /XObject /Subtype /Image /Width {img.PixelW} /Height {img.PixelH} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length {img.Jpeg.Length} >>\nstream\n");
            Raw(img.Jpeg);
            Text("\nendstream\nendobj\n");
        }
        long xref = pos;
        Text($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets) Text($"{o:D10} 00000 n \n");
        Text($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
    }
}
