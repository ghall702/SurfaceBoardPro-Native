using System.Net.WebSockets;
using WhiteboardPro.Core.Api;

namespace WhiteboardPro.Core.Realtime;

/// <summary>A received websocket frame: text or binary.</summary>
public readonly record struct Frame(string? Text, byte[]? Binary);

/// <summary>Websocket transport, abstracted so the Phoenix client can be tested without a network.</summary>
public interface IRealtimeTransport : IAsyncDisposable
{
    Task ConnectAsync(Uri uri, CancellationToken ct);
    Task SendTextAsync(string text, CancellationToken ct);
    Task SendBinaryAsync(byte[] data, CancellationToken ct);
    /// <summary>The next frame, or null when the connection closed.</summary>
    Task<Frame?> ReceiveAsync(CancellationToken ct);
}

/// <summary>ClientWebSocket with the app's identification headers on the upgrade request.</summary>
public sealed class WebSocketTransport : IRealtimeTransport
{
    private readonly ClientWebSocket _ws = new();
    private readonly SemaphoreSlim _send = new(1, 1);

    public WebSocketTransport()
    {
        _ws.Options.SetRequestHeader("User-Agent", ClientIdentity.UserAgent);
        _ws.Options.SetRequestHeader(ClientIdentity.ClientHeader, ClientIdentity.ClientValue);
        _ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
    }

    public Task ConnectAsync(Uri uri, CancellationToken ct) => _ws.ConnectAsync(uri, ct);

    public Task SendTextAsync(string text, CancellationToken ct) => Send(System.Text.Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, ct);
    public Task SendBinaryAsync(byte[] data, CancellationToken ct) => Send(data, WebSocketMessageType.Binary, ct);

    private async Task Send(byte[] data, WebSocketMessageType type, CancellationToken ct)
    {
        await _send.WaitAsync(ct).ConfigureAwait(false);
        try { await _ws.SendAsync(data, type, true, ct).ConfigureAwait(false); }
        finally { _send.Release(); }
    }

    public async Task<Frame?> ReceiveAsync(CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        using var ms = new MemoryStream();
        while (true)
        {
            var r = await _ws.ReceiveAsync(buffer, ct).ConfigureAwait(false);
            if (r.MessageType == WebSocketMessageType.Close) return null;
            ms.Write(buffer, 0, r.Count);
            if (!r.EndOfMessage) continue;
            var bytes = ms.ToArray();
            return r.MessageType == WebSocketMessageType.Text ? new Frame(System.Text.Encoding.UTF8.GetString(bytes), null) : new Frame(null, bytes);
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_ws.State == WebSocketState.Open)
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await _ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", cts.Token).ConfigureAwait(false);
            }
        }
        catch { }
        _ws.Dispose();
    }
}
