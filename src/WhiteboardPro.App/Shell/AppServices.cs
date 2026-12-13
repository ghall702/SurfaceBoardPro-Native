using WhiteboardPro.App.Platform;
using WhiteboardPro.Core.Api;
using WhiteboardPro.Core.Settings;

namespace WhiteboardPro.App.Shell;

/// <summary>App-wide services, created once at start-up.</summary>
internal static class AppServices
{
    public static AppSettings Settings { get; } = AppSettings.Load();
    public static ICredentialStore Keys { get; } = new CredentialStore();
    public static WhiteboardHttp Http { get; } = new(Keys, () => Settings.BaseUrl);

    public static void SaveSettings()
    {
        try { Settings.Save(); }
        catch (Exception e) { WhiteboardPro.Core.Diagnostics.Log.Error("Saving settings failed", e); }
    }
}
