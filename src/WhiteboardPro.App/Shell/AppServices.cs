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

    // The calculator runs the website's engine in a JavaScript interpreter: load it in the background at start-up
    // so opening a lesson doesn't wait for it.
    private static readonly Task<WhiteboardPro.Core.Calculator.CalcEngine> _calc = Task.Run(() => new WhiteboardPro.Core.Calculator.CalcEngine());
    public static WhiteboardPro.Core.Calculator.CalcEngine CalcEngine => _calc.GetAwaiter().GetResult();

    public static void SaveSettings()
    {
        try { Settings.Save(); }
        catch (Exception e) { WhiteboardPro.Core.Diagnostics.Log.Error("Saving settings failed", e); }
    }
}
