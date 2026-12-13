using WhiteboardPro.Core.Api;
using WhiteboardPro.Core.Settings;

namespace WhiteboardPro.Core.Setup;

public sealed record KeySetupResult(bool Ok, string? Error = null, string? Device = null);

/// <summary>
/// First run: check a pasted key (and optional server address) with GET /whoami before saving it,
/// exactly like the Tauri app's key_set. Only a key the website accepts is stored.
/// </summary>
public sealed class KeySetup(WhiteboardHttp http, ICredentialStore keys, AppSettings settings, Action saveSettings)
{
    public async Task<KeySetupResult> ConnectAsync(string pastedKey, string? baseUrl, CancellationToken ct = default)
    {
        var key = DeviceKey.Normalize(pastedKey);
        var url = string.IsNullOrWhiteSpace(baseUrl) ? ClientIdentity.DefaultBaseUrl : baseUrl.Trim().TrimEnd('/');
        if (!DeviceKey.LooksValid(key)) return new(false, "That doesn't look like a whiteboard key. It starts with ghwb_.");
        if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || !Uri.TryCreate(url, UriKind.Absolute, out _))
            return new(false, "The server address must start with https://");

        var r = await http.SendAsync("GET", "/whoami", key: key, baseUrl: url, ct: ct).ConfigureAwait(false);
        if (r.Offline) return new(false, "Couldn't reach the website. Check the internet connection and try again.");
        if (r.Status == 401) return new(false, "The website didn't accept that key. It may have been revoked, so generate a new one.");
        if (!r.Ok) return new(false, $"The website answered with an error ({r.Status}). Try again in a moment.");

        try { keys.Write(key); }
        catch (Exception e) { return new(false, $"Couldn't save the key in {keys.Description}: {DeviceKey.Redact(e.Message)}"); }

        var device = r.Body?["device"]?.GetValue<string>() ?? "";
        settings.BaseUrl = url;
        settings.Device = device;
        saveSettings();
        return new(true, Device: device);
    }

    public void SignOut()
    {
        keys.Delete();
        settings.Device = null;
        saveSettings();
    }
}
