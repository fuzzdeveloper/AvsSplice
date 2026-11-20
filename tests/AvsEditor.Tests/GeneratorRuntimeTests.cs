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

    // ---- M2: audio tracks, replacement audio, text ----------------------------------

    private static float[] ReadAudio(Clip clip, long start, int count)
    {
        var bytes = new byte[count * clip.BytesPerAudioFrame];
        clip.GetAudio(start, count, bytes);
        return System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(bytes).ToArray();
    }

    private static double Rms(float[] s) => Math.Sqrt(s.Select(x => (double)x * x).DefaultIfEmpty(0).Average());

    [Fact]
    public async Task AudioClip_ReplacesMainAudioInItsRange_AndMixesElsewhere()
    {
        if (!Available("essendon-simulated-kiosk.mp4", out string kiosk) || !Available("mono.wav", out string mono)) return;
        var p = new Project();
        var a = await Import(p, kiosk);
        var w = await Import(p, mono);
        Assert.Equal(MediaKind.Audio, w.Kind);
        Core.Edits.AddSegment(p, a, 30, 329);                 // 300 frames = 10 s
        var clip = Core.Edits.AddAudio(p, w, 60, 90);         // 3 s of narration from 2 s
        clip.MainVolume = 0;                                   // replace main audio while it plays

        var g = ScriptGenerator.Generate(p, new GeneratorOptions { Ffms2Path = Ffms2Path });
        output.WriteLine(g.Text);
        Assert.Empty(g.Errors);
        Assert.Equal(300, g.FrameCount);

        using var env = new ScriptEnvironment();
        using var outClip = env.Eval(g.Text);
        AssertProjectFormat(outClip, p.Settings);
        Assert.Equal(300, outClip.Info.NumFrames);
        long expected = 10L * 48000;
        Assert.InRange(outClip.Info.NumAudioSamples, expected - 2, expected + 2);

        using var src = env.Eval($"FFAudioSource({AvsSyntax.Quote(mono)}).ConvertAudioToFloat()");
        // Inside the clip: output = narration on both channels (main audio fully replaced).
        var got = ReadAudio(outClip, 2 * 48000 + 4800, 2000);
        var want = ReadAudio(src, 4800, 2000);
        Assert.True(Rms(want) > 0.001, "mono.wav should not be silent here");
        for (int i = 0; i < 2000; i++)
        {
            Assert.Equal(want[i], got[2 * i], 4);
            Assert.Equal(want[i], got[2 * i + 1], 4);
        }
        // Before the clip the kiosk audio is untouched.
        using var kioskOnly = env.Eval(ScriptGenerator.Generate(new Project { Media = p.Media, Timeline = new Timeline { Main = p.Timeline.Main } },
            new GeneratorOptions { Ffms2Path = Ffms2Path }).Text);
        Assert.Equal(ReadAudio(kioskOnly, 24000, 1000), ReadAudio(outClip, 24000, 1000));
    }

    [Fact]
    public async Task ReplacementAudio_StaysAlignedBySourceTime()
    {
        if (!Available("essendon-simulated-kiosk.mp4", out string kiosk) || !Available("mono.wav", out string mono)) return;
        var p = new Project();
        var a = await Import(p, kiosk);
        var w = await Import(p, mono);
        a.AudioReplacementId = w.Id;
        Core.Edits.AddSegment(p, a, 30, 89).Volume = 0.5;      // starts 1 s into the source

        var g = ScriptGenerator.Generate(p, new GeneratorOptions { Ffms2Path = Ffms2Path });
        output.WriteLine(g.Text);
        Assert.Empty(g.Errors);
        Assert.Contains(g.Warnings, x => x.Contains("differs in length"));

        using var env = new ScriptEnvironment();
        using var outClip = env.Eval(g.Text);
        using var src = env.Eval($"FFAudioSource({AvsSyntax.Quote(mono)}).ConvertAudioToFloat()");
        var got = ReadAudio(outClip, 1000, 1000);
        var want = ReadAudio(src, 48000 + 1000, 1000);
        for (int i = 0; i < 1000; i++) Assert.Equal(want[i] * 0.5f, got[2 * i], 4);
    }

    [Fact]
    public async Task Text_IsDrawnOnlyInItsRange_WithFades()
    {
        if (!Available("noaudio-low-res-clip.mp4", out string small)) return;
        var p = new Project();
        p.Settings.Width = 640;
        p.Settings.Height = 360;
        var m = await Import(p, small);
        Core.Edits.AddSegment(p, m, 0, 59);
        var t = Core.Edits.AddText(p, 10, 31, "Hello \"World\"\nsecond line é");
        t.FadeIn = 5;
        t.FadeOut = 5;
        t.Size = 48;
        t.Align = 5;
        t.Y = 180;
        var plain = ScriptGenerator.Generate(new Project { Settings = p.Settings, Media = p.Media, Timeline = new Timeline { Main = p.Timeline.Main } },
            new GeneratorOptions { Ffms2Path = Ffms2Path });
        var g = ScriptGenerator.Generate(p, new GeneratorOptions { Ffms2Path = Ffms2Path });
        output.WriteLine(g.Text);
        Assert.Empty(g.Errors);
        Assert.Contains("Chr(34)", g.Text);
        Assert.Contains("utf8=true", g.Text);

        using var env = new ScriptEnvironment();
        using var a = env.Eval(plain.Text);
        using var b = env.Eval(g.Text);
        using var ra = env.Invoke("ConvertToRGB32", a, ("matrix", "Rec601"));
        using var rb = env.Invoke("ConvertToRGB32", b, ("matrix", "Rec601"));
        double Diff(int n)
        {
            var x = new byte[640 * 360 * 4];
            var y = new byte[640 * 360 * 4];
            ra.CopyFrameBgra(n, x, 640 * 4);
            rb.CopyFrameBgra(n, y, 640 * 4);
            long sum = 0;
            for (int i = 0; i < x.Length; i++) sum += Math.Abs(x[i] - y[i]);
            return sum / (double)x.Length;
        }
        double full = Diff(25);
        output.WriteLine($"diff: 9={Diff(9)} 10={Diff(10)} 12={Diff(12)} 25={full} 38={Diff(38)} 40={Diff(40)} 41={Diff(41)}");
        Assert.Equal(0, Diff(9));
        Assert.Equal(0, Diff(41));
        Assert.True(full > 1, "text should be visible mid-range");
        Assert.InRange(Diff(10), 0.01, full * 0.5);           // first fade-in frame is faint
        Assert.InRange(Diff(40), 0.01, full * 0.5);           // last frame is fading out
        Assert.Equal(full, Diff(20), 1);
    }

    [Fact]
    public async Task EmptyMainTrack_WithTextAndAudio_UsesBlankBase()
    {
        if (!Available("mono.wav", out string mono)) return;
        var p = new Project();
        var w = await Import(p, mono);
        Core.Edits.AddAudio(p, w, 0, 60);
        Core.Edits.AddText(p, 30, 60, "Title");
        var g = ScriptGenerator.Generate(p, new GeneratorOptions { Ffms2Path = Ffms2Path });
        output.WriteLine(g.Text);
        Assert.Empty(g.Errors);
        Assert.Equal(90, g.FrameCount);
        using var env = new ScriptEnvironment();
        using var clip = env.Eval(g.Text);
        AssertProjectFormat(clip, p.Settings);
        Assert.Equal(90, clip.Info.NumFrames);
        Assert.True(Rms(ReadAudio(clip, 24000, 4800)) > 0.001);
        Assert.Equal(0, Rms(ReadAudio(clip, 60 * 1600 + 100, 1000)));
    }
}
