using System.Text.Json.Nodes;
using WhiteboardPro.Core.Sync;

namespace WhiteboardPro.Core.Api;

/// <summary>
/// Typed calls for the device-key API (reference/docs/WHITEBOARD-API.md). Reads and session start/end go
/// straight to the website; every board write goes through the durable <see cref="Outbox"/>, so it is on
/// disk before it is sent and is retried in order until the website accepts it.
/// </summary>
public sealed class WhiteboardApi(WhiteboardHttp http, Outbox outbox) : Realtime.IClassroomWrites
{
    public const int ObjectsPerWrite = 500;
    public const int IdsPerDelete = 1000;

    public WhiteboardHttp Http => http;
    public Outbox Outbox => outbox;

    private static async Task<JsonObject> Check(Task<ApiResult> call)
    {
        var r = await call.ConfigureAwait(false);
        if (!r.Ok) throw new ApiException(r);
        return r.Body as JsonObject ?? new JsonObject();
    }

    private Task<JsonObject> Get(string path, CancellationToken ct) => Check(http.SendAsync("GET", path, ct: ct));
    private Task<JsonObject> Now(string method, string path, JsonNode? body, CancellationToken ct) => Check(http.SendAsync(method, path, body, ct: ct));
    private Task<ApiResult> Write(string method, string path, JsonNode? body) => outbox.Enqueue(method, path, body);

    private static string Seg(string id) => Uri.EscapeDataString(id);

    // ---- reads / immediate ----
    public Task<JsonObject> WhoAmIAsync(CancellationToken ct = default) => Get("/whoami", ct);
    public Task<JsonObject> StatusAsync(CancellationToken ct = default) => Get("/status", ct);
    public Task<JsonObject> StateAsync(CancellationToken ct = default) => Get("/state", ct);
    public Task<JsonObject> StartAsync(CancellationToken ct = default) => Now("POST", "/session", null, ct);
    public Task<JsonObject> EndAsync(CancellationToken ct = default) => Now("DELETE", "/session", null, ct);
    public async Task<JsonArray> ParticipantsAsync(CancellationToken ct = default) => (await Get("/participants", ct).ConfigureAwait(false))["participants"] as JsonArray ?? [];
    public async Task<JsonArray> WorksheetsAsync(CancellationToken ct = default) => (await Get("/worksheets", ct).ConfigureAwait(false))["worksheets"] as JsonArray ?? [];
    public Task<JsonObject> WorksheetAsync(string id, CancellationToken ct = default) => Get($"/worksheets/{Seg(id)}", ct);
    public Task<JsonObject> CreateWorksheetAsync(string title, JsonArray pages, CancellationToken ct = default) =>
        Now("POST", "/worksheets", new JsonObject { ["title"] = title, ["pages"] = pages }, ct);
    public Task<JsonObject> SaveQuestionsAsync(string id, JsonArray questions, CancellationToken ct = default) =>
        Now("POST", $"/worksheets/{Seg(id)}/questions", new JsonObject { ["questions"] = questions }, ct);
    public Task<JsonObject> DeleteWorksheetAsync(string id, CancellationToken ct = default) => Now("DELETE", $"/worksheets/{Seg(id)}", null, ct);

    // ---- durable writes ----
    public Task<ApiResult> UpdateParticipant(string id, JsonObject patch) => Write("PATCH", $"/participants/{Seg(id)}", patch);
    public Task<ApiResult> SetAllDrawing(bool canDraw) => Write("POST", "/drawing", new JsonObject { ["canDraw"] = canDraw });

    public Task<ApiResult> SavePages(JsonArray pages, string? currentPage = null)
    {
        var body = new JsonObject { ["pages"] = pages.DeepClone() };
        if (!string.IsNullOrEmpty(currentPage)) body["currentPage"] = currentPage;
        return Write("PUT", "/pages", body);
    }

    public Task<ApiResult> SetCurrentPage(string page) => Write("POST", "/current-page", new JsonObject { ["page"] = page });

    public Task<ApiResult> Upsert(IEnumerable<JsonObject> objects) =>
        WhenAll(objects.Chunk(ObjectsPerWrite).Select(c => Write("POST", "/objects", new JsonObject { ["objects"] = new JsonArray(c.Select(o => (JsonNode)o.DeepClone()).ToArray()) })));

    public Task<ApiResult> Remove(IEnumerable<string> ids) =>
        WhenAll(ids.Chunk(IdsPerDelete).Select(c => Write("POST", "/objects/delete", new JsonObject { ["ids"] = new JsonArray(c.Select(i => (JsonNode)JsonValue.Create(i)!).ToArray()) })));

    public Task<ApiResult> ClearPage(string page) => Write("POST", "/pages/clear", new JsonObject { ["page"] = page });
    public Task<ApiResult> EyesOnMe(bool on) => Write("POST", "/eyes-on-me", new JsonObject { ["on"] = on });
    public Task<ApiResult> Split(JsonObject split) => Write("POST", "/split", split.DeepClone());
    public Task<ApiResult> ScreenEvent(bool fit, int w, int h) =>
        Write("POST", "/screen-events", new JsonObject { ["kind"] = fit ? "fit" : "unfit", ["w"] = Math.Max(1, w), ["h"] = Math.Max(1, h) });

    /// <summary>Completes with the last chunk's answer (or the first failure).</summary>
    private static async Task<ApiResult> WhenAll(IEnumerable<Task<ApiResult>> writes)
    {
        var all = writes.ToList(); // enqueue every chunk now, in order
        ApiResult last = new(200, new JsonObject { ["ok"] = true });
        foreach (var t in all)
        {
            var r = await t.ConfigureAwait(false);
            if (!r.Ok) return r;
            last = r;
        }
        return last;
    }
}
