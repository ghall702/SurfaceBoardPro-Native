using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using WhiteboardPro.Core.Api;

namespace WhiteboardPro.Tests;

internal static class TestUtil
{
    public static string TempDir()
    {
        var d = Path.Combine(Path.GetTempPath(), "wbpro-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    public const string Key = "ghwb_AbCdEfGhIjKlMnOpQrStUvWxYz0123456789-_abc";

    public static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));
}

/// <summary>Scripted HTTP: each request is answered by the next response (or a function) and recorded.</summary>
internal sealed class FakeHandler : HttpMessageHandler
{
    public readonly List<(HttpRequestMessage Req, string? Body)> Requests = new();
    private readonly Queue<Func<HttpRequestMessage, HttpResponseMessage>> _answers = new();
    public Func<HttpRequestMessage, HttpResponseMessage>? Default { get; set; }

    public FakeHandler Reply(int status, string? json = null)
    {
        _answers.Enqueue(_ => Make(status, json));
        return this;
    }

    public FakeHandler Fail()
    {
        _answers.Enqueue(_ => throw new HttpRequestException("No such host is known"));
        return this;
    }

    public static HttpResponseMessage Make(int status, string? json) => new((HttpStatusCode)status)
    {
        Content = new StringContent(json ?? "", Encoding.UTF8, "application/json"),
    };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
        Requests.Add((request, body));
        if (_answers.TryDequeue(out var a)) return a(request);
        if (Default is not null) return Default(request);
        throw new InvalidOperationException($"Unexpected request {request.Method} {request.RequestUri}");
    }

    public WhiteboardHttp Client(ICredentialStore? keys = null, string baseUrl = ClientIdentity.DefaultBaseUrl) =>
        new(keys ?? new InMemoryCredentialStore(TestUtil.Key), () => baseUrl, this);
}
