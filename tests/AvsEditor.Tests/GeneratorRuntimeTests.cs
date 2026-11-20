using AvsEditor.Avs;
using AvsEditor.Core.Generation;
using AvsEditor.Core.Media;
using AvsEditor.Core.Model;
using Xunit.Abstractions;

namespace AvsEditor.Tests;

/// <summary>
/// Generates scripts for the real sample media in vids/ (not committed) and evaluates them in
/// AviSynth+, checking that every source comes out in the project format. Tests return early
/// when the media or tools aren't present.
/// </summary>
public class GeneratorRuntimeTests(ITestOutputHelper output)
{
    private const string FfprobePath = @"C:\Users\Fuzz\bin\ffprobe.exe";
    private const string Ffms2Path = @"C:\Users\Fuzz\bin\ffms\x64\ffms2.dll";

    private static string? VidsDir
    {
        get
        {
            for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
                if (File.Exists(Path.Combine(d.FullName, "AvsEditor.slnx")))
                    return Directory.Exists(Path.Combine(d.FullName, "vids")) ? Path.Combine(d.FullName, "vids") : null;
            return null;
        }
    }

    private bool Available(string file, out string path)
    {
        path = VidsDir is { } v ? Path.Combine(v, file) : "";
        if (VidsDir == null || !File.Exists(path) || !File.Exists(FfprobePath) || !File.Exists(Ffms2Path))
        {
            output.WriteLine($"SKIPPED: {file} or tools not available");
            return false;
        }
        return true;
    }

    private static async Task<MediaItem> Import(Project p, string path)
    {
        var info = await new MediaProber(FfprobePath).ProbeAsync(path);
        var m = new MediaItem { Id = p.NewId("m"), Path = path, Info = info, Kind = MediaProber.GuessKind(path, info) };
        p.Media.Add(m);
        return m;
    }

    private void AssertProjectFormat(Clip clip, ProjectSettings s)
    {
        var vi = clip.Info;
        Assert.Equal(s.Width, vi.Width);
        Assert.Equal(s.Height, vi.Height);
        Assert.Equal(s.Fps.Num * vi.FpsDenominator, s.Fps.Den * vi.FpsNumerator);
        Assert.True(clip.IsYuv && clip.BitsPerComponent == 8, "expected 8-bit YUV");
        Assert.Equal(s.AudioRate, vi.AudioSamplesPerSecond);
        Assert.Equal(s.AudioChannels, vi.NChannels);
        Assert.True(clip.IsFloatAudio);
    }

    [Theory]
    [InlineData("essendon-simulated-kiosk.mp4", true)]
    [InlineData("noaudio-low-res-clip.mp4", false)]
    [InlineData("fraps1440p.avi", true)]
    [InlineData("noaudio.mkv", false)]
    [InlineData("variableFPS-withAud.mkv", true)]
    [InlineData("heart.png", false)]
    public async Task MediaPreview_IsNormalizedToProjectFormat(string file, bool hasAudio)
    {
        if (!Available(file, out string path)) return;
        var p = new Project();
        var m = await Import(p, path);
        Assert.Equal(hasAudio, m.Info!.HasAudio);

        var g = ScriptGenerator.GenerateMediaPreview(p, m, options: new GeneratorOptions { Ffms2Path = Ffms2Path });
        output.WriteLine(m.Info.ToString());
        output.WriteLine(g.Text);
        Assert.Empty(g.Errors);

        using var env = new ScriptEnvironment();
        using var clip = env.Eval(g.Text);
        AssertProjectFormat(clip, p.Settings);
        // Probe-based length estimate should be within a frame or two of FFMS2's real count.
        Assert.InRange(clip.Info.NumFrames, g.FrameCount - 3, g.FrameCount + 3);
        if (hasAudio)
        {
            // FFMS2 must apply the audio start delay (e.g. scrcpy audio starts 0.195 s late),
            // otherwise audio ends early and drifts against the video.
            double vsec = p.Settings.Fps.SecondsFor(clip.Info.NumFrames);
            double asec = clip.Info.NumAudioSamples / (double)clip.Info.AudioSamplesPerSecond;
            Assert.InRange(asec - vsec, -0.15, 0.15);
        }

        // Decode a frame mid-way to make sure the chain actually runs.
        var buf = new byte[clip.Info.Width * clip.Info.Height * 4];
        using var rgb = env.Invoke("ConvertToRGB32", clip, ("matrix", "Rec709"));
        rgb.CopyFrameBgra(clip.Info.NumFrames / 2, buf, clip.Info.Width * 4);
    }

    [Fact]
    public async Task Timeline_WithMixedSources_EvaluatesToExpectedLength()
    {
        if (!Available("essendon-simulated-kiosk.mp4", out string kiosk) ||
            !Available("noaudio-low-res-clip.mp4", out string small) ||
            !Available("heart.png", out string heart)) return;

        var p = new Project();
        var a = await Import(p, kiosk);
        var b = await Import(p, small);
        var c = await Import(p, heart);
        p.Timeline.Main.Add(new Segment { Id = "s1", MediaId = a.Id, In = 30, Out = 149,
            TransitionOut = new Transition { Kind = TransitionKind.Dissolve, Frames = 15 } });
        p.Timeline.Main.Add(new Segment { Id = "s2", MediaId = b.Id, In = 0, Out = 89,
            TransitionOut = new Transition { Kind = TransitionKind.FadeThroughColor, Frames = 10, Color = 0xFFFFFF } });
        p.Timeline.Main.Add(new Segment { Id = "s3", MediaId = c.Id, In = 0, Out = 44 });
        p.Timeline.Main.Add(new Segment { Id = "s4", MediaId = a.Id, In = 600, Out = 659, Fit = FitMode.Fill });
        p.Timeline.FadeInFrames = 10;
        p.Timeline.FadeOutFrames = 20;

        var g = ScriptGenerator.Generate(p, new GeneratorOptions { Ffms2Path = Ffms2Path });
        output.WriteLine(g.Text);
        Assert.Empty(g.Errors);
        Assert.Equal(120 + 90 - 15 + 45 + 60, g.FrameCount);

        using var env = new ScriptEnvironment();
        using var clip = env.Eval(g.Text);
        AssertProjectFormat(clip, p.Settings);
        Assert.Equal(g.FrameCount, clip.Info.NumFrames);
        Assert.Equal(p.Timeline.LayoutMain().Length, clip.Info.NumFrames);
        // Audio should cover the video exactly (++ / Dissolve keep them aligned).
        long expectedSamples = (long)Math.Round(clip.Info.NumFrames * p.Settings.AudioRate * p.Settings.Fps.Den / (double)p.Settings.Fps.Num);
        Assert.InRange(clip.Info.NumAudioSamples, expectedSamples - 2, expectedSamples + 2);

        var buf = new byte[clip.Info.Width * clip.Info.Height * 4];
        using var rgb = env.Invoke("ConvertToRGB32", clip, ("matrix", "Rec709"));
        foreach (int n in new[] { 0, 110, 200, 230, clip.Info.NumFrames - 1 })
            rgb.CopyFrameBgra(n, buf, clip.Info.Width * 4);
    }
}
