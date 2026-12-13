using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WhiteboardPro.Core.Api;

/// <summary>
/// Sends one request to the device-key API (<c>/api/public/whiteboard/*</c>) with the key and the
/// app's identification headers. Never throws for HTTP or network failures: those come back as an
/// <see cref="ApiResult"/> (status 0 when offline) so the outbox can apply its rules.
/// </summary>
public sealed class WhiteboardHttp
{
    private readonly HttpClient _http;
    private readonly ICredentialStore _keys;
    private readonly Func<string> _baseUrl;

    public WhiteboardHttp(ICredentialStore keys, Func<string> baseUrl, HttpMessageHandler? handler = null, TimeSpan? timeout = null)
    {
        _keys = keys;
        _baseUrl = baseUrl;
        _http = new HttpClient(handler ?? new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(10), PooledConnectionIdleTimeout = TimeSpan.FromSeconds(60) })
        {
            Timeout = timeout ?? TimeSpan.FromSeconds(20),
        };
        _http.DefaultRequestHeaders.UserAgent.Clear();
        _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", ClientIdentity.UserAgent);
        _http.DefaultRequestHeaders.TryAddWithoutValidation(ClientIdentity.ClientHeader, ClientIdentity.ClientValue);
    }

    public string BaseUrl => _baseUrl().TrimEnd('/');

    /// <param name="key">Overrides the stored key (used to verify a newly pasted key before saving it).</param>
    /// <param name="baseUrl">Overrides the stored server address (same reason).</param>
    public async Task<ApiResult> SendAsync(string method, string path, JsonNode? body = null, string? key = null, string? baseUrl = null, CancellationToken ct = default)
    {
        key ??= _keys.Read();
        if (string.IsNullOrEmpty(key)) return new ApiResult(401, new JsonObject { ["error"] = "No device key", ["code"] = "unauthorized" });
        var url = (baseUrl ?? BaseUrl).TrimEnd('/') + path;
        using var req = new HttpRequestMessage(new HttpMethod(method), url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        if (body is not null) req.Content = new StringContent(body.ToJsonString(Json.Wire), Encoding.UTF8, "application/json");
        try
        {
            using var res = await _http.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
            var text = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            JsonNode? parsed = null;
            if (!string.IsNullOrWhiteSpace(text))
            {
                try { parsed = JsonNode.Parse(text); }
                catch (JsonException) { parsed = new JsonObject { ["error"] = DeviceKey.Redact(text.Length > 200 ? text[..200] : text), ["code"] = "bad_json" }; }
            }
            return new ApiResult((int)res.StatusCode, parsed);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return ApiResult.FromOffline("Timed out"); }
        catch (HttpRequestException e) { return ApiResult.FromOffline(e.Message); }
        catch (IOException e) { return ApiResult.FromOffline(e.Message); }
    }

    /// <summary>A cheap round trip to the website's origin for the "You" connection dot (ms, or null when unreachable).</summary>
    public async Task<int?> PingAsync(CancellationToken ct = default)
    {
        var origin = BaseUrl;
        int api = origin.IndexOf("/api/", StringComparison.Ordinal);
        if (api > 0) origin = origin[..api];
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Head, origin + "/favicon.png?ping=" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(8));
            using var res = await _http.SendAsync(req, cts.Token).ConfigureAwait(false);
            return (int)sw.ElapsedMilliseconds;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException) { return null; }
    }
}

/// <summary>Shared JSON settings: compact, no escaping of non-ASCII (matches what the website stores).</summary>
public static class Json
{
    public static readonly JsonSerializerOptions Wire = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };
}
