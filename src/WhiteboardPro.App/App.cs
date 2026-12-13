using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.XamlTypeInfo;
using WhiteboardPro.App.Shell;
using WhiteboardPro.Core.Diagnostics;

namespace WhiteboardPro.App;

/// <summary>
/// Code-only WinUI 3 application (as NativeWrite): implements IXamlMetadataProvider so the framework
/// can resolve built-in control types without generated XAML type info.
/// </summary>
public sealed class App : Application, IXamlMetadataProvider
{
    private readonly XamlControlsXamlMetaDataProvider _provider = new();
    private MainWindow? _window;

    public App()
    {
        UnhandledException += (_, e) =>
        {
            Log.Error("Unhandled exception", e.Exception);
            // The outbox is on disk, so nothing is lost; keep the lesson running where we safely can.
            e.Handled = e.Exception is not (OutOfMemoryException or StackOverflowException or AccessViolationException);
        };
        TaskScheduler.UnobservedTaskException += (_, e) => { Log.Error("Unobserved task exception", e.Exception); e.SetObserved(); };
    }

    public static new App Current => (App)Application.Current;
    public MainWindow? Window => _window;

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Resources.MergedDictionaries.Add(new XamlControlsResources());
        Theme.Install(Resources);
        Log.Info($"Whiteboard Pro {Services.Updater.CurrentVersion} starting ({System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture})");
        _window = new MainWindow();
        _window.Activate();
    }

    public IXamlType GetXamlType(Type type) => _provider.GetXamlType(type);
    public IXamlType GetXamlType(string fullName) => _provider.GetXamlType(fullName);
    public XmlnsDefinition[] GetXmlnsDefinitions() => _provider.GetXmlnsDefinitions();
}
