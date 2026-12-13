using System.Text.Json.Nodes;
using WhiteboardPro.Core.Api;

namespace WhiteboardPro.Core.Setup;

public enum StartPhase { Setup, Offline, Idle, Board }

public sealed record StartOutcome(StartPhase Phase, JsonObject? State = null, string? Note = null);

/// <summary>
/// What the app shows when it opens (same flow as the Tauri app): no key → paste a key; a board open on
/// the website → join it; no board → "Start whiteboard"; website unreachable → retry every 5 s.
/// </summary>
public static class StartupFlow
{
    public static readonly TimeSpan OfflineRetry = TimeSpan.FromSeconds(5);
    public const string RevokedNote = "The website didn't accept this computer's key. Paste a new one.";

    public static async Task<StartOutcome> LoadAsync(WhiteboardHttp http, ICredentialStore keys, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(keys.Read())) return new(StartPhase.Setup);
        var status = await http.SendAsync("GET", "/status", ct: ct).ConfigureAwait(false);
        if (status.Status == 401) return new(StartPhase.Setup, Note: RevokedNote);
        if (!status.Ok) return new(status.Status == 409 ? StartPhase.Idle : StartPhase.Offline);
        if (status.Body?["active"]?.GetValue<bool>() != true) return new(StartPhase.Idle);

        var state = await http.SendAsync("GET", "/state", ct: ct).ConfigureAwait(false);
        if (state.Status == 401) return new(StartPhase.Setup, Note: RevokedNote);
        if (state.Status == 409) return new(StartPhase.Idle);
        if (!state.Ok || state.Body is not JsonObject o) return new(StartPhase.Offline);
        return new(StartPhase.Board, o);
    }

    /// <summary>"Start whiteboard": POST /session (reuses an open board), then load it.</summary>
    public static async Task<StartOutcome> StartAsync(WhiteboardHttp http, ICredentialStore keys, CancellationToken ct = default)
    {
        var r = await http.SendAsync("POST", "/session", ct: ct).ConfigureAwait(false);
        if (r.Status == 401) return new(StartPhase.Setup, Note: RevokedNote);
        if (!r.Ok) return new(StartPhase.Idle, Note: "Couldn't start the board. Check the connection and try again.");
        return await LoadAsync(http, keys, ct).ConfigureAwait(false);
    }
}
