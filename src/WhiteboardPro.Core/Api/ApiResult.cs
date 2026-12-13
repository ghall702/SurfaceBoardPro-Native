using System.Text.Json.Nodes;

namespace WhiteboardPro.Core.Api;

/// <summary>
/// The outcome of one API call. Status 0 means the website couldn't be reached (offline, DNS,
/// timeout). Errors from the website are <c>{ "error": string, "code": string }</c>.
/// </summary>
public sealed record ApiResult(int Status, JsonNode? Body)
{
    public bool Ok => Status is >= 200 and < 300;
    public bool Offline => Status == 0;
    public string Code => Body is JsonObject o && o["code"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : Offline ? "offline" : Ok ? "ok" : "error";
    public string Error => Body is JsonObject o && o["error"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : $"HTTP {Status}";

    public static ApiResult FromOffline(string why) => new(0, new JsonObject { ["error"] = DeviceKey.Redact(why), ["code"] = "offline" });

    public override string ToString() => $"{Status} {Code}";
}

/// <summary>Thrown by typed calls when the website answers with an error (or can't be reached).</summary>
public sealed class ApiException(ApiResult result) : Exception($"{result.Status} {result.Code}: {result.Error}")
{
    public ApiResult Result { get; } = result;
    public int Status => Result.Status;
}
