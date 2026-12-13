using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace WhiteboardPro.Core.Worksheets;

/// <summary>One text run on a worksheet page, as worksheet.ts sends it: PDF points, y = baseline from the top.</summary>
public readonly record struct TextItem(string S, int X, int Y, int W, int H)
{
    public JsonObject ToJson() => new() { ["s"] = S, ["x"] = X, ["y"] = Y, ["w"] = W, ["h"] = H };
}

public sealed record PdfPageText(int W, int H, IReadOnlyList<TextItem> Items);

/// <summary>
/// The worksheet upload's text layer, read with PDFium (Windows.Data.Pdf renders pages but has no text API).
/// Each run PDFium reports becomes one item like pdf.js's getTextContent: the first character's origin,
/// the run's width and its font size; at most 4000 items a page, 400 characters an item.
/// </summary>
public static class PdfText
{
    public const int MaxPages = 30, MaxItems = 4000, MaxChars = 400;
    private static readonly object Gate = new(); // PDFium is not thread-safe
    private static bool _init;

    public static List<PdfPageText> Read(byte[] pdf, int maxPages = MaxPages)
    {
        lock (Gate)
        {
            if (!_init) { Native.FPDF_InitLibrary(); _init = true; }
            var pin = GCHandle.Alloc(pdf, GCHandleType.Pinned);
            var doc = IntPtr.Zero;
            try
            {
                doc = Native.FPDF_LoadMemDocument(pin.AddrOfPinnedObject(), pdf.Length, null);
                if (doc == IntPtr.Zero) throw new InvalidDataException($"PDFium couldn't open the PDF (error {Native.FPDF_GetLastError()})");
                var pages = new List<PdfPageText>();
                int count = Math.Min(Native.FPDF_GetPageCount(doc), maxPages);
                for (int i = 0; i < count; i++) pages.Add(ReadPage(doc, i));
                return pages;
            }
            finally
            {
                if (doc != IntPtr.Zero) Native.FPDF_CloseDocument(doc);
                pin.Free();
            }
        }
    }

    private static PdfPageText ReadPage(IntPtr doc, int index)
    {
        var page = Native.FPDF_LoadPage(doc, index);
        if (page == IntPtr.Zero) return new PdfPageText(0, 0, []);
        var text = IntPtr.Zero;
        try
        {
            double pw = Native.FPDF_GetPageWidthF(page), ph = Native.FPDF_GetPageHeightF(page);
            var items = new List<TextItem>();
            text = Native.FPDFText_LoadPage(page);
            if (text != IntPtr.Zero)
            {
                int rects = Native.FPDFText_CountRects(text, 0, -1);
                var buf = new ushort[4096];
                for (int r = 0; r < rects && items.Count < MaxItems; r++)
                {
                    if (!Native.FPDFText_GetRect(text, r, out var left, out var top, out var right, out var bottom)) continue;
                    int n = Native.FPDFText_GetBoundedText(text, left, top, right, bottom, buf, buf.Length);
                    if (n <= 0) continue;
                    var s = new string(buf.Take(n).Select(c => (char)c).ToArray()).Trim('\0', ' ', '\r', '\n');
                    if (string.IsNullOrWhiteSpace(s)) continue;
                    // Baseline and size from the run's first character (pdf.js reports the run's origin).
                    double ox = left, oy = bottom, size = top - bottom;
                    int ci = Native.FPDFText_GetCharIndexAtPos(text, left + Math.Min(1, (right - left) / 2), (top + bottom) / 2, 2, 2);
                    if (ci >= 0)
                    {
                        if (Native.FPDFText_GetCharOrigin(text, ci, out var cx, out var cy)) { ox = cx; oy = cy; }
                        var fs = Native.FPDFText_GetFontSize(text, ci);
                        if (fs > 0) size = fs;
                    }
                    if (s.Length > MaxChars) s = s[..MaxChars];
                    items.Add(new TextItem(s, Js(ox), Js(ph - oy), Js(right - ox), Js(size)));
                }
            }
            return new PdfPageText(Js(pw), Js(ph), items);
        }
        finally
        {
            if (text != IntPtr.Zero) Native.FPDFText_ClosePage(text);
            Native.FPDF_ClosePage(page);
        }
    }

    private static int Js(double v) => (int)Math.Floor(v + 0.5);

    private static class Native
    {
        private const string Lib = "pdfium";
        [DllImport(Lib)] public static extern void FPDF_InitLibrary();
        [DllImport(Lib)] public static extern uint FPDF_GetLastError();
        [DllImport(Lib, CharSet = CharSet.Ansi)] public static extern IntPtr FPDF_LoadMemDocument(IntPtr data, int size, string? password);
        [DllImport(Lib)] public static extern void FPDF_CloseDocument(IntPtr doc);
        [DllImport(Lib)] public static extern int FPDF_GetPageCount(IntPtr doc);
        [DllImport(Lib)] public static extern IntPtr FPDF_LoadPage(IntPtr doc, int index);
        [DllImport(Lib)] public static extern void FPDF_ClosePage(IntPtr page);
        [DllImport(Lib)] public static extern float FPDF_GetPageWidthF(IntPtr page);
        [DllImport(Lib)] public static extern float FPDF_GetPageHeightF(IntPtr page);
        [DllImport(Lib)] public static extern IntPtr FPDFText_LoadPage(IntPtr page);
        [DllImport(Lib)] public static extern void FPDFText_ClosePage(IntPtr text);
        [DllImport(Lib)] public static extern int FPDFText_CountRects(IntPtr text, int start, int count);
        [DllImport(Lib)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FPDFText_GetRect(IntPtr text, int index, out double left, out double top, out double right, out double bottom);
        [DllImport(Lib)] public static extern int FPDFText_GetBoundedText(IntPtr text, double left, double top, double right, double bottom, [Out] ushort[] buffer, int buflen);
        [DllImport(Lib)] public static extern int FPDFText_GetCharIndexAtPos(IntPtr text, double x, double y, double xTol, double yTol);
        [DllImport(Lib)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FPDFText_GetCharOrigin(IntPtr text, int index, out double x, out double y);
        [DllImport(Lib)] public static extern double FPDFText_GetFontSize(IntPtr text, int index);
    }
}
