using System.Text.Json;
using System.Text.Json.Serialization;
using WhiteboardPro.Core.Api;
using WhiteboardPro.Core.IO;

namespace WhiteboardPro.Core.Settings;

public enum BarrelAction { Eraser, Lasso, None }

/// <summary>
/// Device preferences. Deliberately has no field for the device key: the key lives only in
/// Windows Credential Manager. Saved atomically as JSON in <see cref="AppPaths.Settings"/>.
/// </summary>
public sealed class AppSettings
{
    public string BaseUrl { get; set; } = ClientIdentity.DefaultBaseUrl;
    /// <summary>The device label the website returned from /whoami ("George's Surface").</summary>
    public string? Device { get; set; }

    // Pen & app settings (same switches as the Tauri app's settings dialog).
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public BarrelAction Barrel { get; set; } = BarrelAction.Eraser;
    public bool FingerDraws { get; set; }
    public bool PalmRejection { get; set; } = true;
    public bool LowLatency { get; set; } = true;

    // Board preferences remembered on this device (localStorage on the website).
    public bool Straighten { get; set; } = true;
    public string HangmanWord { get; set; } = "";
    /// <summary>Where each pattern pen's colour cycle carries on from (distance along the pattern).</summary>
    public Dictionary<string, double>? PatternNext { get; set; }

    // Updates.
    public bool CheckForUpdates { get; set; } = true;
    public string? SkippedUpdate { get; set; }
    public DateTime? LastUpdateCheckUtc { get; set; }

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static AppSettings Load(string? path = null)
    {
        var text = AtomicFile.ReadAllText(path ?? AppPaths.Settings);
        if (string.IsNullOrWhiteSpace(text)) return new AppSettings();
        try { return JsonSerializer.Deserialize<AppSettings>(text, Options) ?? new AppSettings(); }
        catch (JsonException) { return new AppSettings(); }
    }

    public void Save(string? path = null) => AtomicFile.WriteAllText(path ?? AppPaths.Settings, JsonSerializer.Serialize(this, Options));
}
