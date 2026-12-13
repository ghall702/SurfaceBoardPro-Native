using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace WhiteboardPro.App;

public static class Program
{
    public static readonly Stopwatch StartupClock = Stopwatch.StartNew();
    private static Mutex? _instance;

    [STAThread]
    public static int Main(string[] args)
    {
        // One copy at a time: two copies would send the same on-disk outbox twice.
        _instance = new Mutex(true, $@"Local\GHT.WhiteboardPro.{Environment.UserName}", out bool first);
        if (!first)
        {
            Platform.Win32.ActivateExistingWindow("Whiteboard Pro");
            return 0;
        }

        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(p =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            _ = new App();
        });
        GC.KeepAlive(_instance);
        return 0;
    }
}
