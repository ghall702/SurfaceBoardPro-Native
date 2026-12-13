using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using WhiteboardPro.Core.Api;

namespace WhiteboardPro.Core.Realtime;

/// <summary>A Phoenix message: [join_ref, ref, topic, event, payload].</summary>
public sealed record PhxMessage(string? JoinRef, string? Ref, string Topic, string Event, JsonNode? Payload);

/// <summary>
/// Supabase Realtime's protocol 2.0.0, as @supabase/realtime-js 2.120 (the website's version) speaks it:
/// control messages are JSON arrays; broadcasts are sent as binary "user broadcast push" frames (kind 3)
/// and arrive as binary "user broadcast" frames (kind 4) or, from older servers, JSON arrays.
/// </summary>
public static class PhoenixCodec
{
    public const string Vsn = "2.0.0";
    private const byte UserBroadcastPush = 3, UserBroadcast = 4, JsonEncoding = 1;

    public static string Encode(PhxMessage m)
    {
        var arr = new JsonArray(
            m.JoinRef is null ? null : JsonValue.Create(m.JoinRef),
            m.Ref is null ? null : JsonValue.Create(m.Ref),
            JsonValue.Create(m.Topic),
            JsonValue.Create(m.Event),
            m.Payload?.DeepClone() ?? new JsonObject());
        return arr.ToJsonString(Json.Wire);
    }

    /// <summary>A broadcast from this client (event "m" etc.) as realtime-js encodes it.</summary>
    public static byte[] EncodeBroadcast(string? joinRef, string? @ref, string topic, string userEvent, JsonNode payload)
    {
        var jr = Encoding.UTF8.GetBytes(joinRef ?? "");
        var r = Encoding.UTF8.GetBytes(@ref ?? "");
        var t = Encoding.UTF8.GetBytes(topic);
        var e = Encoding.UTF8.GetBytes(userEvent);
        var body = Encoding.UTF8.GetBytes(payload.ToJsonString(Json.Wire));
        if (jr.Length > 255 || r.Length > 255 || t.Length > 255 || e.Length > 255) throw new ArgumentException("realtime header field too long");
        var buf = new byte[7 + jr.Length + r.Length + t.Length + e.Length + body.Length];
        int o = 0;
        buf[o++] = UserBroadcastPush;
        buf[o++] = (byte)jr.Length;
        buf[o++] = (byte)r.Length;
        buf[o++] = (byte)t.Length;
        buf[o++] = (byte)e.Length;
        buf[o++] = 0; // no metadata
        buf[o++] = JsonEncoding;
        foreach (var part in new[] { jr, r, t, e, body }) { part.CopyTo(buf, o); o += part.Length; }
        return buf;
    }

    public static PhxMessage? Decode(Frame f)
    {
        try
        {
            if (f.Text is { } text)
            {
                if (JsonNode.Parse(text) is not JsonArray a || a.Count < 5) return null;
                return new PhxMessage(Str(a[0]), Str(a[1]), Str(a[2]) ?? "", Str(a[3]) ?? "", a[4]?.DeepClone());
            }
            if (f.Binary is { Length: > 5 } b && b[0] == UserBroadcast)
            {
                int topicLen = b[1], eventLen = b[2], metaLen = b[3], enc = b[4];
                int o = 5;
                var topic = Encoding.UTF8.GetString(b, o, topicLen); o += topicLen;
                var ev = Encoding.UTF8.GetString(b, o, eventLen); o += eventLen;
                var meta = metaLen > 0 ? JsonNode.Parse(Encoding.UTF8.GetString(b, o, metaLen)) : null; o += metaLen;
                JsonNode? payload = enc == JsonEncoding ? JsonNode.Parse(Encoding.UTF8.GetString(b, o, b.Length - o)) : null;
                var data = new JsonObject { ["type"] = "broadcast", ["event"] = ev, ["payload"] = payload };
                if (meta is not null) data["meta"] = meta;
                return new PhxMessage(null, null, topic, "broadcast", data);
            }
        }
        catch (JsonException) { }
        catch (ArgumentException) { }
        return null;
    }

    private static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : n?.ToJsonString();
}
