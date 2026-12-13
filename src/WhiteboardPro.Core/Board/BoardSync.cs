using System.Text.Json.Nodes;
using WhiteboardPro.Core.Api;

namespace WhiteboardPro.Core.Board;

/// <summary>Board changes → realtime broadcast (immediately) and the durable outbox (saved in order).</summary>
public sealed class BoardSync(WhiteboardApi api, Action<JsonObject> broadcast) : IBoardSync
{
    private Task _last = Task.CompletedTask;

    public void Broadcast(JsonObject message) => broadcast(message);

    private void Track(Task t) => _last = t;

    public void SaveObjects(IReadOnlyList<Obj> upserts) => Track(api.Upsert(upserts.Select(o => o.ToNode())));
    public void DeleteObjects(IReadOnlyList<string> ids) => Track(api.Remove(ids));
    public void SavePages(IReadOnlyList<Page> pages, string? currentPage) =>
        Track(api.SavePages(new JsonArray(pages.Select(p => JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(p, ObjJson.Options))).ToArray()), currentPage));
    public void SetCurrentPage(string pageId) => Track(api.SetCurrentPage(pageId));

    public void ResyncAfterSave()
    {
        var after = _last;
        _ = after.ContinueWith(_ => broadcast(new JsonObject { ["t"] = "resync" }), TaskScheduler.Default);
    }
}
