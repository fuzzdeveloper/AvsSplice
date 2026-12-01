using AvsSplice.Avs;
using AvsSplice.Core.Generation;
using AvsSplice.Core.Media;
using AvsSplice.Core.Model;
using Xunit.Abstractions;

namespace AvsSplice.Tests;

/// <summary>
/// Generates scripts for the real sample media in vids/ (not committed) and evaluates them in
/// AviSynth+, checking that every source comes out in the project format. Tests return early
/// when the media or tools aren't present.
/// </summary>
public class GeneratorRuntimeTests(ITestOutputHelper output)
{
    private const string FfprobePath = @"C:\Users\Fuzz\bin\ffprobe.exe";
    private static string? Ffms2Path => TestSourceTools.Discover().Ffms2Path;

    private static string? VidsDir
    {
        get
        {
            for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
                if (File.Exists(Path.Combine(d.FullName, "AvsSplice.slnx")))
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
    public async Task AudioOnlySourcePreview_CoversDecodedAudioWithoutUsingTheDurationEstimate()
    {
        if (!Available("mono.wav", out string path)) return;
        var p = new Project { Settings = new() { Fps = new(30000, 1001), AudioRate = 48000, AudioChannels = 1 } };
        var m = await Import(p, path);
        Assert.Equal(MediaKind.Audio, m.Kind);
        m.Info!.DurationSeconds = 0.1; // deliberately wrong container estimate
        var g = ScriptGenerator.GenerateMediaPreview(p, m, options: new() { Ffms2Path = Ffms2Path });
        Assert.Empty(g.Errors);

        using var env = new ScriptEnvironment();
        using var preview = env.Eval(g.Text);
        using var source = env.Eval($"FFAudioSource({AvsSyntax.Quote(path)}).ConvertAudioToFloat()");
        var vi = preview.Info;
        Assert.True(vi.HasVideo && vi.HasAudio && preview.IsFloatAudio);
        Assert.Equal(source.Info.NumAudioSamples, vi.NumAudioSamples);
        long denominator = vi.AudioSamplesPerSecond * p.Settings.Fps.Den;
        Assert.Equal((vi.NumAudioSamples * p.Settings.Fps.Num + denominator - 1) / denominator, vi.NumFrames);
        Assert.NotEqual(g.FrameCount, vi.NumFrames);
        var expected = new byte[128 * source.BytesPerAudioFrame];
        var actual = new byte[expected.Length];
        long start = vi.NumAudioSamples - 128;
        source.GetAudio(start, 128, expected);
        preview.GetAudio(start, 128, actual);
        Assert.Equal(expected, actual);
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
        Assert.Contains(g.Warnings, x => x.Text.Contains("differs in length"));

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

    // ---- M3: overlays (pictures and boxes over the main track) ----------------------

    /// <summary>Evaluates a script once and reads pixels from it as RGB32.</summary>
    private sealed class RgbClip : IDisposable
    {
        private readonly Clip _clip;
        private readonly byte[] _buf;
        public RgbClip(ScriptEnvironment env, string script)
        {
            using var src = env.Eval(script);
            _clip = env.Invoke("ConvertToRGB32", src);
            _buf = new byte[_clip.Info.Width * _clip.Info.Height * 4];
        }
        public int Width => _clip.Info.Width;
        public int Height => _clip.Info.Height;
        public int NumFrames => _clip.Info.NumFrames;
        public long NumAudioSamples => _clip.Info.NumAudioSamples;
        public (int R, int G, int B) At(int frame, int x, int y)
        {
            _clip.CopyFrameBgra(frame, _buf, Width * 4);
            int i = y * Width * 4 + x * 4;
            return (_buf[i + 2], _buf[i + 1], _buf[i]);
        }
        public void Dispose() => _clip.Dispose();
    }

    /// <summary>Colour distance, for "did this pixel change?" checks.</summary>
    private static int Dist((int R, int G, int B) a, (int R, int G, int B) b) =>
        Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);

    private static Project OverlayProject(int w = 320, int h = 240)
    {
        var p = new Project();
        p.Settings.Width = w;
        p.Settings.Height = h;
        p.Settings.BorderColor = 0x000000;
        return p;
    }

    [Fact]
    public void Overlay_Box_IsDrawnOnlyInItsRange()
    {
        var p = OverlayProject();
        var box = Core.Edits.AddBox(p, 10, 40, 100, 50, 0x00FF00);
        box.X = 20;
        box.Y = 20;
        var g = ScriptGenerator.Generate(p, new GeneratorOptions { Ffms2Path = Ffms2Path });
        output.WriteLine(g.Text);
        Assert.Empty(g.Errors);
        Assert.Equal(50, g.FrameCount);

        using var env = new ScriptEnvironment();
        using var rgb = new RgbClip(env, g.Text);
        Assert.Equal(50, rgb.NumFrames);
        var baseColor = rgb.At(0, 40, 40);
        Assert.Equal(baseColor, rgb.At(9, 40, 40));          // not started yet
        Assert.Equal(baseColor, rgb.At(20, 10, 10));         // left of / above the box
        Assert.Equal(baseColor, rgb.At(20, 130, 40));        // right of the box
        Assert.Equal(baseColor, rgb.At(20, 40, 80));         // below the box
        Assert.NotEqual(baseColor, rgb.At(20, 40, 40));      // inside the box
        Assert.NotEqual(baseColor, rgb.At(49, 40, 40));      // still there at the last frame
    }

    [Fact]
    public async Task Overlay_Image_WithAlphaMask_PunchesThrough()
    {
        if (!Available("heart-transparency.png", out string path)) return;
        var p = OverlayProject(320, 280);
        p.Settings.BorderColor = 0xFF0000;   // red base, so the opaque black overlay is visible
        var m = await Import(p, path);
        Assert.True(m.Info!.HasAlpha, "heart-transparency.png should report an alpha channel");
        var o = Core.Edits.AddOverlay(p, m, 10, 40);
        Assert.Equal(OverlayMask.Alpha, o.Mask);
        var g = ScriptGenerator.Generate(p, new GeneratorOptions { Ffms2Path = Ffms2Path });
        output.WriteLine(g.Text);
        Assert.Empty(g.Errors);

        using var env = new ScriptEnvironment();
        using var rgb = new RgbClip(env, g.Text);
        var baseColor = rgb.At(0, 124, 126);
        // The heart is white with alpha 0 in this image: the base shows through.
        Assert.Equal(baseColor, rgb.At(20, 124, 126));
        Assert.Equal(baseColor, rgb.At(20, 124, 200));
        // The surround is opaque black: it covers the base.
        Assert.NotEqual(baseColor, rgb.At(20, 5, 5));
        Assert.NotEqual(baseColor, rgb.At(20, 0, 0));
    }

    [Fact]
    public async Task Overlay_Image_WithLumaMask_KeepsTheBaseOutsideTheMask()
    {
        if (!Available("heart.png", out string path)) return;
        var p = OverlayProject(320, 280);
        var mask = await Import(p, path);
        var box = Core.Edits.AddBox(p, 10, 40, 248, 252, 0x00FF00);
        box.Mask = OverlayMask.MaskClip;
        box.MaskMediaId = mask.Id;
        var g = ScriptGenerator.Generate(p, new GeneratorOptions { Ffms2Path = Ffms2Path });
        output.WriteLine(g.Text);
        Assert.Empty(g.Errors);

        using var env = new ScriptEnvironment();
        using var rgb = new RgbClip(env, g.Text);
        var baseColor = rgb.At(0, 124, 126);
        Assert.NotEqual(baseColor, rgb.At(20, 124, 126));    // white heart = opaque
        Assert.NotEqual(baseColor, rgb.At(20, 124, 200));
        Assert.Equal(baseColor, rgb.At(20, 5, 5));           // black surround = transparent
        Assert.Equal(baseColor, rgb.At(20, 0, 0));
    }

    [Fact]
    public void Overlay_Fades_RampTheMask()
    {
        var p = OverlayProject();
        var box = Core.Edits.AddBox(p, 10, 40, 100, 50, 0x00FF00);
        box.FadeIn = 10;
        box.FadeOut = 10;
        var g = ScriptGenerator.Generate(p, new GeneratorOptions { Ffms2Path = Ffms2Path });
        output.WriteLine(g.Text);
        Assert.Empty(g.Errors);
        Assert.Equal(50, g.FrameCount);
        Assert.Contains("FadeIn0(10)", g.Text);
        Assert.Contains("FadeOut0(10)", g.Text);

        using var env = new ScriptEnvironment();
        using var rgb = new RgbClip(env, g.Text);
        var baseColor = rgb.At(0, 40, 40);
        Assert.Equal(baseColor, rgb.At(9, 40, 40));          // before the overlay
        int d0 = Dist(baseColor, rgb.At(10, 40, 40));        // first faded frame
        int dMid = Dist(baseColor, rgb.At(30, 40, 40));      // fully opaque
        int dEnd = Dist(baseColor, rgb.At(49, 40, 40));      // last faded frame
        int dIn = Dist(baseColor, rgb.At(19, 40, 40));       // end of the fade-in
        output.WriteLine($"distances: first={d0} fadein-end={dIn} mid={dMid} last={dEnd}");
        Assert.True(dMid > 0, "the overlay should be visible in the middle");
        Assert.True(d0 < dMid, "the first frame should be mostly transparent");
        Assert.True(dEnd < dMid, "the last frame should be mostly transparent");
        Assert.True(dIn > dMid * 0.8, "the fade-in should be (nearly) complete at its end");
    }

    [Fact]
    public async Task Overlay_KeepsLengthAndAudio()
    {
        if (!Available("essendon-simulated-kiosk.mp4", out string kiosk)) return;
        var p = new Project();
        var m = await Import(p, kiosk);
        Core.Edits.AddSegment(p, m, 0, 59);
        var opts = new GeneratorOptions { Ffms2Path = Ffms2Path };
        var plain = ScriptGenerator.Generate(
            new Project { Settings = p.Settings, Media = p.Media, Timeline = new Timeline { Main = p.Timeline.Main } }, opts);
        var box = Core.Edits.AddBox(p, 10, 20, 100, 50, 0x00FF00);
        box.Opacity = 0.5;
        var g = ScriptGenerator.Generate(p, opts);
        output.WriteLine(g.Text);
        Assert.Empty(g.Errors);
        Assert.Equal(plain.FrameCount, g.FrameCount);

        using var env = new ScriptEnvironment();
        using var a = new RgbClip(env, plain.Text);
        using var b = new RgbClip(env, g.Text);
        Assert.Equal(a.NumFrames, b.NumFrames);
        Assert.Equal(a.NumAudioSamples, b.NumAudioSamples);
        Assert.NotEqual(a.At(20, 40, 40), b.At(20, 40, 40));  // the box is there
        Assert.Equal(a.At(0, 40, 40), b.At(0, 40, 40));       // ...but only in its range
    }

    [Fact]
    public void Overlay_LanesStackAndTextStaysOnTop()
    {
        var p = OverlayProject();
        var under = Core.Edits.AddBox(p, 0, 40, 320, 240, 0x00FF00, lane: 0);
        var over = Core.Edits.AddBox(p, 0, 40, 320, 240, 0xFF0000, lane: 1);
        var g = ScriptGenerator.Generate(p, new GeneratorOptions { Ffms2Path = Ffms2Path });
        output.WriteLine(g.Text);
        Assert.Empty(g.Errors);
        Assert.Equal(0, under.Lane);
        Assert.Equal(1, over.Lane);

        var opts = new GeneratorOptions { Ffms2Path = Ffms2Path };
        var pGreen = OverlayProject();
        Core.Edits.AddBox(pGreen, 0, 40, 320, 240, 0x00FF00);
        var pRed = OverlayProject();
        Core.Edits.AddBox(pRed, 0, 40, 320, 240, 0xFF0000);

        using var env = new ScriptEnvironment();
        using var rgb = new RgbClip(env, g.Text);
        using var green = new RgbClip(env, ScriptGenerator.Generate(pGreen, opts).Text);
        using var red = new RgbClip(env, ScriptGenerator.Generate(pRed, opts).Text);
        var top = rgb.At(20, 40, 40);
        Assert.Equal(red.At(20, 40, 40), top);         // lane 1 (red) is drawn last, so it wins
        Assert.NotEqual(green.At(20, 40, 40), top);

        // Text is drawn after the overlays, so an opaque box cannot hide it.
        Core.Edits.AddText(p, 10, 30, "ON TOP");
        var withText = ScriptGenerator.Generate(p, opts);
        using var rgb2 = new RgbClip(env, withText.Text);
        int changed = 0;
        for (int y = 0; y < rgb.Height; y += 4)
            for (int x = 0; x < rgb.Width; x += 4)
                if (Dist(rgb.At(20, x, y), rgb2.At(20, x, y)) > 0) changed++;
        Assert.True(changed > 0, "text should be visible above the overlay boxes");
    }

    [Fact]
    public async Task Overlay_PastTheEndOfTheMedia_HoldsTheLastFrame()
    {
        if (!Available("essendon-simulated-kiosk.mp4", out string kiosk) ||
            !Available("noaudio-low-res-clip.mp4", out string small)) return;
        var p = new Project();
        p.Settings.Width = 640;
        p.Settings.Height = 360;
        var main = await Import(p, kiosk);
        var over = await Import(p, small);
        Core.Edits.AddSegment(p, main, 0, 249);
        var o = Core.Edits.AddOverlay(p, over, 200, 100);
        // Set directly: the inspector clamps this (so the length shrinks), but projects made
        // before that rule – or edited by hand – can still over-run the file. The generator
        // must keep working then, holding the last frame.
        o.In = 150;                                     // only ~31 frames left in the file
        var opts = new GeneratorOptions { Ffms2Path = Ffms2Path };
        var g = ScriptGenerator.Generate(p, opts);
        output.WriteLine(g.Text);
        Assert.Empty(g.Errors);
        Assert.Equal(250, g.FrameCount);
        Assert.Contains(g.Warnings, w => w.Text.Contains("last frame is held"));
        Assert.Contains(".Loop(-1", g.Text);

        var plain = new Project { Settings = p.Settings, Media = p.Media, Timeline = new Timeline { Main = p.Timeline.Main } };
        using var env = new ScriptEnvironment();
        using var withOverlay = new RgbClip(env, g.Text);
        using var withoutOverlay = new RgbClip(env, ScriptGenerator.Generate(plain, opts).Text);
        Assert.Equal(250, withOverlay.NumFrames);
        Assert.Equal(withoutOverlay.NumFrames, withOverlay.NumFrames);
        Assert.NotEqual(withoutOverlay.At(249, 320, 180), withOverlay.At(249, 320, 180));  // still covered
    }

    [Fact]
    public async Task Overlay_VideoIn_StartsAtTheSourceFrameWithoutMovingTheOverlay()
    {
        if (!Available("essendon-simulated-kiosk.mp4", out string kiosk) ||
            !Available("noaudio-low-res-clip.mp4", out string small)) return;
        var p = new Project();
        p.Settings.Width = 640;
        p.Settings.Height = 360;
        var main = await Import(p, kiosk);
        var over = await Import(p, small);
        Core.Edits.AddSegment(p, main, 0, 249);
        var o = Core.Edits.AddOverlay(p, over, 50, 20);
        Assert.True(Core.Edits.SetOverlayIn(p, o, 100));
        Assert.Equal((100, 20), (o.In, o.Length)); // the source moved, the length did not

        var opts = new GeneratorOptions { Ffms2Path = Ffms2Path };
        var g = ScriptGenerator.Generate(p, opts);
        output.WriteLine(g.Text);
        Assert.Empty(g.Errors);
        Assert.Contains(".Trim(100, length=20)", g.Text);
        Assert.DoesNotContain(".Loop(-1", g.Text);
        Assert.DoesNotContain(g.Warnings, w => w.Text.Contains("last frame is held"));

        var plain = new Project { Settings = p.Settings, Media = p.Media, Timeline = new Timeline { Main = p.Timeline.Main } };
        using var env = new ScriptEnvironment();
        using var withOverlay = new RgbClip(env, g.Text);
        using var withoutOverlay = new RgbClip(env, ScriptGenerator.Generate(plain, opts).Text);
        // The in point changes which source frame is shown, not where the overlay sits.
        Assert.Equal(withoutOverlay.At(49, 320, 300), withOverlay.At(49, 320, 300));
        Assert.NotEqual(withoutOverlay.At(50, 320, 300), withOverlay.At(50, 320, 300));
        Assert.NotEqual(withoutOverlay.At(69, 320, 300), withOverlay.At(69, 320, 300));
        Assert.Equal(withoutOverlay.At(70, 320, 300), withOverlay.At(70, 320, 300));
    }

    [Fact]
    public void Overlay_OddSize_WorksOnYv12()
    {
        var p = OverlayProject();
        Core.Edits.AddBox(p, 10, 20, 33, 33, 0x00FF00);
        var g = ScriptGenerator.Generate(p, new GeneratorOptions { Ffms2Path = Ffms2Path });
        output.WriteLine(g.Text);
        Assert.Empty(g.Errors);
        Assert.Contains("use444=true", g.Text);

        using var env = new ScriptEnvironment();
        using var rgb = new RgbClip(env, g.Text);
        Assert.Equal(30, rgb.NumFrames);
        var baseColor = rgb.At(0, 20, 20);
        Assert.NotEqual(baseColor, rgb.At(20, 20, 20));
        Assert.Equal(baseColor, rgb.At(20, 50, 20));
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

    // ---- M3c: speed, loops, crop, blur boxes ------------------------------------------

    [Fact]
    public async Task Speed_Loop_Crop_LengthsMatchTheModel_AndStayInProjectFormat()
    {
        if (!Available("essendon-simulated-kiosk.mp4", out string kiosk) ||
            !Available("variableFPS-withAud.mkv", out string vfr)) return;
        var p = new Project();
        var a = await Import(p, kiosk);
        var b = await Import(p, vfr);
        var s1 = Core.Edits.AddSegment(p, a, 30, 129);
        s1.Speed = 1.5;                                                  // 100 -> 67 frames
        s1.TransitionOut = new Transition { Kind = TransitionKind.Dissolve, Frames = 10 };
        var s2 = Core.Edits.AddSegment(p, a, 200, 200);
        s2.Loops = 45;                                                   // freeze frame
        s2.Volume = 0;
        var s3 = Core.Edits.AddSegment(p, b, 0, 59);
        s3.Speed = 0.5;                                                  // slow motion: 120 frames
        s3.Crop = new CropRect { Left = 100, Top = 50, Right = 60, Bottom = 10 };
        var s4 = Core.Edits.AddSegment(p, a, 300, 339);
        s4.Speed = 0.75;
        s4.Loops = 2;

        var g = ScriptGenerator.Generate(p, new GeneratorOptions { Ffms2Path = Ffms2Path });
        output.WriteLine(g.Text);
        Assert.Empty(g.Errors);
        Assert.Equal(67 - 10 + 45 + 120 + 2 * 53, g.FrameCount);
        Assert.Equal(p.Timeline.LayoutMain().Length, g.FrameCount);

        using var env = new ScriptEnvironment();
        using var clip = env.Eval(g.Text);
        AssertProjectFormat(clip, p.Settings);
        Assert.Equal(g.FrameCount, clip.Info.NumFrames);
        long expectedSamples = (long)Math.Round(clip.Info.NumFrames * 48000.0 / 30);
        Assert.InRange(clip.Info.NumAudioSamples, expectedSamples - 2, expectedSamples + 2);
        // The freeze frame is silent, the sped-up and slowed-down parts still have sound.
        Assert.Equal(0, Rms(ReadAudio(clip, (67 - 10 + 10) * 1600, 1600 * 30)));
        Assert.True(Rms(ReadAudio(clip, 20 * 1600, 4800)) > 0.0005, "sped-up audio should be audible");
        var buf = new byte[clip.Info.Width * clip.Info.Height * 4];
        using var rgb = env.Invoke("ConvertToRGB32", clip, ("matrix", "Rec709"));
        foreach (int n in new[] { 0, 60, 100, 150, 250, clip.Info.NumFrames - 1 })
            rgb.CopyFrameBgra(n, buf, clip.Info.Width * 4);
    }

    [Fact]
    public async Task Speed_ShowsEveryOtherSourceFrameAtDoubleSpeed()
    {
        if (!Available("noaudio-low-res-clip.mp4", out string small)) return;
        var p = new Project();
        p.Settings.Width = 640;
        p.Settings.Height = 424;
        var m = await Import(p, small);
        var opts = new GeneratorOptions { Ffms2Path = Ffms2Path };
        Core.Edits.AddSegment(p, m, 0, 99);
        using var env = new ScriptEnvironment();
        using var normal = new RgbClip(env, ScriptGenerator.Generate(p, opts).Text);
        p.Timeline.Main[0].Speed = 2;
        var g = ScriptGenerator.Generate(p, opts);
        output.WriteLine(g.Text);
        using var fast = new RgbClip(env, g.Text);
        Assert.Equal(50, fast.NumFrames);
        foreach (int k in new[] { 0, 7, 20, 49 })
            for (int y = 50; y < 400; y += 70)
                Assert.Equal(normal.At(2 * k, 320, y), fast.At(k, 320, y));
    }

    [Fact]
    public async Task Loop_OfOneFrame_IsAFreezeFrame()
    {
        if (!Available("essendon-simulated-kiosk.mp4", out string kiosk)) return;
        var p = new Project();
        p.Settings.Width = 640;
        p.Settings.Height = 360;
        var m = await Import(p, kiosk);
        Core.Edits.AddSegment(p, m, 0, 29);
        var freeze = Core.Edits.AddSegment(p, m, 30, 30);
        freeze.Loops = 20;
        Core.Edits.AddSegment(p, m, 31, 60);
        var g = ScriptGenerator.Generate(p, new GeneratorOptions { Ffms2Path = Ffms2Path });
        output.WriteLine(g.Text);
        Assert.Equal(80, g.FrameCount);
        using var env = new ScriptEnvironment();
        using var rgb = new RgbClip(env, g.Text);
        Assert.Equal(80, rgb.NumFrames);
        foreach (int f in new[] { 31, 40, 49 })
            for (int y = 20; y < 360; y += 60)
                Assert.Equal(rgb.At(30, 300, y), rgb.At(f, 300, y));
    }

    [Fact]
    public async Task Crop_RemovesTheEdgesBeforeFitting()
    {
        if (!Available("heart.png", out string heart)) return;
        // heart.png is a white heart on black; crop the left half away and stretch the rest.
        var p = OverlayProject(248, 252);
        var m = await Import(p, heart);
        var s = Core.Edits.AddSegment(p, m, 0, 9);
        s.Fit = FitMode.Stretch;
        var opts = new GeneratorOptions { Ffms2Path = Ffms2Path };
        using var env = new ScriptEnvironment();
        using var full = new RgbClip(env, ScriptGenerator.Generate(p, opts).Text);
        s.Crop = new CropRect { Left = 124 };
        var g = ScriptGenerator.Generate(p, opts);
        output.WriteLine(g.Text);
        Assert.Empty(g.Errors);
        using var cropped = new RgbClip(env, g.Text);
        Assert.Equal((248, 252), (cropped.Width, cropped.Height));
        // Cropped column 0 = original column 124 (the middle of the heart, white at mid-height).
        Assert.True(Dist(full.At(0, 124, 126), cropped.At(0, 1, 126)) < 40);
        Assert.True(Dist(full.At(0, 2, 126), cropped.At(0, 1, 126)) > 200);
    }

    [Fact]
    public void Blur_ChangesOnlyItsRegionAndFrames_AndTextStaysSharp()
    {
        // A base with detail: a box of stripes made from several small boxes.
        var p = OverlayProject();
        for (int i = 0; i < 8; i++)
            Core.Edits.AddBox(p, 0, 40, 4, 240, 0xFFFFFF, lane: 0).X = 100 + i * 8;
        var opts = new GeneratorOptions { Ffms2Path = Ffms2Path };
        using var env = new ScriptEnvironment();
        using var sharp = new RgbClip(env, ScriptGenerator.Generate(p, opts).Text);
        var blur = Core.Edits.AddBlur(p, 10, 20, 61, 51, x: 91, y: 31, lane: 1);   // odd size and position on YV12
        var g = ScriptGenerator.Generate(p, opts);
        output.WriteLine(g.Text);
        Assert.Empty(g.Errors);
        using var blurred = new RgbClip(env, g.Text);
        Assert.Equal(40, blurred.NumFrames);
        Assert.Equal(sharp.At(9, 102, 50), blurred.At(9, 102, 50));        // before the blur
        Assert.Equal(sharp.At(30, 102, 50), blurred.At(30, 102, 50));      // after it
        Assert.Equal(sharp.At(20, 102, 150), blurred.At(20, 102, 150));    // below the region
        Assert.Equal(sharp.At(20, 180, 50), blurred.At(20, 180, 50));      // right of it
        int changed = 0;
        for (int x = 96; x < 148; x++) if (Dist(sharp.At(20, x, 50), blurred.At(20, x, 50)) > 30) changed++;
        output.WriteLine($"changed columns: {changed}");
        Assert.True(changed > 20, "stripes inside the region should be smeared");

        // Text is drawn after overlays, so a blur in a higher lane still leaves it sharp.
        Core.Edits.AddText(p, 0, 40, "SHARP").Size = 30;
        var withText = ScriptGenerator.Generate(p, opts);
        var noBlur = new Project { Settings = p.Settings, Media = p.Media,
            Timeline = new Timeline { Overlays = p.Timeline.Overlays.Where(o => o.Kind != OverlayKind.Blur).ToList(), Texts = p.Timeline.Texts } };
        using var a = new RgbClip(env, withText.Text);
        using var b = new RgbClip(env, ScriptGenerator.Generate(noBlur, opts).Text);
        int textDiff = 0;
        for (int y = 200; y < 240; y += 2)
            for (int x = 100; x < 220; x += 2)
                if (Dist(a.At(20, x, y), b.At(20, x, y)) > 0) textDiff++;
        Assert.Equal(0, textDiff);
    }
}
