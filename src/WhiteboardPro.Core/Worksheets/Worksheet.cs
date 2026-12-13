using System.Globalization;
using System.Text.Json.Nodes;

namespace WhiteboardPro.Core.Worksheets;

/// <summary>Part of a page, as fractions 0–1 (worksheet-split.ts Piece).</summary>
public sealed record Piece(int Page, double X, double Y, double W, double H)
{
    public JsonObject ToJson() => new() { ["page"] = Page, ["x"] = X, ["y"] = Y, ["w"] = W, ["h"] = H };
    public static Piece From(JsonNode n) => new((int)(n["page"]?.GetValue<double>() ?? 0), D(n["x"]), D(n["y"]), D(n["w"]), D(n["h"]));
    private static double D(JsonNode? n) => n?.GetValue<double>() ?? 0;

    public static readonly Piece WholePage0 = new(0, 0, 0, 1, 1);

    private static double C(double v) => Math.Min(1, Math.Max(0, v));

    /// <summary>The box editor (PieceEditor): move, or drag the top-left / bottom-right corner; dx/dy are fractions of the page.</summary>
    public Piece Move(double dx, double dy) => this with { X = C(Math.Min(X + dx, 1 - W)), Y = C(Math.Min(Y + dy, 1 - H)) };

    public Piece DragTopLeft(double dx, double dy)
    {
        double x = C(Math.Min(X + dx, X + W - 0.02)), y = C(Math.Min(Y + dy, Y + H - 0.02));
        return this with { X = x, Y = y, W = X + W - x, H = Y + H - y };
    }

    public Piece DragBottomRight(double dx, double dy) =>
        this with { W = C(Math.Max(0.02, Math.Min(W + dx, 1 - X))), H = C(Math.Max(0.02, Math.Min(H + dy, 1 - Y))) };
}

public sealed record Question(string Number, IReadOnlyList<string> Parts, IReadOnlyList<Piece> Pieces)
{
    public string InsertLabel => $"Insert question {Number}" + (Parts.Count > 0 ? $" ({string.Join(", ", Parts)})" : "");

    public JsonObject ToJson() => new()
    {
        ["number"] = Number,
        ["parts"] = new JsonArray(Parts.Select(p => (JsonNode)JsonValue.Create(p)!).ToArray()),
        ["pieces"] = new JsonArray(Pieces.Select(p => (JsonNode)p.ToJson()).ToArray()),
    };

    public static Question From(JsonNode n) => new(
        n["number"]?.ToString() ?? "",
        n["parts"] is JsonArray a ? a.Select(x => x?.ToString() ?? "").ToList() : [],
        n["pieces"] is JsonArray ps ? ps.Where(x => x is not null).Select(x => Piece.From(x!)).ToList() : []);
}

public sealed record SheetPage(double W, double H, string Url);

public sealed record Worksheet(string Id, string Title, string Method, IReadOnlyList<SheetPage> Pages, IReadOnlyList<Question> Questions)
{
    public static Worksheet From(JsonObject o) => new(
        o["id"]?.ToString() ?? "", o["title"]?.ToString() ?? "", o["method"]?.ToString() ?? "",
        o["pages"] is JsonArray ps ? ps.Where(p => p is not null).Select(p => new SheetPage(p!["w"]?.GetValue<double>() ?? 1, p["h"]?.GetValue<double>() ?? 1, p["url"]?.ToString() ?? "")).ToList() : [],
        o["questions"] is JsonArray qs ? qs.Where(q => q is not null).Select(q => Question.From(q!)).ToList() : []);
}

/// <summary>A row in the worksheet list.</summary>
public sealed record WorksheetRow(string Id, string Title, int Questions, int Pages, DateTimeOffset? CreatedAt)
{
    public static WorksheetRow From(JsonNode n) => new(
        n["id"]?.ToString() ?? "", n["title"]?.ToString() ?? "",
        (int)(n["questions"]?.GetValue<double>() ?? 0), (int)(n["pages"]?.GetValue<double>() ?? 0),
        DateTimeOffset.TryParse(n["createdAt"]?.ToString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) ? d : null);

    /// <summary>"3 questions · 2 pages · Uploaded 4 Mar 2026, 09:07" (en-GB, local time).</summary>
    public string Detail(TimeZoneInfo? zone = null)
    {
        var when = CreatedAt is { } c ? TimeZoneInfo.ConvertTime(c, zone ?? TimeZoneInfo.Local).ToString("d MMM yyyy, HH:mm", CultureInfo.GetCultureInfo("en-GB")) : "";
        return $"{Questions} questions · {Pages} pages · Uploaded {when}";
    }
}

public static class WorksheetMath
{
    public const int Gap = 12;

    /// <summary>A title from the file name like the website: no ".pdf", dashes and underscores as spaces, ≤160.</summary>
    public static string TitleFrom(string fileName)
    {
        var t = System.Text.RegularExpressions.Regex.Replace(System.Text.RegularExpressions.Regex.Replace(fileName, @"\.pdf$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase), "[-_]+", " ");
        return t.Length > 160 ? t[..160] : t;
    }

    /// <summary>Upload resolution (renderWorksheet): 2× unless the long side would pass 1800 px.</summary>
    public static double RenderScale(double w, double h) => Math.Min(2, 1800 / Math.Max(w, h));

    /// <summary>
    /// cropQuestion: where each piece lands when the pieces are stacked top to bottom, left-aligned, 12 px apart
    /// (source rectangles in the page picture's pixels). Returns the canvas size and placements.
    /// </summary>
    public static (int W, int H, List<(int Page, double Sx, double Sy, double Sw, double Sh, double Dy)> Parts) Stack(
        IReadOnlyList<Piece> pieces, Func<int, (double W, double H)> pagePixels)
    {
        var parts = new List<(int, double, double, double, double, double)>();
        double y = 0, w = 0;
        foreach (var pc in pieces)
        {
            var (W, H) = pagePixels(pc.Page);
            double sw = Math.Max(1, pc.W * W), sh = Math.Max(1, pc.H * H);
            parts.Add((pc.Page, pc.X * W, pc.Y * H, sw, sh, y));
            y += sh + Gap;
            w = Math.Max(w, sw);
        }
        double h = parts.Count == 0 ? 0 : y - Gap;
        return ((int)Math.Ceiling(w), (int)Math.Ceiling(h), parts);
    }
}
