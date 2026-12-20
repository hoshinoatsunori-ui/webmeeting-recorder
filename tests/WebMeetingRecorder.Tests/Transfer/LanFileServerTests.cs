using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using Xunit;

namespace WebMeetingRecorder.Tests;

public class LanFileServerRouteTests
{
    [Theory]
    [InlineData("GET", "/T/", "Index", -1)]
    [InlineData("GET", "/T/guide", "Guide", -1)]
    [InlineData("GET", "/T/f/3", "File", 3)]
    [InlineData("GET", "/X/", "NotFound", -1)]
    [InlineData("POST", "/T/", "MethodNotAllowed", -1)]
    [InlineData("GET", "/T/f/../x", "NotFound", -1)]
    [InlineData("GET", "/T/f/-1", "NotFound", -1)]
    [InlineData("GET", "/favicon.ico", "NotFound", -1)]
    [InlineData("GET", "/T", "NotFound", -1)]
    public void ParseRoute_Cases(string method, string path, string kind, int index) =>
        Assert.Equal(new Route(Enum.Parse<RouteKind>(kind), index), LanFileServer.ParseRoute(method, path, "T"));

    [Fact]
    public void ContentDisposition_EncodesUtf8()
    {
        string cd = LanFileServer.ContentDisposition("会議_2026-12-20_1530.mp3");
        Assert.StartsWith("attachment;", cd);
        Assert.Contains("filename*=UTF-8''%E4%BC%9A%E8%AD%B0_2026-12-20_1530.mp3", cd);
        int start = cd.IndexOf("filename=\"", StringComparison.Ordinal) + 10;
        string ascii = cd[start..cd.IndexOf('"', start)];
        Assert.True(ascii.Length > 0 && ascii.All(c => c < 128), ascii);
    }

    [Fact]
    public void Token_Is22CharBase64Url()
    {
        using var a = new LanFileServer(() => Array.Empty<SendableRecording>(), IPAddress.Loopback);
        using var b = new LanFileServer(() => Array.Empty<SendableRecording>(), IPAddress.Loopback);
        Assert.Equal(22, a.Token.Length);
        Assert.Matches("^[A-Za-z0-9_-]+$", a.Token);
        Assert.NotEqual(a.Token, b.Token);
    }
}

public sealed class LanFileServerTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), "wmr-server-" + Guid.NewGuid().ToString("N"));
    private readonly List<SendableRecording> items = new();
    private readonly LanFileServer server;
    private readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(10) };

    public LanFileServerTests()
    {
        Directory.CreateDirectory(dir);
        server = new LanFileServer(() => items, IPAddress.Loopback, preferredPort: 0);
        server.Start();
    }

    public void Dispose()
    {
        http.Dispose();
        server.Dispose();
        Directory.Delete(dir, true);
    }

    private string Base => $"http://127.0.0.1:{server.Port}/{server.Token}/";

    private byte[] AddFile(string name, int size)
    {
        var data = new byte[size];
        new Random(size).NextBytes(data);
        string p = Path.Combine(dir, name);
        File.WriteAllBytes(p, data);
        items.Add(new SendableRecording(p, RecordingCatalog.ToDownloadName(name), size, DateTime.Now, false));
        return data;
    }

    [Fact]
    public async Task Index_ReturnsHtmlWithItems()
    {
        AddFile("会議_20261220_153012.mp3", 100);
        var res = await http.GetAsync(Base);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("text/html", res.Content.Headers.ContentType?.MediaType);
        Assert.Contains("会議_2026-12-20_1530.mp3", await res.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task File_ReturnsBytesAndHeaders()
    {
        var data = AddFile("会議_20261220_153012.mp3", 300_000);
        var res = await http.GetAsync(Base + "f/0");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("audio/mpeg", res.Content.Headers.ContentType?.MediaType);
        Assert.Equal(data.Length, res.Content.Headers.ContentLength);
        Assert.Equal("attachment", res.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal(data, await res.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task WrongToken_Returns404()
    {
        var res = await http.GetAsync($"http://127.0.0.1:{server.Port}/wrongtoken/");
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
    }

    [Fact]
    public async Task IndexOutOfRange_Returns404()
    {
        AddFile("会議_20261220_153012.mp3", 10);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync(Base + "f/1")).StatusCode);
    }

    [Fact]
    public async Task Post_Returns405()
    {
        var res = await http.PostAsync(Base, new StringContent("x"));
        Assert.Equal(HttpStatusCode.MethodNotAllowed, res.StatusCode);
    }

    [Fact]
    public async Task RangeHeader_IsIgnoredAndFullFileReturned()
    {
        var data = AddFile("会議_20261220_153012.mp3", 1000);
        var req = new HttpRequestMessage(HttpMethod.Get, Base + "f/0");
        req.Headers.Range = new RangeHeaderValue(0, 9);
        var res = await http.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal(data.Length, (await res.Content.ReadAsByteArrayAsync()).Length);
    }

    [Fact]
    public async Task ClientAbortMidDownload_ServerKeepsServing()
    {
        AddFile("会議_20261220_153012.mp3", 5_000_000);
        using (var res = await http.GetAsync(Base + "f/0", HttpCompletionOption.ResponseHeadersRead))
        using (var s = await res.Content.ReadAsStreamAsync())
        {
            var buf = new byte[1024];
            await s.ReadAsync(buf);
        }
        await Task.Delay(200);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync(Base)).StatusCode);
    }

    [Fact]
    public async Task PreferredPortInUse_FallsBackToOtherPort()
    {
        var blocker = new TcpListener(IPAddress.Loopback, 0);
        blocker.Start();
        int busyPort = ((IPEndPoint)blocker.LocalEndpoint).Port;
        try
        {
            using var s2 = new LanFileServer(() => items, IPAddress.Loopback, preferredPort: busyPort);
            s2.Start();
            Assert.NotEqual(busyPort, s2.Port);
            var res = await http.GetAsync($"http://127.0.0.1:{s2.Port}/{s2.Token}/");
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        }
        finally
        {
            blocker.Stop();
        }
    }

    [Fact]
    public async Task FileDeletedAfterListing_Returns404()
    {
        AddFile("会議_20261220_153012.mp3", 10);
        File.Delete(items[0].Path);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync(Base + "f/0")).StatusCode);
    }

    [Fact]
    public async Task ConcurrentRequests_AllSucceed()
    {
        AddFile("会議_20261220_153012.mp3", 10);
        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => http.GetAsync(Base)));
        Assert.All(results, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
    }

    [Fact]
    public async Task Stopped_RefusesConnections()
    {
        string url = Base;
        server.Stop();
        await Assert.ThrowsAsync<HttpRequestException>(() => http.GetAsync(url));
    }

    [Fact]
    public async Task LastActivity_UpdatesOnRequest()
    {
        var before = server.LastActivityUtc;
        await Task.Delay(20);
        await http.GetAsync(Base);
        Assert.True(server.LastActivityUtc > before);
    }

    [Fact]
    public async Task Guide_ReturnsHtml()
    {
        var res = await http.GetAsync(Base + "guide");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Contains("ショートカット", await res.Content.ReadAsStringAsync());
    }
}
