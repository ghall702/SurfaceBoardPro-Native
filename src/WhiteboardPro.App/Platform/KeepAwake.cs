namespace WhiteboardPro.App.Platform;

/// <summary>Keeps the Surface's screen on while a board is open (SetThreadExecutionState on the UI thread).</summary>
internal static class KeepAwake
{
    private static bool _on;

    public static void Set(bool on)
    {
        if (_on == on) return;
        _on = on;
        Win32.SetThreadExecutionState(on
            ? Win32.ExecutionState.Continuous | Win32.ExecutionState.DisplayRequired | Win32.ExecutionState.SystemRequired
            : Win32.ExecutionState.Continuous);
    }
}
