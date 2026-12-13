using WhiteboardPro.App.Platform;
using WhiteboardPro.Core.Api;
using WhiteboardPro.Core.Settings;
using WhiteboardPro.Core.Sync;

namespace WhiteboardPro.App.Shell;

/// <summary>App-wide services, created once at start-up.</summary>
internal static class AppServices
{
    public static AppSettings Settings { get; } = AppSettings.Load();
    public static ICredentialStore Keys { get; } = new CredentialStore();
    public static WhiteboardHttp Http { get; } = new(Keys, () => Settings.BaseUrl);
    /// <summary>The durable write queue. App-wide so writes left from a crash are sent as soon as the app starts.</summary>
    public static Outbox Outbox { get; } = new(AppPaths.Outbox, Http);
    public static WhiteboardApi Api { get; } = new(Http, Outbox);

    public static void SaveSettings()
    {
        try { Settings.Save(); }
        catch (Exception e) { WhiteboardPro.Core.Diagnostics.Log.Error("Saving settings failed", e); }
    }
}
