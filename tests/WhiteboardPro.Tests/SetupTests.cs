using WhiteboardPro.Core.Api;
using WhiteboardPro.Core.Settings;
using WhiteboardPro.Core.Setup;

namespace WhiteboardPro.Tests;

public class SetupTests
{
    [Theory]
    [InlineData(TestUtil.Key, true)]
    [InlineData("ghwb_short", false)]
    [InlineData("ghwX_AbCdEfGhIjKlMnOpQrStUvWxYz0123456789", false)]
    [InlineData("ghwb_AbCdEfGhIjKlMnOpQrStUvWxYz01234567!9", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void ChecksKeyFormat(string? key, bool ok) => Assert.Equal(ok, DeviceKey.LooksValid(key));

    [Fact]
    public void TidiesPastedKeys() => Assert.Equal(TestUtil.Key, DeviceKey.Normalize($"  Bearer {TestUtil.Key[..10]}\n{TestUtil.Key[10..]} "));

    [Fact]
    public void RedactsKeysFromText()
    {
        var s = DeviceKey.Redact($"POST failed with Authorization: Bearer {TestUtil.Key} and more");
        Assert.DoesNotContain(TestUtil.Key, s);
        Assert.Contains("ghwb_[redacted]", s);
    }

    [Fact]
    public async Task EveryRequestCarriesTheKeyAndTheIdentificationMarkers()
    {
        var h = new FakeHandler().Reply(200, """{"active":false,"sessionId":null}""");
        await h.Client().SendAsync("GET", "/status");
        var req = h.Requests.Single().Req;
        Assert.Equal("https://georgehalltuition.com/api/public/whiteboard/status", req.RequestUri!.ToString());
        Assert.Equal("Bearer " + TestUtil.Key, req.Headers.Authorization!.ToString());
        Assert.Equal(ClientIdentity.UserAgent, string.Join(" ", req.Headers.GetValues("User-Agent")));
        Assert.DoesNotContain("Edg/", ClientIdentity.UserAgent);
        Assert.Equal("whiteboard-pro-windows", req.Headers.GetValues("X-GHT-Client").Single());
    }

    [Fact]
    public async Task NetworkFailureIsStatusZeroNotAnException()
    {
        var r = await new FakeHandler().Fail().Client().SendAsync("GET", "/status");
        Assert.True(r.Offline);
        Assert.Equal("offline", r.Code);
    }

    private static (KeySetup Setup, InMemoryCredentialStore Keys, AppSettings Settings, string Path) MakeSetup(FakeHandler h)
    {
        var keys = new InMemoryCredentialStore();
        var settings = new AppSettings();
        var path = System.IO.Path.Combine(TestUtil.TempDir(), "settings.json");
        return (new KeySetup(h.Client(keys), keys, settings, () => settings.Save(path)), keys, settings, path);
    }

    [Fact]
    public async Task ConnectVerifiesWithWhoamiThenStoresTheKeyOnlyInTheCredentialStore()
    {
        var h = new FakeHandler().Reply(200, """{"device":"George's Surface","access":"whiteboard-pro"}""");
        var (setup, keys, settings, path) = MakeSetup(h);
        var r = await setup.ConnectAsync("  " + TestUtil.Key + "\n", null);
        Assert.True(r.Ok);
        Assert.Equal("George's Surface", r.Device);
        Assert.Equal(TestUtil.Key, keys.Read());
        Assert.EndsWith("/whoami", h.Requests.Single().Req.RequestUri!.AbsolutePath);
        // The settings file never holds the key.
        Assert.DoesNotContain("ghwb_", File.ReadAllText(path));
        Assert.Equal("George's Surface", AppSettings.Load(path).Device);
    }

    [Theory]
    [InlineData(401, "didn't accept that key")]
    [InlineData(500, "error (500)")]
    public async Task ConnectRejectsKeysTheWebsiteRefuses(int status, string message)
    {
        var h = new FakeHandler().Reply(status, """{"error":"x","code":"unauthorized"}""");
        var (setup, keys, _, _) = MakeSetup(h);
        var r = await setup.ConnectAsync(TestUtil.Key, null);
        Assert.False(r.Ok);
        Assert.Contains(message, r.Error);
        Assert.Null(keys.Read());
    }

    [Fact]
    public async Task ConnectChecksFormatAndServerBeforeCallingTheWebsite()
    {
        var h = new FakeHandler();
        var (setup, _, _, _) = MakeSetup(h);
        Assert.Contains("starts with ghwb_", (await setup.ConnectAsync("hello", null)).Error);
        Assert.Contains("https://", (await setup.ConnectAsync(TestUtil.Key, "http://example.com/api")).Error);
        Assert.Empty(h.Requests);
    }

    [Fact]
    public async Task ConnectUsesACustomServerAddress()
    {
        var h = new FakeHandler().Reply(200, """{"device":"Test","access":"whiteboard-pro"}""");
        var (setup, _, settings, _) = MakeSetup(h);
        Assert.True((await setup.ConnectAsync(TestUtil.Key, "https://staging.example.com/api/public/whiteboard/")).Ok);
        Assert.Equal("https://staging.example.com/api/public/whiteboard/whoami", h.Requests[0].Req.RequestUri!.ToString());
        Assert.Equal("https://staging.example.com/api/public/whiteboard", settings.BaseUrl);
    }

    [Fact]
    public async Task OfflineConnectSaysSo()
    {
        var (setup, _, _, _) = MakeSetup(new FakeHandler().Fail());
        Assert.Contains("Couldn't reach the website", (await setup.ConnectAsync(TestUtil.Key, null)).Error);
    }

    [Fact]
    public async Task StartupFlowPicksTheRightScreen()
    {
        Assert.Equal(StartPhase.Setup, (await StartupFlow.LoadAsync(new FakeHandler().Client(), new InMemoryCredentialStore())).Phase);
        Assert.Equal(StartPhase.Idle, (await StartupFlow.LoadAsync(new FakeHandler().Reply(200, """{"active":false,"sessionId":null}""").Client(), new InMemoryCredentialStore(TestUtil.Key))).Phase);
        Assert.Equal(StartPhase.Offline, (await StartupFlow.LoadAsync(new FakeHandler().Fail().Client(), new InMemoryCredentialStore(TestUtil.Key))).Phase);
        Assert.Equal(StartPhase.Offline, (await StartupFlow.LoadAsync(new FakeHandler().Reply(503).Client(), new InMemoryCredentialStore(TestUtil.Key))).Phase);
        var revoked = await StartupFlow.LoadAsync(new FakeHandler().Reply(401, """{"error":"Missing or invalid whiteboard device key","code":"unauthorized"}""").Client(), new InMemoryCredentialStore(TestUtil.Key));
        Assert.Equal(StartPhase.Setup, revoked.Phase);
        Assert.NotNull(revoked.Note);
        var board = await StartupFlow.LoadAsync(new FakeHandler().Reply(200, """{"active":true,"sessionId":"s1"}""").Reply(200, """{"sessionId":"s1","pages":[]}""").Client(), new InMemoryCredentialStore(TestUtil.Key));
        Assert.Equal(StartPhase.Board, board.Phase);
        Assert.Equal("s1", board.State!["sessionId"]!.GetValue<string>());
    }

    [Fact]
    public async Task StartingABoardPostsSessionThenLoadsIt()
    {
        var h = new FakeHandler().Reply(201, """{"sessionId":"s2","created":true}""").Reply(200, """{"active":true,"sessionId":"s2"}""").Reply(200, """{"sessionId":"s2"}""");
        var r = await StartupFlow.StartAsync(h.Client(), new InMemoryCredentialStore(TestUtil.Key));
        Assert.Equal(StartPhase.Board, r.Phase);
        Assert.Equal(["POST /session", "GET /status", "GET /state"], h.Requests.Select(x => $"{x.Req.Method} {x.Req.RequestUri!.AbsolutePath.Replace("/api/public/whiteboard", "")}"));
    }
}
