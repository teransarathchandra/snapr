using System.Net;
using System.Net.Sockets;
using Snapr.App.Services;
using Snapr.Core.Updates;

namespace Snapr.Tests;

public sealed class UpdateServiceTests
{
    const string Good = "https://github.com/teransarathchandra/snapr/releases/tag/v0.4.0";
    const string Body = $$"""{"tag_name":"v0.4.0","html_url":"{{Good}}","draft":false,"prerelease":false}""";
    static readonly TimeSpan T = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task Fetch_ok_returns_release_and_sends_only_the_agreed_headers()
    {
        using var s = TestServer.TryStart();
        if (s is null) return;
        s.ServeOnce(200, Body);
        var r = await UpdateService.FetchAsync(s.Url, "0.3.0+abc", T, default);
        Assert.Equal(new LatestRelease("0.4.0", Good), r);
        var h = (await s.Served!).Headers;
        Assert.Equal("Snapr/0.3.0", h["User-Agent"]);
        Assert.Equal("application/vnd.github+json", h["Accept"]);
        Assert.Equal("2022-11-28", h["X-GitHub-Api-Version"]);
        Assert.Null(h["Authorization"]);
        Assert.Null(h["Cookie"]);
    }

    [Fact]
    public async Task Fetch_rate_limited_returns_null()
    {
        using var s = TestServer.TryStart();
        if (s is null) return;
        s.ServeOnce(403, Body);   // a valid body: only the status check can reject it
        Assert.Null(await UpdateService.FetchAsync(s.Url, "0.3.0", T, default));
    }

    [Fact]
    public async Task Fetch_server_error_returns_null()
    {
        using var s = TestServer.TryStart();
        if (s is null) return;
        s.ServeOnce(500, Body);
        Assert.Null(await UpdateService.FetchAsync(s.Url, "0.3.0", T, default));
    }

    [Fact]
    public async Task Fetch_html_body_returns_null()
    {
        using var s = TestServer.TryStart();
        if (s is null) return;
        s.ServeOnce(200, "<html>Sign in</html>");
        Assert.Null(await UpdateService.FetchAsync(s.Url, "0.3.0", T, default));
    }

    [Fact]
    public async Task Fetch_too_large_returns_null()
    {
        using var s = TestServer.TryStart();
        if (s is null) return;
        s.ServeOnce(200, new string(' ', (1 << 20) + 1) + Body);
        Assert.Null(await UpdateService.FetchAsync(s.Url, "0.3.0", T, default));
    }

    [Fact]
    public async Task Fetch_timeout_returns_null()
    {
        using var s = TestServer.TryStart();
        if (s is null) return;
        s.ServeOnce(200, null);
        Assert.Null(await UpdateService.FetchAsync(s.Url, "0.3.0", TimeSpan.FromMilliseconds(300), default));
    }

    [Fact]
    public async Task Fetch_caller_cancel_throws()
    {
        using var s = TestServer.TryStart();
        if (s is null) return;
        s.ServeOnce(200, null);
        using var cts = new CancellationTokenSource();
        cts.CancelAfter(300);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => UpdateService.FetchAsync(s.Url, "0.3.0", T, cts.Token));
    }

    [Fact]
    public async Task Fetch_no_server_returns_null()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        Assert.Null(await UpdateService.FetchAsync($"http://localhost:{port}/", "0.3.0", T, default));
    }
}
