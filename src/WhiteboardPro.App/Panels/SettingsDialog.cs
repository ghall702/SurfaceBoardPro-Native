using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using WhiteboardPro.App.Board;
using WhiteboardPro.App.Services;
using WhiteboardPro.App.Shell;
using WhiteboardPro.Core.Settings;

namespace WhiteboardPro.App;

/// <summary>
/// "Pen &amp; app settings" (the Tauri app's settings-dialog.tsx): what the pen does, the barrel button,
/// finger drawing, palm rejection, low-latency ink, a pad that shows what Windows reports, updates and the key.
/// </summary>
internal static class SettingsDialog
{
    public static async Task ShowAsync(MainWindow window, BoardSession? session)
    {
        var s = AppServices.Settings;
        void Save() { AppServices.SaveSettings(); session?.ApplyInputSettings(); }

        TextBlock Heading(string t) { var h = Theme.Text(t.ToUpperInvariant(), 11, bold: true, color: Theme.MutedForeground); h.Margin = new Thickness(0, 12, 0, 0); return h; }
        Border Row(UIElement left, UIElement right)
        {
            var g = new Grid { ColumnSpacing = 12 };
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(left);
            Grid.SetColumn((FrameworkElement)right, 1);
            g.Children.Add(right);
            return new Border { Child = g, BorderBrush = Theme.Brush(Theme.Border), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 6, 12, 6) };
        }
        Border Toggle(string label, bool on, Action<bool> set)
        {
            var c = new CheckBox { IsChecked = on, MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(c, label);
            c.Checked += (_, _) => { set(true); Save(); };
            c.Unchecked += (_, _) => { set(false); Save(); };
            return Row(Theme.Text(label, 14, wrap: true), c);
        }

        var col = new StackPanel { Spacing = 8, Width = 460 };
        col.Children.Add(Heading("Surface Pen"));
        col.Children.Add(Theme.Text("• Pen tip writes with the selected tool, with pressure.\n• The eraser end (the back of the pen) always rubs out.\n• One finger scrolls, two fingers pinch to zoom.", 14, wrap: true));

        var barrel = new ComboBox { MinWidth = 210 };
        foreach (var label in new[] { "Rubber while held", "Lasso select while held", "Do nothing" }) barrel.Items.Add(label);
        barrel.SelectedIndex = s.Barrel switch { BarrelAction.Lasso => 1, BarrelAction.None => 2, _ => 0 };
        barrel.SelectionChanged += (_, _) => { s.Barrel = barrel.SelectedIndex switch { 1 => BarrelAction.Lasso, 2 => BarrelAction.None, _ => BarrelAction.Eraser }; Save(); };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(barrel, "Side (barrel) button");
        col.Children.Add(Row(Theme.Text("Side (barrel) button", 14), barrel));
        col.Children.Add(Toggle("Finger draws (instead of scrolling)", s.FingerDraws, v => s.FingerDraws = v));
        col.Children.Add(Toggle("Ignore my palm while I write", s.PalmRejection, v => s.PalmRejection = v));
        col.Children.Add(Toggle("Low-latency ink (draw ink straight under the pen tip)", s.LowLatency, v => s.LowLatency = v));

        col.Children.Add(Heading("Test your pen"));
        col.Children.Add(TestPad());

        col.Children.Add(Heading("Updates"));
        col.Children.Add(Toggle("Check for updates when the app opens", s.CheckForUpdates, v => s.CheckForUpdates = v));
        var check = Ui.TextButton($"Check for updates now (this is version {Updater.CurrentVersion.ToString(3)})", () => { });
        check.BorderThickness = new Thickness(1);
        check.BorderBrush = Theme.Brush(Theme.Border);
        check.HorizontalAlignment = HorizontalAlignment.Stretch;
        col.Children.Add(check);

        col.Children.Add(Heading("Connection"));
        var conn = new StackPanel { Spacing = 2 };
        var device = Theme.Text("This computer: ", 14);
        device.Inlines.Clear();
        device.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = "This computer: " });
        device.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = string.IsNullOrEmpty(s.Device) ? "—" : s.Device, FontWeight = Microsoft.UI.Text.FontWeights.Bold });
        conn.Children.Add(device);
        var url = Theme.Text(s.BaseUrl, 12, color: Theme.MutedForeground);
        url.TextTrimming = TextTrimming.CharacterEllipsis;
        conn.Children.Add(url);
        conn.Children.Add(Theme.Text("Key stored in Windows Credential Manager.", 12, color: Theme.MutedForeground));
        col.Children.Add(new Border { Child = conn, BorderBrush = Theme.Brush(Theme.Border), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 8, 12, 8) });
        var remove = new Button
        {
            Content = Theme.Text("Remove key from this computer", 14, bold: true, color: Theme.Red600), HorizontalAlignment = HorizontalAlignment.Stretch,
            CornerRadius = new CornerRadius(999), BorderBrush = Theme.Brush(Theme.Rgb(0xfe, 0xca, 0xca)), BorderThickness = new Thickness(1),
            Background = Theme.Brush(Microsoft.UI.Colors.White), Padding = new Thickness(8),
        };
        col.Children.Add(remove);

        var dialog = new ContentDialog
        {
            Title = "Pen & app settings", CloseButtonText = "Close",
            Content = new ScrollViewer { Content = col, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 12, 0) },
        };
        string? after = null;
        check.Click += (_, _) => { after = "update"; dialog.Hide(); };
        remove.Click += (_, _) => { after = "remove"; dialog.Hide(); };
        await window.ShowDialogAsync(dialog);

        if (after == "update") await Updater.CheckNowAsync(window);
        else if (after == "remove")
        {
            if (session is not null && AppServices.Outbox.Count > 0)
            {
                await window.ShowMessageAsync("Still saving", $"{AppServices.Outbox.Count} change(s) haven't reached the website yet. Wait until they're saved, then remove the key.");
                return;
            }
            if (await window.ConfirmAsync("Remove key", "Remove the whiteboard key from this computer? You'll need to paste a key again.", "Remove key", danger: true))
                window.SignOut();
        }
    }

    /// <summary>Shows exactly what Windows reports for the pen tip, eraser end, side button and fingers.</summary>
    private static Border TestPad()
    {
        var info = Theme.Text("Touch here with the pen tip, the eraser end, or a finger.", 14, bold: true, color: Theme.Primary, wrap: true);
        info.TextAlignment = TextAlignment.Center;
        info.HorizontalAlignment = HorizontalAlignment.Center;
        info.VerticalAlignment = VerticalAlignment.Center;
        var pad = new Border
        {
            Child = info, Height = 112, CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(2), Padding = new Thickness(16, 0, 16, 0),
            BorderBrush = Theme.Brush(Windows.UI.Color.FromArgb(102, 0x25, 0x63, 0xeb)), Background = Theme.Brush(Windows.UI.Color.FromArgb(13, 0x25, 0x63, 0xeb)),
            ManipulationMode = ManipulationModes.None,
        };
        void Show(PointerRoutedEventArgs e)
        {
            var p = e.GetCurrentPoint(pad);
            var pr = p.Properties;
            info.Text = e.Pointer.PointerDeviceType switch
            {
                PointerDeviceType.Pen when pr.IsEraser || pr.IsInverted => "Eraser end — this will rub out",
                PointerDeviceType.Pen when pr.IsBarrelButtonPressed => "Pen with side button held",
                PointerDeviceType.Pen => $"Pen tip — pressure {pr.Pressure:0.00}",
                PointerDeviceType.Touch => $"Finger — this {(AppServices.Settings.FingerDraws ? "draws" : "scrolls")} (contact {Math.Round(Math.Max(pr.ContactRect.Width, pr.ContactRect.Height))} px)",
                _ => "Mouse",
            };
        }
        pad.PointerPressed += (_, e) => { pad.CapturePointer(e.Pointer); Show(e); e.Handled = true; };
        pad.PointerMoved += (_, e) => { if (e.Pointer.IsInContact || e.Pointer.PointerDeviceType == PointerDeviceType.Touch) Show(e); e.Handled = true; };
        pad.PointerReleased += (_, e) => pad.ReleasePointerCapture(e.Pointer);
        return pad;
    }
}
