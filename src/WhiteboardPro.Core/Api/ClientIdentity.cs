namespace WhiteboardPro.Core.Api;

/// <summary>
/// How the app identifies itself to the website, on every HTTP request and on the realtime websocket.
/// These are labels only (anyone can copy them): the <c>ghwb_</c> device key is the only proof.
/// The User-Agent deliberately has no "Edg/" token, so the website's Edge block for pupils never trips.
/// </summary>
public static class ClientIdentity
{
    public const string UserAgent = "GHTWhiteboardPro/1.0 (Windows; Surface Pen) WhiteboardProApp";
    public const string ClientHeader = "X-GHT-Client";
    public const string ClientValue = "whiteboard-pro-windows";
    public const string DefaultBaseUrl = "https://georgehalltuition.com/api/public/whiteboard";

    /// <summary>Stamps both markers onto a request (used for HTTP and for the websocket handshake).</summary>
    public static void Apply(Action<string, string> setHeader)
    {
        setHeader("User-Agent", UserAgent);
        setHeader(ClientHeader, ClientValue);
    }
}
