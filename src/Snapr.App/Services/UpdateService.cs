using System.Net.Http;
using System.Net.Http.Headers;
using System.IO;
using System.Windows.Threading;
using Snapr.Core;
using Snapr.Core.Updates;

namespace Snapr.App.Services;

/// <summary>Asks GitHub for the latest release. Failures are logged, never shown.</summary>
public sealed partial class UpdateService : IDisposable
{
    readonly string _version, _statePath, _url;
    readonly Action<LatestRelease?, bool> _onResult;
    readonly DispatcherTimer _timer = new();
    bool _on, _running, _devLogged;
    CancellationTokenSource? _cts;

    /// <summary>Create on the UI thread. <paramref name="onResult"/>(release to show or null, announce) runs on the UI thread.</summary>
    public UpdateService(string version, Action<LatestRelease?, bool> onResult, string statePath, string url = UpdateCheck.ApiUrl)
    {
        (_version, _onResult, _statePath, _url) = (version, onResult, statePath, url);
        _timer.Tick += async (_, _) => await TickAsync();
    }

    public void SetEnabled(bool on)
    {
        if (on == _on) return;
        if (!on)
        {
            _on = false;
            _timer.Stop();
            _cts?.Cancel();
            _onResult(null, false);
            return;
        }
        if (UpdateCheck.IsDevBuild(_version))
        {
            if (!_devLogged) Log.Write("Update check skipped: dev build");
            _devLogged = true;
            return;
        }
        _on = true;
        var s = UpdateState.Load(_statePath);
        _onResult(UpdateCheck.Pending(s, _version), false);
        _timer.Interval = UpdateCheck.NextDelay(s.LastCheck, DateTimeOffset.UtcNow);
        _timer.Start();
    }

    async Task TickAsync()
    {
        if (_running) return;
        _running = true;
        _timer.Stop();
        try
        {
            _cts = new();
            var fetched = await FetchAsync(_url, _version, TimeSpan.FromSeconds(15), _cts.Token);
            if (!_on) return;
            var (s, show, announce) = UpdateCheck.Apply(UpdateState.Load(_statePath), fetched, _version, DateTimeOffset.UtcNow);
            try { UpdateState.Save(s, _statePath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write("Update state save failed", ex); }
            _onResult(show, announce);
        }
        catch (OperationCanceledException) { }   // switched off mid-check
        catch (Exception ex) { Log.Write("Update check failed", ex); }
        finally
        {
            _running = false;
            if (_on)
            {
                _timer.Interval = UpdateCheck.Interval;   // this check just happened, whether or not it worked
                _timer.Start();
            }
        }
    }

    public void Dispose()
    {
        _on = false;   // an in-flight check must not re-arm the timer or touch the disposed tray
        _timer.Stop();
        _cts?.Cancel();
    }

    static readonly HttpClient Http = new(new SocketsHttpHandler { UseCookies = false })   // never send back a cookie: only the agreed headers go out
    {
        Timeout = Timeout.InfiniteTimeSpan,
        MaxResponseContentBufferSize = 1 << 20,
    };

    /// <summary>The latest release, or null on any failure. Throws OperationCanceledException only if the caller cancels.</summary>
    public static async Task<LatestRelease?> FetchAsync(string url, string version, TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.UserAgent.Add(new ProductInfoHeaderValue("Snapr", UpdateCheck.Clean(version)));
            req.Headers.Accept.ParseAdd("application/vnd.github+json");
            req.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
            using var resp = await Http.SendAsync(req, cts.Token);
            if (!resp.IsSuccessStatusCode)
            {
                Log.Write($"Update check: HTTP {(int)resp.StatusCode}");
                return null;
            }
            var release = UpdateCheck.Parse(await resp.Content.ReadAsStringAsync(cts.Token));
            if (release is null) Log.Write("Update check: unexpected reply");
            return release;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (OperationCanceledException)
        {
            Log.Write("Update check: timed out");
            return null;
        }
        catch (Exception ex) // network, TLS, oversized body, unknown charset: never shown, only logged
        {
            Log.Write("Update check failed", ex);
            return null;
        }
    }
}
