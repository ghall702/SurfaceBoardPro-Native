using System.Text.Json.Nodes;

namespace WhiteboardPro.Core.Sync;

/// <summary>
/// After a resync, the website's state is missing whatever is still in the outbox. This replays those
/// pending writes over the fetched state, so nothing the teacher did offline flickers away.
/// </summary>
public static class PendingMerge
{
    /// <param name="objects">Objects by id, from GET /state. Updated in place.</param>
    /// <param name="pages">Pages from GET /state; replaced when a page write is pending.</param>
    /// <param name="currentPage">Current page from GET /state; replaced when a page change is pending.</param>
    public static void Apply(IReadOnlyList<OutboxOp> pending, IDictionary<string, JsonObject> objects, ref JsonArray pages, ref string? currentPage)
    {
        foreach (var op in pending)
        {
            if (op.Body is not JsonObject body) continue;
            switch (op.Method, op.Path)
            {
                case ("POST", "/objects") when body["objects"] is JsonArray list:
                    foreach (var n in list)
                        if (n is JsonObject o && o["id"]?.GetValue<string>() is { } id)
                            objects[id] = MergeKeepingImage(objects.TryGetValue(id, out var old) ? old : null, o);
                    break;
                case ("POST", "/objects/delete") when body["ids"] is JsonArray ids:
                    foreach (var n in ids) if (n?.GetValue<string>() is { } id) objects.Remove(id);
                    break;
                case ("POST", "/pages/clear") when body["page"]?.GetValue<string>() is { } page:
                    foreach (var id in objects.Where(kv => kv.Value["page"]?.GetValue<string>() == page).Select(kv => kv.Key).ToList()) objects.Remove(id);
                    break;
                case ("PUT", "/pages") when body["pages"] is JsonArray ps:
                    pages = (JsonArray)ps.DeepClone();
                    if (body["currentPage"]?.GetValue<string>() is { } cp) currentPage = cp;
                    var ids2 = pages.Select(p => p?["id"]?.GetValue<string>()).Where(x => x is not null).ToHashSet();
                    foreach (var id in objects.Where(kv => !ids2.Contains(kv.Value["page"]?.GetValue<string>())).Select(kv => kv.Key).ToList()) objects.Remove(id);
                    break;
                case ("POST", "/current-page") when body["page"]?.GetValue<string>() is { } p2:
                    currentPage = p2;
                    break;
            }
        }
    }

    private static JsonObject MergeKeepingImage(JsonObject? old, JsonObject pending)
    {
        var o = (JsonObject)pending.DeepClone();
        // Image data may be stripped from a pending write; keep the picture we already have.
        if (o["kind"]?.GetValue<string>() == "image" && o["src"] is null && old?["src"] is JsonNode src) o["src"] = src.DeepClone();
        return o;
    }
}
