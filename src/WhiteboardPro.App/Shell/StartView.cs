using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using WhiteboardPro.Core.Api;
using WhiteboardPro.Core.Setup;

namespace WhiteboardPro.App.Shell;

/// <summary>
/// The card shown before a lesson (same wording as the Tauri app): loading, paste a key, can't reach
/// the website (retrying), or "Start whiteboard".
/// </summary>
internal sealed class StartView : Grid
{
    private readonly StackPanel _body = new() { Spacing = 12 };
    private readonly TextBlock _note;
    public event Action? KeySaved;
    public event Action? StartRequested;

    public StartView()
    {
        Background = Theme.Brush(Theme.Background);
        _note = Theme.Text("", 13, color: Theme.Amber900, wrap: true);
        var card = new Border
        {
            Width = 384, Padding = new Thickness(32), CornerRadius = new CornerRadius(24),
            Background = Theme.Brush(Theme.Card), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Shadow = new Microsoft.UI.Xaml.Media.ThemeShadow(), Translation = new System.Numerics.Vector3(0, 0, 32),
            Child = _body,
        };
        Children.Add(card);
    }

    private TextBlock Title() { var t = Theme.Text("Whiteboard Pro", 24, bold: true); t.HorizontalAlignment = HorizontalAlignment.Center; return t; }

    private Border NoteBox(string note)
    {
        _note.Text = note;
        return new Border { Background = Theme.Brush(Theme.Amber50), CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 8, 12, 8), Child = _note };
    }

    private static TextBlock Centered(string text)
    {
        var t = Theme.Text(text, 14, color: Theme.MutedForeground, wrap: true);
        t.HorizontalAlignment = HorizontalAlignment.Center; t.TextAlignment = TextAlignment.Center;
        return t;
    }

    public void ShowLoading() { _body.Children.Clear(); _body.Children.Add(Title()); _body.Children.Add(Centered("Loading…")); }

    public void ShowOffline(string? note)
    {
        _body.Children.Clear(); _body.Children.Add(Title());
        if (!string.IsNullOrEmpty(note)) _body.Children.Add(NoteBox(note));
        _body.Children.Add(Centered("Can't reach the website. Trying again every few seconds…"));
    }

    public void ShowIdle(string? note, bool busy = false)
    {
        _body.Children.Clear(); _body.Children.Add(Title());
        if (!string.IsNullOrEmpty(note)) _body.Children.Add(NoteBox(note));
        var start = PrimaryButton(busy ? "Starting…" : "Start whiteboard");
        start.IsEnabled = !busy;
        start.Click += (_, _) => StartRequested?.Invoke();
        _body.Children.Add(start);
    }

    public static Button PrimaryButton(string text) => new()
    {
        Content = new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, FontFamily = Theme.Font },
        HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(0, 11, 0, 11), CornerRadius = new CornerRadius(999),
        Background = Theme.Brush(Theme.Primary), Foreground = Theme.Brush(Microsoft.UI.Colors.White), BorderThickness = new Thickness(0),
    };

    /// <summary>First run: paste the key (and, under "Server address", a different server).</summary>
    public void ShowSetup(string? note, KeySetup setup)
    {
        _body.Children.Clear(); _body.Children.Add(Title());
        _body.Children.Add(Theme.Text("On the website's Pro whiteboard, open Windows devices (the key button next to Worksheets), name this computer, click Generate key, and paste the key here. It's kept in Windows Credential Manager.", 14, color: Theme.MutedForeground, wrap: true));
        var key = new PasswordBox { PlaceholderText = "ghwb_…", PasswordRevealMode = PasswordRevealMode.Peek, CornerRadius = new CornerRadius(999), Padding = new Thickness(16, 9, 16, 9) };
        AutomationProperties.SetName(key, "Whiteboard device key");
        var server = new TextBox { Text = ClientIdentity.DefaultBaseUrl, FontSize = 12, CornerRadius = new CornerRadius(999), Visibility = Visibility.Collapsed, IsSpellCheckEnabled = false };
        AutomationProperties.SetName(server, "Server address");
        var error = Theme.Text(note ?? "", 13, color: Theme.Red600, wrap: true);
        error.Visibility = string.IsNullOrEmpty(note) ? Visibility.Collapsed : Visibility.Visible;
        var connect = PrimaryButton("Connect");
        var advanced = new HyperlinkButton { Content = "Server address", HorizontalAlignment = HorizontalAlignment.Center, FontSize = 12 };
        advanced.Click += (_, _) => { server.Visibility = Visibility.Visible; advanced.Visibility = Visibility.Collapsed; };

        async void Submit()
        {
            connect.IsEnabled = false; ((TextBlock)connect.Content).Text = "Checking…"; error.Visibility = Visibility.Collapsed;
            var r = await setup.ConnectAsync(key.Password, server.Visibility == Visibility.Visible ? server.Text : null);
            key.Password = r.Ok ? "" : key.Password;
            connect.IsEnabled = true; ((TextBlock)connect.Content).Text = "Connect";
            if (r.Ok) { KeySaved?.Invoke(); return; }
            error.Text = r.Error ?? "That key didn't work."; error.Visibility = Visibility.Visible;
        }
        connect.Click += (_, _) => Submit();
        key.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Enter) { e.Handled = true; Submit(); } };

        _body.Children.Add(key);
        _body.Children.Add(server);
        _body.Children.Add(error);
        _body.Children.Add(connect);
        _body.Children.Add(advanced);
        key.Loaded += (_, _) => key.Focus(FocusState.Programmatic);
    }
}
