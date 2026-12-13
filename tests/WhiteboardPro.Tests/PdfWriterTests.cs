using System.Text;
using System.Text.RegularExpressions;
using WhiteboardPro.Core.Export;

namespace WhiteboardPro.Tests;

public class PdfWriterTests
{
    private static readonly byte[] FakeJpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 0xFF, 0xD9];

    [Fact]
    public void LetterboxesLikeTheWebExport()
    {
        var (x, y, w, h) = PdfWriter.Place(1354, 794);
        Assert.Equal(297, w, 6);
        Assert.Equal(794 * 297.0 / 1354, h, 6);
        Assert.Equal(0, x, 6);
        Assert.Equal((210 - h) / 2, y, 6);
        var tall = PdfWriter.Place(800, 1000);
        Assert.Equal(210, tall.H, 6);
        Assert.Equal((297 - tall.W) / 2, tall.X, 6);
    }

    [Fact]
    public void WritesAValidXrefForEveryObject()
    {
        using var ms = new MemoryStream();
        PdfWriter.Write(ms, [new(FakeJpeg, 4, 3, 1354, 794), new(FakeJpeg, 2, 2, 800, 1000)]);
        var bytes = ms.ToArray();
        var text = Encoding.Latin1.GetString(bytes);
        Assert.StartsWith("%PDF-1.4", text);
        Assert.EndsWith("%%EOF\n", text);
        Assert.Contains("/Count 2", text);
        int startxref = int.Parse(Regex.Match(text, @"startxref\n(\d+)").Groups[1].Value);
        Assert.StartsWith("xref", text[startxref..]);
        var entries = Regex.Matches(text[startxref..], @"(\d{10}) 00000 n ").Select(m => int.Parse(m.Groups[1].Value)).ToList();
        Assert.Equal(8, entries.Count);
        for (int i = 0; i < entries.Count; i++) Assert.StartsWith($"{i + 1} 0 obj", text[entries[i]..]);
        Assert.Equal(2, Regex.Matches(text, "/DCTDecode").Count);
    }

    [Fact]
    public void NamesTheFileLikeTheWeb() =>
        Assert.Equal("whiteboard-2026-03-04-0907.pdf", PdfWriter.FileName(new DateTime(2026, 3, 4, 9, 7, 0)));
}
