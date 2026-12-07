using System.Globalization;
using System.Text;

namespace Snapr.Core.Video;

/// <summary>One step of a walkthrough: a 1920×1080 still and an optional voice clip (spec round 3 §3).</summary>
public sealed record WalkStep(string Still, double SetSeconds, string? Clip, double ClipSeconds);

public sealed record WalkTiming(IReadOnlyList<double> Durations, IReadOnlyList<double> FadeOffsets, IReadOnlyList<double> AudioStarts, double Total);

/// <summary>Timeline math and ffmpeg arguments for turning pictures into a video. Passed via ArgumentList, so no quoting.</summary>
public static class Walkthrough
{
    public const double Fade = 0.3, ClipPad = 0.5, MinSeconds = 1, MaxSeconds = 60, DefaultSeconds = 3, MinClipSeconds = 0.3;
    public const int Width = 1920, Height = 1080, Fps = 30;
    public const string TempPrefix = "snapr-walk-";

    static string N(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>A step with a clip stays fully visible (between its fades) for the clip plus <see cref="ClipPad"/>.</summary>
    public static WalkTiming Timing(IReadOnlyList<WalkStep> steps, bool crossfade)
    {
        var n = steps.Count;
        var f = crossfade && n > 1 ? Fade : 0;
        var d = new double[n];
        for (var k = 0; k < n; k++)
        {
            var set = Math.Clamp(steps[k].SetSeconds, MinSeconds, MaxSeconds);
            var fades = (k > 0 ? f : 0) + (k < n - 1 ? f : 0);
            d[k] = steps[k].Clip is null ? set : Math.Max(set, steps[k].ClipSeconds + ClipPad + fades);
        }
        var offsets = new double[Math.Max(0, n - 1)];
        var audio = new double[n];
        var sum = 0.0;
        for (var k = 1; k < n; k++)
        {
            sum += d[k - 1];
            offsets[k - 1] = sum - k * f;
            audio[k] = offsets[k - 1] + f;
        }
        return new(d, offsets, audio, d.Sum() - Math.Max(0, n - 1) * f);
    }

    public static IReadOnlyList<string> Args(IReadOnlyList<WalkStep> steps, bool crossfade, string output)
    {
        if (steps.Count == 0) throw new ArgumentException("A walkthrough needs at least one step.", nameof(steps));
        var n = steps.Count;
        var t = Timing(steps, crossfade);
        var a = new List<string> { "-y" };
        for (var k = 0; k < n; k++) a.AddRange(["-loop", "1", "-framerate", N(Fps), "-t", N(t.Durations[k]), "-i", steps[k].Still]);
        var clips = Enumerable.Range(0, n).Where(k => steps[k].Clip is not null).ToArray();
        foreach (var k in clips) a.AddRange(["-i", steps[k].Clip!]);   // clip inputs follow the stills, in step order

        var g = new StringBuilder();
        for (var k = 0; k < n; k++) g.Append(CultureInfo.InvariantCulture, $"[{k}:v]fps={Fps},format=yuv420p,setsar=1[v{k}];");
        if (crossfade && n > 1)
        {
            var prev = "[v0]";
            for (var k = 1; k < n; k++)
            {
                var label = k == n - 1 ? "[v]" : $"[x{k}]";
                g.Append(CultureInfo.InvariantCulture, $"{prev}[v{k}]xfade=transition=fade:duration={N(Fade)}:offset={N(t.FadeOffsets[k - 1])}{label};");
                prev = label;
            }
        }
        else g.Append(string.Concat(Enumerable.Range(0, n).Select(k => $"[v{k}]"))).Append(CultureInfo.InvariantCulture, $"concat=n={n}:v=1:a=0[v];");
        for (var i = 0; i < clips.Length; i++)
        {
            var label = clips.Length == 1 ? "[a]" : $"[a{i}]";
            var ms = (long)Math.Round(t.AudioStarts[clips[i]] * 1000);
            g.Append(CultureInfo.InvariantCulture, $"[{n + i}:a]aresample=48000,adelay={ms}:all=1{label};");
        }
        if (clips.Length > 1)
            g.Append(string.Concat(Enumerable.Range(0, clips.Length).Select(i => $"[a{i}]"))).Append(CultureInfo.InvariantCulture, $"amix=inputs={clips.Length}:duration=longest:normalize=0[a];");

        a.AddRange(["-filter_complex", g.ToString().TrimEnd(';'), "-map", "[v]"]);
        if (clips.Length > 0) a.AddRange(["-map", "[a]"]);
        a.AddRange(["-c:v", "libx264", "-preset", "veryfast", "-crf", "23", "-pix_fmt", "yuv420p", "-r", N(Fps)]);
        if (clips.Length > 0) a.AddRange(["-c:a", "aac", "-b:a", "160k"]);
        a.AddRange(["-t", N(t.Total), "-movflags", "+faststart", "-progress", "pipe:1", "-nostats", "-f", "mp4", output]);
        return a;
    }

    /// <summary>The size a picture is drawn at inside the frame: scaled down to fit, never up, aspect kept.</summary>
    public static (int W, int H) Fit(int width, int height)
    {
        var s = Math.Min(1, Math.Min((double)Width / width, (double)Height / height));
        return (Math.Max(1, (int)Math.Round(width * s)), Math.Max(1, (int)Math.Round(height * s)));
    }
}
