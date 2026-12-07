using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Snapr.Tests;

/// <summary>A one-shot localhost HTTP server for tests.</summary>
internal sealed class TestServer : IDisposable
{
    public HttpListener Listener = new();
    public string Url;
    public Task<(System.Collections.Specialized.NameValueCollection Headers, byte[] Body)>? Served;

    TestServer()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        Url = $"http://localhost:{port}/";
        Listener.Prefixes.Add(Url);
        Listener.Start();
    }

    internal static TestServer? TryStart()
    {
        try { return new TestServer(); }
        catch (HttpListenerException) { return null; } // no URL ACL: skip
    }

    /// <summary>Serves one request; a null body never answers.</summary>
    public void ServeOnce(int status, string? body, string? location = null) => Served = Task.Run(async () =>
    {
        var ctx = await Listener.GetContextAsync();
        using var ms = new MemoryStream();
        await ctx.Request.InputStream.CopyToAsync(ms);
        var seen = (ctx.Request.Headers, ms.ToArray());
        if (body is null) { await Task.Delay(3000); return seen; }
        ctx.Response.StatusCode = status;
        if (location is not null) ctx.Response.RedirectLocation = location;
        var b = Encoding.UTF8.GetBytes(body);
        await ctx.Response.OutputStream.WriteAsync(b);
        ctx.Response.Close();
        return seen;
    });

    public void Dispose() => Listener.Close();
}
