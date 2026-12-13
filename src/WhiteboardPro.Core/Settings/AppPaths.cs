namespace WhiteboardPro.Core.Settings;

/// <summary>Per-user app data: %LocalAppData%\WhiteboardPro (settings, outbox, logs, update downloads).</summary>
public static class AppPaths
{
    private static string? _root;

    public static string Root
    {
        get => _root ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), "WhiteboardPro");
        set => _root = value; // tests
    }

    public static string Settings => Path.Combine(Root, "settings.json");
    public static string Outbox => Path.Combine(Root, "outbox.json");
    public static string Logs => Path.Combine(Root, "Logs");
    public static string Updates => Path.Combine(Root, "Updates");
}
