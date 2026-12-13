using System.Diagnostics;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WhiteboardPro.App.Shell;
using WhiteboardPro.Core.Diagnostics;
using WhiteboardPro.Core.Settings;
using WhiteboardPro.Core.Updates;

namespace WhiteboardPro.App.Services;

/// <summary>
/// Checks GitHub for a newer Whiteboard Pro every time the app opens and asks before updating
/// (ported from NativeWrite). Update = download this machine's setup .exe, verify its SHA-256 against
/// the digest GitHub publishes for the asset, run the installer silently (it closes and relaunches
/// Whiteboard Pro) and exit. Unsent board changes stay in the on-disk outbox and are sent after the
/// restart. Only api.github.com / github.com are contacted; nothing about the user is sent.
/// </summary>
internal static class Updater
{
    private static readonly HttpClient Http = CreateClient();
    private static bool _checkedThisRun;

    public static Version CurrentVersion => typeof(Updater).Assembly.GetName().Version is { } v ? ReleaseInfo.Normalize(v) : new Version(0, 1, 0);

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("WhiteboardPro-Updater", "1"));
        c.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return c;
    }

    /// <summary>Called once when the window is up. Quiet unless an update is available.</summary>
    public static async Task CheckOnStartupAsync(MainWindow window)
    {
        if (_checkedThisRun || !AppServices.Settings.CheckForUpdates) return;
        _checkedThisRun = true;
        await Task.Delay(TimeSpan.FromSeconds(2));
        await CheckAsync(window, userAsked: false);
    }

    /// <summary>Settings › "Check for updates".</summary>
    public static Task CheckNowAsync(MainWindow window) => CheckAsync(window, userAsked: true);

    private static async Task CheckAsync(MainWindow window, bool userAsked)
    {
        ReleaseInfo? release;
        try
        {
            var json = await Http.GetStringAsync(ReleaseInfo.LatestReleaseApi);
            release = ReleaseInfo.Parse(json);
            AppServices.Settings.LastUpdateCheckUtc = DateTime.UtcNow;
            AppServices.SaveSettings();
        }
        catch (Exception ex)
        {
            Log.Info($"Update check failed: {ex.Message}");
            if (userAsked) await window.ShowMessageAsync("Couldn't check for updates", "Whiteboard Pro couldn't reach GitHub. Check the internet connection and try again.");
            return;
        }
        if (release is null || !release.ShouldOffer(CurrentVersion, AppServices.Settings.SkippedUpdate, userAsked))
        {
            Log.Info($"Up to date ({CurrentVersion}; latest {release?.Tag ?? "unknown"})");
            if (userAsked) await window.ShowMessageAsync("You're up to date", $"Whiteboard Pro {CurrentVersion} is the latest version.");
            return;
        }
        await OfferAsync(window, release);
    }

    private static async Task OfferAsync(MainWindow window, ReleaseInfo release)
    {
        var lesson = window.LessonOpen ? "\n\nYour board stays open on the website, and anything still being saved is kept on this computer and sent after the restart." : "";
        var d = new ContentDialog
        {
            Title = "Update available",
            Content = new TextBlock { Text = $"Whiteboard Pro {release.Version} is available — you have {CurrentVersion}.\n\nUpdating takes about a minute, then Whiteboard Pro restarts by itself.{lesson}", TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = "Update now", SecondaryButtonText = "Skip this version", CloseButtonText = "Later",
            DefaultButton = ContentDialogButton.Primary,
        };
        ContentDialogResult r;
        try { r = await window.ShowDialogAsync(d); } catch (Exception ex) { Log.Error("Update dialog failed", ex); return; }
        if (r == ContentDialogResult.Secondary) { AppServices.Settings.SkippedUpdate = release.Tag; AppServices.SaveSettings(); return; }
        if (r != ContentDialogResult.Primary) return;
        await UpdateAsync(window, release);
    }

    private static bool IsInstalled => File.Exists(Path.Combine(AppContext.BaseDirectory, "unins000.exe"));

    private static async Task UpdateAsync(MainWindow window, ReleaseInfo release)
    {
        var asset = release.InstallerFor(RuntimeInformation.ProcessArchitecture);
        if (!IsInstalled || asset is null)
        {
            // Portable copy (or no verifiable installer): open the release page instead.
            await Windows.System.Launcher.LaunchUriAsync(new Uri(string.IsNullOrEmpty(release.PageUrl) ? ReleaseInfo.ReleasesPage : release.PageUrl));
            return;
        }

        var bar = new ProgressBar { Minimum = 0, Maximum = 1, Width = 320 };
        var status = new TextBlock { Text = $"Downloading Whiteboard Pro {release.Version}…" };
        using var cts = new CancellationTokenSource();
        var progress = new ContentDialog { Title = "Updating Whiteboard Pro", Content = new StackPanel { Spacing = 12, Children = { status, bar } }, CloseButtonText = "Cancel" };
        progress.CloseButtonClick += (_, _) => cts.Cancel();
        _ = window.ShowDialogAsync(progress);

        string file;
        try
        {
            Directory.CreateDirectory(AppPaths.Updates);
            foreach (var old in Directory.GetFiles(AppPaths.Updates, "*.exe")) try { File.Delete(old); } catch { }
            file = Path.Combine(AppPaths.Updates, asset.Name);
            var dq = window.DispatcherQueue;
            await Task.Run(async () =>
            {
                using var resp = await Http.GetAsync(asset.Url, HttpCompletionOption.ResponseHeadersRead, cts.Token);
                resp.EnsureSuccessStatusCode();
                long total = resp.Content.Headers.ContentLength ?? asset.Size;
                await using var src = await resp.Content.ReadAsStreamAsync(cts.Token);
                await using var dst = File.Create(file);
                var buf = new byte[1 << 16];
                long done = 0, lastReport = 0; int n;
                while ((n = await src.ReadAsync(buf, cts.Token)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, n), cts.Token);
                    done += n;
                    if (total > 0 && done - lastReport > total / 100) { lastReport = done; double v = done / (double)total; dq.TryEnqueue(() => bar.Value = v); }
                }
            }, cts.Token);
            status.Text = "Checking the download…";
            if (!await Task.Run(() => ReleaseInfo.Verify(asset, file)))
            {
                try { File.Delete(file); } catch { }
                throw new InvalidOperationException("The downloaded installer didn't match the published checksum, so it wasn't run.");
            }
        }
        catch (OperationCanceledException) { progress.Hide(); return; }
        catch (Exception ex)
        {
            progress.Hide();
            Log.Error("Update download failed", ex);
            await window.ShowMessageAsync("Couldn't update", ex.Message);
            return;
        }

        status.Text = "Installing… Whiteboard Pro will restart.";
        bool allUsers = AppContext.BaseDirectory.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), StringComparison.OrdinalIgnoreCase);
        var args = $"/SILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /RELAUNCH=1 {(allUsers ? "/ALLUSERS" : "/CURRENTUSER")}";
        try
        {
            Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = true });
            Log.Info($"Started update to {release.Tag}");
        }
        catch (Exception ex)
        {
            progress.Hide();
            Log.Error("Starting the installer failed", ex);
            await window.ShowMessageAsync("Couldn't update", ex.Message);
            return;
        }
        window.ExitForUpdate();
    }
}
