using System.Text;
using WhiteboardPro.Core.Worksheets;

namespace WhiteboardPro.Tests;

public class PdfTextTests
{
    /// <summary>A two-page PDF with Helvetica text at known places (built by hand, valid xref).</summary>
    internal static byte[] SamplePdf()
    {
        var objs = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R 5 0 R] /Count 2 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 842 595] /Resources << /Font << /F1 7 0 R >> >> /Contents 4 0 R >>",
            Stream("BT /F1 12 Tf 40 520 Td (1) Tj ET BT /F1 12 Tf 70 520 Td (Complete the table.) Tj ET BT /F1 24 Tf 500 300 Td (Title) Tj ET"),
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 7 0 R >> >> /Contents 6 0 R >>",
            Stream("BT /F1 10 Tf 50 800 Td (Page two) Tj ET"),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
        };
        var sb = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (int i = 0; i < objs.Count; i++) { offsets.Add(sb.Length); sb.Append($"{i + 1} 0 obj\n{objs[i]}\nendobj\n"); }
        int xref = sb.Length;
        sb.Append($"xref\n0 {objs.Count + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets) sb.Append($"{o:D10} 00000 n \n");
        sb.Append($"trailer\n<< /Size {objs.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(sb.ToString());
        static string Stream(string s) => $"<< /Length {s.Length} >>\nstream\n{s}\nendstream";
    }

    [Fact]
    public void ReadsRunsWithBaselineFromTheTopLikePdfJs()
    {
        var pages = PdfText.Read(SamplePdf());
        Assert.Equal(2, pages.Count);
        Assert.Equal((842, 595), (pages[0].W, pages[0].H));
        var one = pages[0].Items.Single(i => i.S == "1");
        Assert.Equal((40, 595 - 520, 12), (one.X, one.Y, one.H));
        var text = pages[0].Items.Single(i => i.S.StartsWith("Complete"));
        Assert.Equal("Complete the table.", text.S);
        Assert.Equal((70, 75), (text.X, text.Y));
        Assert.InRange(text.W, 90, 115); // Helvetica 12pt
        Assert.Equal(24, pages[0].Items.Single(i => i.S == "Title").H);
        Assert.Equal(new TextItem("Page two", 50, 42, pages[1].Items[0].W, 10), pages[1].Items[0]);
    }

    [Fact]
    public void RejectsSomethingThatIsntAPdf() =>
        Assert.Throws<InvalidDataException>(() => PdfText.Read(Encoding.ASCII.GetBytes("not a pdf")));
}
