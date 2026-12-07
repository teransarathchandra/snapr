using Snapr.Core;
using Snapr.Core.Output;
using Snapr.Core.Video;

namespace Snapr.Tests;

public sealed class WalkthroughTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("snapr-wt-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    static WalkStep S(double set = 3, double? clip = null) => new("s.png", set, clip is null ? null : "c.wav", clip ?? 0);

    static void Near(double[] expected, IReadOnlyList<double> actual)
    {
        Assert.Equal(expected.Length, actual.Count);
        for (var i = 0; i < expected.Length; i++) Assert.Equal(expected[i], actual[i], 6);
    }

    [Fact]
    public void Three_plain_steps_with_crossfade()
    {
        var t = Walkthrough.Timing([S(), S(), S()], crossfade: true);
        Near([3, 3, 3], t.Durations);
        Near([2.7, 5.4], t.FadeOffsets);
        Near([0, 3.0, 5.7], t.AudioStarts);
        Assert.Equal(8.4, t.Total, 6);
    }

    [Fact]
    public void Three_plain_steps_without_crossfade()
    {
        var t = Walkthrough.Timing([S(), S(), S()], crossfade: false);
        Near([3, 6], t.FadeOffsets);
        Near([0, 3, 6], t.AudioStarts);
        Assert.Equal(9, t.Total, 6);
    }

    [Fact]
    public void Middle_clip_lengthens_its_step_past_both_fades()
    {
        var t = Walkthrough.Timing([S(), S(clip: 4.0), S()], crossfade: true);
        Near([3, 5.1, 3], t.Durations);
        Near([2.7, 7.5], t.FadeOffsets);
        Near([0, 3.0, 7.8], t.AudioStarts);
        Assert.Equal(10.5, t.Total, 6);
    }

    [Fact]
    public void First_and_last_steps_lose_one_fade_each()
    {
        var t = Walkthrough.Timing([S(clip: 2.8), S(clip: 5.0)], crossfade: true);
        Near([3.6, 5.8], t.Durations);
        Near([3.3], t.FadeOffsets);
        Near([0, 3.6], t.AudioStarts);
        Assert.Equal(9.1, t.Total, 6);
    }

    [Fact]
    public void Single_step_has_no_fades()
    {
        var t = Walkthrough.Timing([S(clip: 1.0)], crossfade: true);
        Near([3], t.Durations);
        Assert.Empty(t.FadeOffsets);
        Near([0], t.AudioStarts);
        Assert.Equal(3, t.Total, 6);
    }

    [Fact]
    public void Set_seconds_are_clamped_but_a_long_clip_is_not()
    {
        var t = Walkthrough.Timing([S(0.2), S(99), S(99, clip: 70)], crossfade: false);
        Near([1, 60, 70.5], t.Durations);
    }

    [Fact]
    public void Args_with_one_clip_and_crossfade()
    {
        var a = Walkthrough.Args([new("s0.png", 3, null, 0), new("s1.png", 3, "c1.wav", 2)], crossfade: true, "o.mp4");
        Assert.Equal(["-y", "-loop", "1", "-framerate", "30", "-t", "3", "-i", "s0.png", "-loop", "1", "-framerate", "30", "-t", "3", "-i", "s1.png", "-i", "c1.wav"], a.Take(19));
        var graph = a[a.ToList().IndexOf("-filter_complex") + 1];
        Assert.Contains("[0:v]fps=30,format=yuv420p,setsar=1[v0]", graph);
        Assert.Contains("[v0][v1]xfade=transition=fade:duration=0.3:offset=2.7[v]", graph);
        Assert.Contains("[2:a]aresample=48000,adelay=3000:all=1[a]", graph);
        Assert.DoesNotContain("amix", graph);
        Assert.Contains("[a]", a);
        Assert.Equal(["-t", "5.7", "-movflags", "+faststart", "-progress", "pipe:1", "-nostats", "-f", "mp4", "o.mp4"], a.TakeLast(10));
        Assert.Contains("aac", a);
    }

    [Fact]
    public void Args_with_two_clips_mix_them()
    {
        var a = Walkthrough.Args([new("s0.png", 3, "c0.wav", 1), new("s1.png", 3, "c1.wav", 1)], crossfade: true, "o.mp4");
        var graph = a[a.ToList().IndexOf("-filter_complex") + 1];
        Assert.Contains("[2:a]aresample=48000,adelay=0:all=1[a0]", graph);
        Assert.Contains("[3:a]aresample=48000,adelay=3000:all=1[a1]", graph);
        Assert.Contains("[a0][a1]amix=inputs=2:duration=longest:normalize=0[a]", graph);
    }

    [Fact]
    public void Args_without_clips_or_crossfade()
    {
        var a = Walkthrough.Args([new("s0.png", 2, null, 0), new("s1.png", 4, null, 0)], crossfade: false, "o.mp4");
        var graph = a[a.ToList().IndexOf("-filter_complex") + 1];
        Assert.Contains("[v0][v1]concat=n=2:v=1:a=0[v]", graph);
        Assert.DoesNotContain("xfade", graph);
        Assert.DoesNotContain("[a]", a);
        Assert.DoesNotContain("aac", a);
        Assert.Equal(["-t", "6"], a.SkipWhile(x => x != "-r").Skip(2).Take(2));
    }

    [Fact]
    public void Args_need_a_step() => Assert.Throws<ArgumentException>(() => Walkthrough.Args([], true, "o.mp4"));

    [Theory]
    [InlineData(800, 600, 800, 600)]
    [InlineData(3840, 1080, 1920, 540)]
    [InlineData(1400, 9000, 168, 1080)]
    [InlineData(2000, 1500, 1440, 1080)]
    [InlineData(1, 10000, 1, 1080)]
    public void Fit_scales_down_only(int w, int h, int ew, int eh) => Assert.Equal((ew, eh), Walkthrough.Fit(w, h));

    [Fact]
    public void Walkthrough_path_is_named_and_numbered()
    {
        var now = new DateTime(2026, 11, 16, 9, 5, 7);
        var first = CapturePaths.NewWalkthroughPath(_dir, now);
        Assert.Equal(Path.Combine(_dir, "Snapr_Walkthrough_20261116_090507.mp4"), first);
        File.WriteAllText(first, "");
        Assert.Equal(Path.Combine(_dir, "Snapr_Walkthrough_20261116_090507_2.mp4"), CapturePaths.NewWalkthroughPath(_dir, now));
    }

    [Fact]
    public void Cleanup_with_walk_prefix_only_deletes_old_walk_folders()
    {
        var now = DateTime.UtcNow;
        var oldWalk = Directory.CreateDirectory(Path.Combine(_dir, Walkthrough.TempPrefix + "a")).FullName;
        var newWalk = Directory.CreateDirectory(Path.Combine(_dir, Walkthrough.TempPrefix + "b")).FullName;
        var oldShare = Directory.CreateDirectory(Path.Combine(_dir, ShareTemp.Prefix + "c")).FullName;
        Directory.SetLastWriteTimeUtc(oldWalk, now.AddDays(-2));
        Directory.SetLastWriteTimeUtc(oldShare, now.AddDays(-2));
        Assert.Equal(1, ShareTemp.Clean(_dir, now, TimeSpan.FromDays(1), Walkthrough.TempPrefix));
        Assert.False(Directory.Exists(oldWalk));
        Assert.True(Directory.Exists(newWalk));
        Assert.True(Directory.Exists(oldShare));
    }
}
