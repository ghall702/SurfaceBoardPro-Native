using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using WhiteboardPro.App.Shell;
using WhiteboardPro.Core.Sync;

namespace WhiteboardPro.App.Board;

/// <summary>The top-right status cluster: "Reconnecting…", the outbox pill, your connection dot and the check-in heart.</summary>
internal sealed partial class BoardView
{
    private readonly Border _reconnecting = Chip("Reconnecting…", Theme.Amber50, Theme.Amber900, Theme.Amber200);
    private readonly Border _outboxPill = Chip("", Theme.Sky50, Theme.Sky900, Theme.Border);
    private readonly Microsoft.UI.Xaml.Shapes.Ellipse _youDot = new() { Width = 8, Height = 8 };
    private Border? _you;
    private readonly FontIcon _heart = Theme.Glyph("", 14);
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _statusTick;

    private static Border Chip(string text, Color bg, Color fg, Color border) => new()
    {
        Child = Theme.Text(text, 12, bold: true, color: fg), Background = Theme.Brush(bg), BorderBrush = Theme.Brush(border),
        BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(999), Padding = new Thickness(10, 4, 10, 4),
        VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed,
    };

    private void BuildStatus()
    {
        var you = Ui.Row(6, _youDot, Theme.Text("You", 12, bold: true, color: Theme.Foreground));
        you.VerticalAlignment = VerticalAlignment.Center;
        var youChip = Chip("", Microsoft.UI.Colors.White, Theme.Foreground, Theme.Border);
        youChip.Child = you;
        youChip.Visibility = Visibility.Visible;
        var heart = new Border { Child = _heart, Padding = new Thickness(6), VerticalAlignment = VerticalAlignment.Center };
        var row = Ui.Row(6, _reconnecting, _outboxPill, youChip, heart);
        row.HorizontalAlignment = HorizontalAlignment.Right;
        row.VerticalAlignment = VerticalAlignment.Top;
        row.Margin = new Thickness(0, 76, 16, 0);
        Children.Add(row);
        BuildPanels(row);
        ToolTipService.SetToolTip(_reconnecting, "Live drawing to pupils is reconnecting. Your work is still being saved.");
        _you = youChip;

        _s.StatusChanged += UpdateStatus;
        _statusTick = DispatcherQueue.CreateTimer();
        _statusTick.Interval = TimeSpan.FromSeconds(1);
        _statusTick.Tick += (_, _) => { UpdateStatus(); RefreshPanels(); };
        _statusTick.Start();
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        var now = DateTime.UtcNow;
        bool channelsDown = _s.Socket is { } sock && (!sock.IsConnected || !_s.Classroom.AllChannelsOk);
        _reconnecting.Visibility = channelsDown ? Visibility.Visible : Visibility.Collapsed;

        var pill = StatusText.Outbox(AppServices.Outbox.Count, _s.Monitor.ServerOk && _s.Online);
        if (pill is { } p)
        {
            _outboxPill.Visibility = Visibility.Visible;
            ((TextBlock)_outboxPill.Child).Text = p.Text;
            ((TextBlock)_outboxPill.Child).Foreground = Theme.Brush(p.Offline ? Theme.Amber900 : Theme.Sky900);
            _outboxPill.Background = Theme.Brush(p.Offline ? Theme.Amber50 : Theme.Sky50);
            _outboxPill.BorderBrush = Theme.Brush(p.Offline ? Theme.Amber200 : Theme.Border);
            ToolTipService.SetToolTip(_outboxPill, p.Tip);
        }
        else _outboxPill.Visibility = Visibility.Collapsed;

        var q = StatusText.Quality(_s.Online, _s.OwnPing, now);
        _youDot.Fill = Theme.Brush(q switch { NetQuality.Good => Theme.Emerald500, NetQuality.Fair => Theme.Amber500, _ => Theme.Red500 });
        if (_you is not null) ToolTipService.SetToolTip(_you, q switch
        {
            NetQuality.Good => $"Your connection: good ({_s.OwnPing?.Rtt} ms)",
            NetQuality.Fair => $"Your connection: fair ({_s.OwnPing?.Rtt} ms)",
            _ => "Your connection: poor or offline",
        });

        _heart.Foreground = Theme.Brush(_s.Monitor.ServerOk ? Theme.Emerald600 : Theme.Red600);
        ToolTipService.SetToolTip(_heart, StatusText.CheckIn(_s.Monitor.LastCheckIn, now));
    }
}
