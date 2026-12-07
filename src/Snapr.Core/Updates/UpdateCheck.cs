using System.Text.Json;

namespace Snapr.Core.Updates;

/// <summary>A full GitHub release: clean version ("0.4.0") and its checked release-page URL.</summary>
public sealed record LatestRelease(string Version, string Url);

/// <summary>What the update check remembers between runs, in its own file so Settings can't overwrite it.</summary>
public sealed record UpdateState(DateTimeOffset? LastCheck = null, string? LastAnnounced = null, LatestRelease? Latest = null)
{
    public static string DefaultPath { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Snapr", "update-check.json");

    public static UpdateState Load(string path)
    {
        try
        {
            var s = File.Exists(path) ? JsonSerializer.Deserialize<UpdateState>(File.ReadAllText(path), SnaprJson.Options) ?? new() : new();
            // JSON can leave the non-nullable strings null; drop a half-filled release rather than crash later.
            return s.Latest is { Version: null } or { Url: null } ? s with { Latest = null } : s;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Log.Write($"Update state unreadable, starting fresh: {path}", ex);
            return new();
        }
    }

    public static void Save(UpdateState state, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(state, SnaprJson.Options));
    }
}

/// <summary>Pure rules for the daily update check: parse, compare, vet the link, schedule, decide.</summary>
public static class UpdateCheck
{
    public const string ApiUrl = "https://api.github.com/repos/teransarathchandra/snapr/releases/latest";
    const string ReleasesPath = "/teransarathchandra/snapr/releases/";
    public static readonly TimeSpan Interval = TimeSpan.FromHours(24);
    public static readonly TimeSpan MinDelay = TimeSpan.FromMinutes(1);

    /// <summary>"v0.4.0-beta+abc" → "0.4.0".</summary>
    public static string Clean(string version)
    {
        var v = version.Trim();
        if (v.StartsWith('v') || v.StartsWith('V')) v = v[1..];
        var cut = v.IndexOfAny(['-', '+']);
        return cut < 0 ? v : v[..cut];
    }

    // Missing parts count as 0, so "0.3" equals "0.3.0".
    static Version? ToVersion(string s) =>
        Version.TryParse(Clean(s), out var v) ? new Version(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0)) : null;

    /// <summary>CI builds say 0.0.0 and local builds say 0.1.0 (the csproj default); only release builds check.</summary>
    public static bool IsDevBuild(string version) => Clean(version) is "0.0.0" or "0.1.0";

    public static bool IsNewer(string current, string latest) =>
        ToVersion(current) is { } c && ToVersion(latest) is { } l && l > c;

    /// <summary>The normalised URL if it is this repo's release page on github.com over https, else null.</summary>
    public static string? ReleaseUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps && u.Host == "github.com"
        && u.IsDefaultPort && u.UserInfo.Length == 0 && u.AbsolutePath.StartsWith(ReleasesPath, StringComparison.Ordinal)
            ? u.AbsoluteUri : null;

    /// <summary>GitHub's releases/latest JSON → a full release, or null for anything unexpected.</summary>
    public static LatestRelease? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object
                || !r.TryGetProperty("tag_name", out var tag) || tag.ValueKind != JsonValueKind.String
                || !r.TryGetProperty("html_url", out var html) || html.ValueKind != JsonValueKind.String
                || !r.TryGetProperty("draft", out var draft) || draft.ValueKind != JsonValueKind.False
                || !r.TryGetProperty("prerelease", out var pre) || pre.ValueKind != JsonValueKind.False)
                return null;
            var version = Clean(tag.GetString()!);
            return ToVersion(version) is not null && ReleaseUrl(html.GetString()!) is { } url ? new(version, url) : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return null; } // InvalidOperation: lone-surrogate escape in GetString
    }

    /// <summary>Time until the next check: 24 h after the last, never under a minute; none or a future one (clock went back) → a minute.</summary>
    public static TimeSpan NextDelay(DateTimeOffset? lastCheck, DateTimeOffset now)
    {
        if (lastCheck is not { } last || last > now) return MinDelay;
        var left = last + Interval - now;
        return left < MinDelay ? MinDelay : left;
    }

    /// <summary>After one check (fetched null = failed): the state to save, the release for the menu, and whether to pop up.</summary>
    public static (UpdateState State, LatestRelease? Show, bool Announce) Apply(UpdateState state, LatestRelease? fetched, string current, DateTimeOffset now)
    {
        var show = fetched is null ? Pending(state, current) : IsNewer(current, fetched.Version) ? fetched : null;
        var announce = fetched is not null && show is not null && state.LastAnnounced != show.Version;
        return (state with
        {
            LastCheck = now,
            Latest = fetched ?? state.Latest,
            LastAnnounced = announce ? show!.Version : state.LastAnnounced,
        }, show, announce);
    }

    /// <summary>The saved release to show in the menu at startup, if it is still newer and still a valid link.</summary>
    public static LatestRelease? Pending(UpdateState state, string current) =>
        state.Latest is { } l && IsNewer(current, l.Version) && ReleaseUrl(l.Url) is { } url ? l with { Url = url } : null;
}
