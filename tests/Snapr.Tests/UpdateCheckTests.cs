using Snapr.Core.Updates;

namespace Snapr.Tests;

public sealed class UpdateCheckTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("snapr-update").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    const string Good = "https://github.com/teransarathchandra/snapr/releases/tag/v0.4.0";
    static readonly DateTimeOffset Now = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
    static readonly LatestRelease R4 = new("0.4.0", Good);

    static string Json(string tag = "\"v0.4.0\"", string url = $"\"{Good}\"", string draft = "false", string pre = "false") =>
        $$"""{"tag_name":{{tag}},"html_url":{{url}},"draft":{{draft}},"prerelease":{{pre}},"body":"notes"}""";

    [Theory]
    [InlineData("v0.4.0", "0.4.0")]
    [InlineData("0.4.0-beta.1", "0.4.0")]
    [InlineData("0.1.0+d6abfd7", "0.1.0")]
    [InlineData(" V1.2.3 ", "1.2.3")]
    public void Clean_strips_prefix_and_suffix(string input, string expected) => Assert.Equal(expected, UpdateCheck.Clean(input));

    [Theory]
    [InlineData("0.0.0", true)]
    [InlineData("0.1.0+abc", true)]
    [InlineData("0.3.0", false)]
    public void IsDevBuild_cases(string version, bool expected) => Assert.Equal(expected, UpdateCheck.IsDevBuild(version));

    [Theory]
    [InlineData("0.3.0", "0.4.0", true)]
    [InlineData("0.3.0", "v0.3.0", false)]
    [InlineData("0.4.0", "0.3.0", false)]
    [InlineData("0.9.0", "0.10.0", true)]
    [InlineData("0.3.0", "0.3", false)]
    [InlineData("0.3.0+abc", "0.3.1", true)]
    [InlineData("0.3.0", "garbage", false)]
    [InlineData("garbage", "0.4.0", false)]
    public void IsNewer_cases(string current, string latest, bool expected) => Assert.Equal(expected, UpdateCheck.IsNewer(current, latest));

    [Fact]
    public void ReleaseUrl_accepts_the_repo_release_page() => Assert.Equal(Good, UpdateCheck.ReleaseUrl(Good));

    [Theory]
    [InlineData("http://github.com/teransarathchandra/snapr/releases/tag/v0.4.0")]
    [InlineData("https://evil.com/teransarathchandra/snapr/releases/tag/v0.4.0")]
    [InlineData("https://github.com/other/snapr/releases/tag/v0.4.0")]
    [InlineData("https://github.com/teransarathchandra/snapr/releases/../../evil")]
    [InlineData("https://user@github.com/teransarathchandra/snapr/releases/tag/v0.4.0")]
    [InlineData("https://github.com:8443/teransarathchandra/snapr/releases/tag/v0.4.0")]
    [InlineData("https://github.com.evil.com/teransarathchandra/snapr/releases/tag/v0.4.0")]
    [InlineData("https://github.com./teransarathchandra/snapr/releases/tag/v0.4.0")]
    [InlineData("javascript:alert(1)")]
    [InlineData("")]
    public void ReleaseUrl_rejects_anything_else(string url) => Assert.Null(UpdateCheck.ReleaseUrl(url));

    [Fact]
    public void Parse_reads_a_full_release() => Assert.Equal(R4, UpdateCheck.Parse(Json()));

    [Theory]
    [InlineData("not json")]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("\"text\"")]
    [InlineData("<html><body>Sign in to Wi-Fi</body></html>")]
    public void Parse_rejects_non_objects(string json) => Assert.Null(UpdateCheck.Parse(json));

    [Fact]
    public void ReleaseUrl_normalises_host_case() =>
        Assert.Equal(Good, UpdateCheck.ReleaseUrl("https://GitHub.com/teransarathchandra/snapr/releases/tag/v0.4.0"));

    [Fact]
    public void Parse_rejects_lone_surrogate_tag() => Assert.Null(UpdateCheck.Parse(Json(tag: "\"\\ud800\"")));

    [Fact]
    public void Parse_rejects_draft() => Assert.Null(UpdateCheck.Parse(Json(draft: "true")));

    [Fact]
    public void Parse_rejects_prerelease() => Assert.Null(UpdateCheck.Parse(Json(pre: "true")));

    [Fact]
    public void Parse_rejects_number_tag() => Assert.Null(UpdateCheck.Parse(Json(tag: "5")));

    [Fact]
    public void Parse_rejects_unversioned_tag() => Assert.Null(UpdateCheck.Parse(Json(tag: "\"latest\"")));

    [Fact]
    public void Parse_rejects_foreign_url() => Assert.Null(UpdateCheck.Parse(Json(url: "\"https://evil.com/x\"")));

    [Fact]
    public void Parse_rejects_missing_field() =>
        Assert.Null(UpdateCheck.Parse($$"""{"tag_name":"v0.4.0","html_url":"{{Good}}","draft":false}"""));

    [Fact]
    public void NextDelay_no_last_check_is_one_minute() => Assert.Equal(TimeSpan.FromMinutes(1), UpdateCheck.NextDelay(null, Now));

    [Fact]
    public void NextDelay_waits_out_the_day() => Assert.Equal(TimeSpan.FromHours(22), UpdateCheck.NextDelay(Now.AddHours(-2), Now));

    [Fact]
    public void NextDelay_floor_is_one_minute() =>
        Assert.Equal(TimeSpan.FromMinutes(1), UpdateCheck.NextDelay(Now.AddHours(-24).AddSeconds(30), Now));

    [Fact]
    public void NextDelay_overdue_is_one_minute() => Assert.Equal(TimeSpan.FromMinutes(1), UpdateCheck.NextDelay(Now.AddHours(-25), Now));

    [Fact]
    public void NextDelay_future_last_check_is_one_minute() => Assert.Equal(TimeSpan.FromMinutes(1), UpdateCheck.NextDelay(Now.AddHours(1), Now));

    [Fact]
    public void Apply_first_sight_announces_and_records()
    {
        var (state, show, announce) = UpdateCheck.Apply(new UpdateState(), R4, "0.3.0", Now);
        Assert.Equal(R4, show);
        Assert.True(announce);
        Assert.Equal(new UpdateState(Now, "0.4.0", R4), state);
    }

    [Fact]
    public void Apply_known_version_does_not_announce_again()
    {
        var (state, show, announce) = UpdateCheck.Apply(new UpdateState(Now.AddDays(-1), "0.4.0", R4), R4, "0.3.0", Now);
        Assert.Equal(R4, show);
        Assert.False(announce);
        Assert.Equal(new UpdateState(Now, "0.4.0", R4), state);
    }

    [Fact]
    public void Apply_newer_than_announced_announces()
    {
        var r5 = new LatestRelease("0.5.0", "https://github.com/teransarathchandra/snapr/releases/tag/v0.5.0");
        var (state, show, announce) = UpdateCheck.Apply(new UpdateState(Now.AddDays(-1), "0.4.0", R4), r5, "0.3.0", Now);
        Assert.Equal(r5, show);
        Assert.True(announce);
        Assert.Equal("0.5.0", state.LastAnnounced);
    }

    [Fact]
    public void Apply_failed_check_keeps_latest_and_counts_as_a_check()
    {
        var (state, show, announce) = UpdateCheck.Apply(new UpdateState(Now.AddDays(-1), "0.4.0", R4), null, "0.3.0", Now);
        Assert.Equal(R4, show);
        Assert.False(announce);
        Assert.Equal(new UpdateState(Now, "0.4.0", R4), state);
    }

    [Fact]
    public void Apply_up_to_date_shows_nothing()
    {
        var r3 = new LatestRelease("0.3.0", "https://github.com/teransarathchandra/snapr/releases/tag/v0.3.0");
        var (state, show, announce) = UpdateCheck.Apply(new UpdateState(), r3, "0.3.0", Now);
        Assert.Null(show);
        Assert.False(announce);
        Assert.Equal(new UpdateState(Now, null, r3), state);
    }

    [Fact]
    public void Pending_shows_saved_newer_release() => Assert.Equal(R4, UpdateCheck.Pending(new UpdateState(Now, "0.4.0", R4), "0.3.0"));

    [Fact]
    public void Pending_nothing_once_updated() => Assert.Null(UpdateCheck.Pending(new UpdateState(Now, "0.4.0", R4), "0.4.0"));

    [Fact]
    public void Pending_ignores_edited_foreign_url() =>
        Assert.Null(UpdateCheck.Pending(new UpdateState(Now, null, new LatestRelease("0.4.0", "https://evil.com/x")), "0.3.0"));

    [Fact]
    public void Pending_nothing_without_latest() => Assert.Null(UpdateCheck.Pending(new UpdateState(), "0.3.0"));

    [Fact]
    public void State_round_trips()
    {
        var path = Path.Combine(_dir, "sub", "update-check.json");
        var s = new UpdateState(Now, "0.4.0", R4);
        UpdateState.Save(s, path);
        Assert.Equal(s, UpdateState.Load(path));
    }

    [Theory]
    [InlineData("{ nope")]
    [InlineData("[]")]
    [InlineData("""{"lastCheck":5}""")]
    [InlineData("null")]
    [InlineData("""{"latest":{}}""")]
    [InlineData("""{"latest":{"version":"0.4.0"}}""")]
    public void State_unreadable_is_fresh(string json)
    {
        var path = Path.Combine(_dir, "bad.json");
        File.WriteAllText(path, json);
        Assert.Equal(new UpdateState(), UpdateState.Load(path));
    }

    [Fact]
    public void State_missing_is_fresh() => Assert.Equal(new UpdateState(), UpdateState.Load(Path.Combine(_dir, "none.json")));
}
