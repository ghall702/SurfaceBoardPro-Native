using System.Text.Json;
using System.Text.Json.Serialization;
using WhiteboardPro.Core.Api;

namespace WhiteboardPro.Core.Board;

/// <summary>A stroke point: [x, y, pressure]. Pressure may be missing in old or third-party data.</summary>
[JsonConverter(typeof(PtConverter))]
public readonly record struct Pt(double X, double Y, double? P = null)
{
    public double Pressure => P ?? 0.5;
}

/// <summary>
/// One board object, as the website stores it (core.ts: stroke, shape, text, image, blinder). Fields that
/// don't apply to the kind are null and left out of the JSON; fields this app doesn't know about are kept
/// in <see cref="Extra"/> and written back unchanged, so a newer website never loses data through the app.
/// </summary>
public sealed class Obj
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("page")] public string Page { get; set; } = "";
    [JsonPropertyName("owner"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Owner { get; set; }
    [JsonPropertyName("kind")] public string Kind { get; set; } = ObjKind.Stroke;
    [JsonPropertyName("z")] public double Z { get; set; }

    // stroke
    [JsonPropertyName("pts"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<Pt>? Pts { get; set; }
    [JsonPropertyName("hl"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? Hl { get; set; }

    // shape / text / image / blinder
    [JsonPropertyName("shape"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Shape { get; set; }
    [JsonPropertyName("x"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? X { get; set; }
    [JsonPropertyName("y"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? Y { get; set; }
    [JsonPropertyName("w"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? W { get; set; }
    [JsonPropertyName("h"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? H { get; set; }
    [JsonPropertyName("rot"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? Rot { get; set; }
    [JsonPropertyName("poly"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<double[]>? Poly { get; set; }
    [JsonPropertyName("text"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Text { get; set; }
    [JsonPropertyName("size"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? Size { get; set; }
    [JsonPropertyName("bold"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? Bold { get; set; }
    [JsonPropertyName("italic"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? Italic { get; set; }
    [JsonPropertyName("src"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Src { get; set; }
    [JsonPropertyName("locked"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? Locked { get; set; }

    // shared
    [JsonPropertyName("color"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Color { get; set; }
    [JsonPropertyName("width"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? Width { get; set; }

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }

    [JsonIgnore] public bool IsStroke => Kind == ObjKind.Stroke;
    [JsonIgnore] public bool IsBox => !IsStroke;
    [JsonIgnore] public double Wd => Width ?? 2;
    [JsonIgnore] public double Xv => X ?? 0;
    [JsonIgnore] public double Yv => Y ?? 0;
    [JsonIgnore] public double Wv => W ?? 0;
    [JsonIgnore] public double Hv => H ?? 0;
    [JsonIgnore] public double RotV => Rot ?? 0;

    public Obj Clone() => JsonSerializer.Deserialize<Obj>(JsonSerializer.SerializeToUtf8Bytes(this, ObjJson.Options), ObjJson.Options)!;

    public static Obj Parse(string json) => JsonSerializer.Deserialize<Obj>(json, ObjJson.Options)!;
    public string ToJson() => JsonSerializer.Serialize(this, ObjJson.Options);
    public System.Text.Json.Nodes.JsonObject ToNode() => System.Text.Json.Nodes.JsonNode.Parse(ToJson())!.AsObject();
    public static Obj FromNode(System.Text.Json.Nodes.JsonNode node) => node.Deserialize<Obj>(ObjJson.Options)!;

    /// <summary>Copy for realtime messages: images go without their (large) picture; pupils fetch it on resync.</summary>
    public Obj StripForWire()
    {
        if (Kind != ObjKind.Image || Src is null) return this;
        var c = Clone();
        c.Src = null;
        return c;
    }

    /// <summary>Same rounding the website applies before saving: positions to 0.1 px, pressure to 0.01.</summary>
    public static Pt Round(double x, double y, double p) => new(Math.Round(x * 10, MidpointRounding.AwayFromZero) / 10, Math.Round(y * 10, MidpointRounding.AwayFromZero) / 10, Math.Round(p * 100, MidpointRounding.AwayFromZero) / 100);

    public override string ToString() => $"{Kind} {Id} on {Page}";
}

public static class ObjKind
{
    public const string Stroke = "stroke", Shape = "shape", Text = "text", Image = "image", Blinder = "blinder";
}

public static class ShapeKind
{
    public const string Rect = "rect", Ellipse = "ellipse", Triangle = "triangle", Line = "line", Arrow = "arrow";
}

public static class ObjJson
{
    public static readonly JsonSerializerOptions Options = new(Json.Wire)
    {
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };
}

internal sealed class PtConverter : JsonConverter<Pt>
{
    public override Pt Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException("point must be an array");
        Span<double> v = stackalloc double[3];
        int n = 0;
        bool pNull = false;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (reader.TokenType == JsonTokenType.Null) { if (n == 2) pNull = true; n++; continue; }
            var d = reader.GetDouble();
            if (n < 3) v[n] = d;
            n++;
        }
        if (n < 2) throw new JsonException("point needs x and y");
        return new Pt(v[0], v[1], n >= 3 && !pNull ? v[2] : null);
    }

    public override void Write(Utf8JsonWriter writer, Pt value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        writer.WriteNumberValue(value.X);
        writer.WriteNumberValue(value.Y);
        if (value.P is { } p) writer.WriteNumberValue(p);
        writer.WriteEndArray();
    }
}

/// <summary>A page (core.ts Page).</summary>
public sealed class Page
{
    public const double DefaultW = 1354, DefaultH = 794;

    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("bg")] public string Bg { get; set; } = "grid";
    [JsonPropertyName("img"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Img { get; set; }
    [JsonPropertyName("color"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Color { get; set; }
    [JsonPropertyName("w"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? W { get; set; }
    [JsonPropertyName("h"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? H { get; set; }
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }

    [JsonIgnore] public double Width => W ?? DefaultW;
    [JsonIgnore] public double Height => H ?? DefaultH;

    public Page Clone() => JsonSerializer.Deserialize<Page>(JsonSerializer.SerializeToUtf8Bytes(this, ObjJson.Options), ObjJson.Options)!;
}

public static class Ids
{
    private const string Alphabet = "0123456789abcdefghijklmnopqrstuvwxyz";

    /// <summary>Same shape as core.ts uid(): prefix + 8 random base-36 chars + last 4 of the time in base 36.</summary>
    public static string New(string prefix = "o")
    {
        Span<char> r = stackalloc char[8];
        for (int i = 0; i < r.Length; i++) r[i] = Alphabet[Random.Shared.Next(36)];
        var t = ToBase36(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        return prefix + new string(r) + t[^Math.Min(4, t.Length)..];
    }

    public static string ToBase36(long v)
    {
        if (v == 0) return "0";
        var s = new System.Text.StringBuilder();
        for (; v > 0; v /= 36) s.Insert(0, Alphabet[(int)(v % 36)]);
        return s.ToString();
    }
}
