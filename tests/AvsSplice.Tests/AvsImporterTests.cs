// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using AvsSplice.Core;
using AvsSplice.Core.Generation;
using AvsSplice.Core.Import;
using AvsSplice.Core.Model;

namespace AvsSplice.Tests;

public class AvsImporterTests
{
    private static MediaInfo FakeVideo(int w = 1920, int h = 1080, int fps = 30, double seconds = 60, bool audio = true) => new()
    {
        HasVideo = true,
        Width = w,
        Height = h,
        Fps = new Rational(fps, 1),
        DurationSeconds = seconds,
        HasAudio = audio,
        AudioRate = audio ? 48000 : 0,
        AudioChannels = audio ? 2 : 0,
    };

    private static MediaInfo FakeAudio(double seconds = 20, int rate = 44100) => new()
    {
        HasVideo = false,
        HasAudio = true,
        DurationSeconds = seconds,
        AudioRate = rate,
        AudioChannels = 2,
    };

    private static MediaInfo FakeImage(int w = 600, int h = 400, bool alpha = false) => new()
    {
        HasVideo = true,
        Width = w,
        Height = h,
        HasAlpha = alpha,
        HasAudio = false,
    };

    private static AvsImportOptions MockOptions(Dictionary<string, MediaInfo>? files = null) => new()
    {
        ProbeMedia = path =>
        {
            string name = Path.GetFileName(path);
            if (files != null && files.TryGetValue(name, out var info)) return info;
            string ext = Path.GetExtension(path).ToLowerInvariant();
            return ext switch
            {
                ".png" or ".jpg" or ".jpeg" => FakeImage(),
                ".wav" or ".m4a" or ".mp3" => FakeAudio(),
                _ => FakeVideo(seconds: 600),
            };
        },
    };

    [Fact]
    public void BasicSpliceAndDissolve_ProducesMainTrackAndTransitions()
    {
        string avs = """
            LoadPlugin("ffms2.dll")
            a = AudioDub(FFVideoSource("clipA.mp4"), FFAudioSource("clipA.mp4")).Trim(10, 109)
            b = AudioDub(FFVideoSource("clipB.mp4"), FFAudioSource("clipB.mp4")).Trim(20, 79)
            c = BlankClip(a, length=30, color=$FFFFFF)
            Dissolve(a, b, 5) ++ c
            FadeIn0(10)
            FadeOut0(15)
            """;

        var res = AvsImporter.ImportScript(avs, @"C:\work", MockOptions());
        var p = res.Project;

        Assert.Equal(SourceLoader.FFMS2, p.Settings.SourceLoader);
        Assert.Equal(1920, p.Settings.Width);
        Assert.Equal(1080, p.Settings.Height);
        Assert.Equal(new Rational(30, 1), p.Settings.Fps);
        Assert.Equal(2, p.Media.Count);
        Assert.Equal(3, p.Timeline.Main.Count);

        Assert.Equal(10, p.Timeline.Main[0].In);
        Assert.Equal(109, p.Timeline.Main[0].Out);
        Assert.Equal(TransitionKind.Dissolve, p.Timeline.Main[0].TransitionOut?.Kind);
        Assert.Equal(5, p.Timeline.Main[0].TransitionOut?.Frames);

        Assert.Equal(20, p.Timeline.Main[1].In);
        Assert.Equal(79, p.Timeline.Main[1].Out);
        Assert.Null(p.Timeline.Main[1].TransitionOut);

        Assert.True(p.Timeline.Main[2].IsBlank);
        Assert.Equal(0xFFFFFF, p.Timeline.Main[2].BlankColor);
        Assert.Equal(30, p.Timeline.Main[2].Length);

        Assert.Equal(10, p.Timeline.FadeInFrames);
        Assert.Equal(15, p.Timeline.FadeOutFrames);
        Assert.Equal(100 + 60 - 5 + 30, p.Timeline.LayoutMain().Length);
        Assert.Empty(ScriptGenerator.Generate(p).Errors);
    }

    [Fact]
    public void SplitModifySplice_LiftsOverlaysBoxesTextAndAudio()
    {
        string avs = """
            function overlayTime(clip c, clip i, int xx, int yy, int s, int e, float "op") {
              r1 = c.trim(0, s-1)
              r2 = c.trim(s, e)
              r3 = c.trim(e + 1, c.FrameCount)
              r2 = Overlay(r2, i, x=xx, y=yy, mode="blend", opacity=Default(op, 1.0))
              return r1 + r2 + r3
            }
            function mixTime(clip c, clip a, int s, int e) {
              r1 = c.trim(0, s-1)
              r2 = c.trim(s, e)
              r3 = c.trim(e + 1, c.FrameCount)
              aud = MixAudio(r2.killvideo(), a, 0.2, 1.0)
              return r1 ++ AudioDub(r2.killaudio(), aud) ++ r3
            }
            BlankClip(length=300, width=1920, height=1080, fps=30, color=$000000, audio_rate=48000, stereo=true)
            overlayTime(ImageSource("logo.png", fps=30), 20, 40, 30, 120)
            overlayTime(BlankClip(width=400, height=80, color=$112233), 100, 200, 50, 150, 0.7)
            mixTime(FFAudioSource("voice.m4a"), 60, 240)
            Subtitle("Hello\nWorld", x=120, y=210, first_frame=50, last_frame=150, size=72, text_color=$FF0000, lsp=0)
            """;

        var res = AvsImporter.ImportScript(avs, @"C:\work", MockOptions());
        var tl = res.Project.Timeline;

        Assert.Single(tl.Main);
        Assert.Equal(300, tl.LayoutMain().Length);

        Assert.Equal(2, tl.Overlays.Count);
        Assert.Equal(OverlayKind.Media, tl.Overlays[0].Kind);
        Assert.Equal(30, tl.Overlays[0].Start);
        Assert.Equal(91, tl.Overlays[0].Length);
        Assert.Equal(20, tl.Overlays[0].X);
        Assert.Equal(40, tl.Overlays[0].Y);
        Assert.Equal(0, tl.Overlays[0].Lane);

        Assert.Equal(OverlayKind.Box, tl.Overlays[1].Kind);
        Assert.Equal(50, tl.Overlays[1].Start);
        Assert.Equal(101, tl.Overlays[1].Length);
        Assert.Equal(400, tl.Overlays[1].Width);
        Assert.Equal(80, tl.Overlays[1].Height);
        Assert.Equal(0x112233, tl.Overlays[1].BoxColor);
        Assert.Equal(0.7, tl.Overlays[1].Opacity, 3);
        Assert.Equal(1, tl.Overlays[1].Lane); // overlapping in time -> higher lane preserves z-order

        Assert.Single(tl.Texts);
        Assert.Equal("Hello\nWorld", tl.Texts[0].Text);
        Assert.Equal(50, tl.Texts[0].Start);
        Assert.Equal(101, tl.Texts[0].Length);
        Assert.Equal(0xFF0000, tl.Texts[0].Color);

        Assert.Single(tl.Audio);
        Assert.Equal(60, tl.Audio[0].Start);
        Assert.Equal(0.2, tl.Audio[0].MainVolume, 3);
        Assert.Equal(1.0, tl.Audio[0].Volume, 3);

        Assert.Empty(ScriptGenerator.Generate(res.Project).Errors);
    }

    [Fact]
    public void BlurBoxAndPostCrop_RecognizesBlurOverlayAndShiftsCoordinates()
    {
        string avs = """
            function BlurBox(clip v, int x, int y, int w, int h) {
              sw = w / 8 * 2
              sh = h / 8 * 2
              o = v.BilinearResize(sw, sh, x, y, w, h).Blur(1).BilinearResize(w, h)
              Overlay(v, o, x, y)
            }
            AudioDub(FFVideoSource("choir.mp4"), FFAudioSource("choir.mp4"))
            Trim(100, 399)
            BlurBox(200, 500, 160, 80)
            Crop(0, 80, 1920, 800)
            """;

        var res = AvsImporter.ImportScript(avs, @"C:\work", MockOptions());
        var p = res.Project;

        Assert.Equal(1920, p.Settings.Width);
        Assert.Equal(800, p.Settings.Height);
        Assert.Single(p.Timeline.Main);
        Assert.Equal(new CropRect { Left = 0, Top = 80, Right = 0, Bottom = 200 }, p.Timeline.Main[0].Crop);

        Assert.Single(p.Timeline.Overlays);
        var ov = p.Timeline.Overlays[0];
        Assert.Equal(OverlayKind.Blur, ov.Kind);
        Assert.Equal(200, ov.X);
        Assert.Equal(420, ov.Y); // 500 - 80 from post-blur Crop!
        Assert.Equal(160, ov.Width);
        Assert.Equal(80, ov.Height);
        Assert.Equal(8, ov.BlurStrength);
        Assert.Empty(ScriptGenerator.Generate(p).Errors);
    }

    [Fact]
    public void ManualOpacityRampOverlay_CollapsesIntoSingleFadingOverlay()
    {
        string avs = """
            vid = AudioDub(FFVideoSource("game.avi"), FFAudioSource("game.wav")).Trim(0, 199)
            ol = FFVideoSource("speed.mp4")
            vid1 = vid.trim(0, 49)
            vid2 = vid.trim(50, 99)
            vid3 = vid.trim(100, vid.FrameCount)
            vid2mod = overlay(vid2.trim(0,-1), ol.trim(0,-1), mode="Add", opacity=0.1) ++ \
                      overlay(vid2.trim(1,-1), ol.trim(1,-1), mode="Add", opacity=0.3) ++ \
                      overlay(vid2.trim(2,vid2.FrameCount-3), ol.trim(2,ol.FrameCount-3), mode="Add", opacity=0.75) ++ \
                      overlay(vid2.trim(vid2.FrameCount-2,-1), ol.trim(ol.FrameCount-2,-1), mode="Add", opacity=0.3) ++ \
                      overlay(vid2.trim(vid2.FrameCount-1,-1), ol.trim(ol.FrameCount-1,-1), mode="Add", opacity=0.1)
            return vid1 ++ vid2mod ++ vid3
            """;

        var res = AvsImporter.ImportScript(avs, @"C:\work", MockOptions());
        var tl = res.Project.Timeline;

        Assert.Single(tl.Main);
        Assert.Single(tl.Overlays);
        var ov = tl.Overlays[0];
        Assert.Equal(OverlayKind.Media, ov.Kind);
        Assert.Equal(OverlayMode.Add, ov.Mode);
        Assert.Equal(50, ov.Start);
        Assert.Equal(50, ov.Length);
        Assert.Equal(0.75, ov.Opacity, 3);
        Assert.Equal(2, ov.FadeIn);
        Assert.Equal(2, ov.FadeOut);
    }

    [Fact]
    public void SpeedAndSeparateAudio_MapsAssumeFpsSpeedUpAndPreservesAudioSync()
    {
        var files = new Dictionary<string, MediaInfo>
        {
            ["crash.mp4"] = FakeVideo(1920, 1080, fps: 25, seconds: 60, audio: false),
            ["crash.m4a"] = FakeAudio(seconds: 60, rate: 44100),
        };
        string avs = """
            AudioDub(FFVideoSource("crash.mp4"), FFAudioSource("crash.m4a")).AssumeFPS(30).BilinearResize(1920, 1200)
            ShowFrameNumber()
            Trim(300, 370)
            """;

        var res = AvsImporter.ImportScript(avs, @"C:\work", MockOptions(files));
        var tl = res.Project.Timeline;

        Assert.Single(tl.Main);
        Assert.Equal(1.2, tl.Main[0].Speed, 3);
        Assert.Equal(360, tl.Main[0].In);
        Assert.Equal(444, tl.Main[0].Out);
        Assert.Equal(0.0, tl.Main[0].Volume);
        Assert.Single(tl.Audio);
        Assert.Equal(300, tl.Audio[0].In);
        Assert.Equal(370, tl.Audio[0].Out);
        Assert.Contains(res.Diagnostics, d => d.Message.Contains("ShowFrameNumber", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void AnimateOnOverlay_ExtractsLinearKeyframes()
    {
        string avs = """
            base = BlankClip(length=120, width=1920, height=1080, fps=30)
            logo = ImageSource("logo.png", fps=30)
            Animate(base, 10, 100, "Overlay", logo, 0, 50, logo, 600, 250)
            """;

        var res = AvsImporter.ImportScript(avs, @"C:\work", MockOptions());
        Assert.Single(res.Project.Timeline.Overlays);
        var ov = res.Project.Timeline.Overlays[0];
        Assert.True(ov.IsAnimated);
        Assert.Equal(2, ov.Keyframes.Count);
        Assert.Equal((10, 0, 50), (ov.Keyframes[0].Frame, ov.Keyframes[0].X, ov.Keyframes[0].Y));
        Assert.Equal((100, 600, 250), (ov.Keyframes[1].Frame, ov.Keyframes[1].X, ov.Keyframes[1].Y));
    }

    [Fact]
    public void ColorKeyMaskAndShowAlpha_MapsToOverlayColorKey()
    {
        string avs = """
            base = BlankClip(length=60, width=1920, height=1080, fps=30)
            fg = FFVideoSource("green.mp4").ConvertToRGB32()
            mask = ShowAlpha(ColorKeyMask(fg, $15FF0A, 90))
            Overlay(base, fg, x=100, y=50, mask=mask)
            """;

        var res = AvsImporter.ImportScript(avs, @"C:\work", MockOptions());
        var ov = Assert.Single(res.Project.Timeline.Overlays);
        Assert.Equal(OverlayMask.ColorKey, ov.Mask);
        Assert.Equal(0x15FF0A, ov.KeyColor);
        Assert.Equal(90, ov.KeyTolerance);
    }

    [Fact]
    public void UnavailableFfms2_RemapsToLsmashAndReportsItOnce()
    {
        string avs = """
            LoadPlugin("ffms2.dll")
            a = AudioDub(FFVideoSource("clipA.mp4"), FFAudioSource("clipA.mp4"))
            Trim(a, 0, 29)
            """;
        var options = MockOptions();
        options.Ffms2Available = false;
        options.LsmashAvailable = true;

        var res = AvsImporter.ImportScript(avs, @"C:\work", options);

        Assert.Equal(SourceLoader.LSMASHWorks, res.Project.Settings.SourceLoader);
        var diag = Assert.Single(res.Diagnostics, d => d.Severity == AvsImportSeverity.Info);
        Assert.Null(diag.Line);
        Assert.Equal("FFMS2 not used because not available, using L-SMASH Works instead.", diag.Message);
    }

    [Fact]
    public void UnavailableLsmash_RemapsToFfms2AndReportsItOnce()
    {
        string avs = """
            a = LWLibavVideoSource("clipA.mp4").Trim(0, 29)
            """;
        var options = MockOptions();
        options.Ffms2Available = true;
        options.LsmashAvailable = false;

        var res = AvsImporter.ImportScript(avs, @"C:\work", options);

        Assert.Equal(SourceLoader.FFMS2, res.Project.Settings.SourceLoader);
        var diag = Assert.Single(res.Diagnostics, d => d.Severity == AvsImportSeverity.Info);
        Assert.Null(diag.Line);
        Assert.Equal("L-SMASH Works not used because not available, using FFMS2 instead.", diag.Message);
        Assert.Empty(ScriptGenerator.Generate(res.Project).Errors);
    }

    [Fact]
    public void NoSourcePluginAvailable_KeepsScriptLoaderWithoutAvailabilityDiagnostic()
    {
        string avs = """
            a = FFVideoSource("clipA.mp4").Trim(0, 29)
            """;
        var options = MockOptions();
        options.Ffms2Available = false;
        options.LsmashAvailable = false;

        var res = AvsImporter.ImportScript(avs, @"C:\work", options);

        Assert.Equal(SourceLoader.FFMS2, res.Project.Settings.SourceLoader);
        Assert.DoesNotContain(res.Diagnostics, d => d.Message.Contains("not available", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void RoundTrip_GeneratedProjectScriptImportsCleanly()
    {
        var orig = new Project
        {
            Settings = new ProjectSettings { Width = 1280, Height = 720, Fps = Rational.Fps30, SourceLoader = SourceLoader.FFMS2 },
            Media =
            {
                new MediaItem { Id = "m1", Path = @"C:\work\a.mp4", Kind = MediaKind.Video, Info = FakeVideo(1280, 720, 30, 10) },
                new MediaItem { Id = "m2", Path = @"C:\work\pic.png", Kind = MediaKind.Image, Info = FakeImage(200, 100) },
            },
            Timeline = new Timeline
            {
                Main =
                {
                    new Segment { Id = "s1", MediaId = "m1", In = 10, Out = 109, TransitionOut = new Transition { Kind = TransitionKind.Dissolve, Frames = 5 } },
                    new Segment { Id = "s2", BlankColor = 0x224466, In = 0, Out = 59 },
                },
                Overlays =
                {
                    new OverlayItem { Id = "o1", Kind = OverlayKind.Box, Start = 20, Length = 40, X = 10, Y = 20, Width = 300, Height = 50, BoxColor = 0x000000, Opacity = 0.8 },
                },
                Texts =
                {
                    new TextItem { Id = "t1", Text = "Title", Start = 15, Length = 60, Size = 48, Color = 0xFFFFFF, Align = 5 },
                },
                FadeInFrames = 8,
                FadeOutFrames = 12,
            },
        };

        var generated = ScriptGenerator.Generate(orig);
        Assert.Empty(generated.Errors);

        var files = new Dictionary<string, MediaInfo>
        {
            ["a.mp4"] = FakeVideo(1280, 720, 30, 10),
            ["pic.png"] = FakeImage(200, 100),
        };
        var imported = AvsImporter.ImportScript(generated.Text, @"C:\work", MockOptions(files));
        var p = imported.Project;
        Assert.Equal(1280, p.Settings.Width);
        Assert.Equal(720, p.Settings.Height);
        Assert.Equal(8, p.Timeline.FadeInFrames);
        Assert.Equal(12, p.Timeline.FadeOutFrames);
        Assert.Equal(orig.Timeline.LayoutMain().Length, p.Timeline.LayoutMain().Length);
        Assert.Single(p.Timeline.Texts);
        Assert.Equal("Title", p.Timeline.Texts[0].Text);
        Assert.Empty(ScriptGenerator.Generate(p).Errors);
    }

    [Theory]
    [InlineData("volcontrol64fix.avs")]
    [InlineData("BeamNG - Caravans of fire.avs")]
    [InlineData("aoe2-guide.avs")]
    [InlineData("madt-setup-guide3.avs")]
    [InlineData("tripod.avs")]
    [InlineData("Grade 3, 4 & 6 Choir - 'Dandelions' edit.avs")]
    [InlineData("Grade 3, 4 & 6 Choir - 'Levitating' edit.avs")]
    [InlineData("Grade 5 Rock Band - 'Riptide' edit.avs")]
    [InlineData("colorbars.avs")]
    public void ExampleScripts_ImportAndGenerateWithoutErrors(string fileName)
    {
        string repoRoot = FindRepoRoot();
        string avsPath = Path.Combine(repoRoot, "examples", fileName);
        if (!File.Exists(avsPath)) return;

        string script = File.ReadAllText(avsPath);
        var res = AvsImporter.ImportScript(script, Path.GetDirectoryName(avsPath)!, MockOptions());
        var p = res.Project;

        Assert.True(p.Timeline.LayoutMain().Length > 0, $"{fileName} produced an empty timeline.");
        var gen = ScriptGenerator.Generate(p);
        Assert.Empty(gen.Errors);
    }

    [Fact]
    public void Volcontrol64Fix_PreservesStructureMediaOverlaysTextAndAudio()
    {
        string repoRoot = FindRepoRoot();
        string avsPath = Path.Combine(repoRoot, "examples", "volcontrol64fix.avs");
        if (!File.Exists(avsPath)) return;

        string script = File.ReadAllText(avsPath);
        var res = AvsImporter.ImportScript(script, Path.GetDirectoryName(avsPath)!, MockOptions());
        var p = res.Project;

        Assert.Equal(1920, p.Settings.Width);
        Assert.Equal(1200, p.Settings.Height);
        Assert.Equal(new Rational(30, 1), p.Settings.Fps);
        Assert.Equal(44100, p.Settings.AudioRate);
        Assert.Equal(3, p.Timeline.Main.Count); // part1, part2, part3
        Assert.All(p.Timeline.Main, s => Assert.True(s.IsGroup));
        Assert.Equal(TransitionKind.Dissolve, p.Timeline.Main[0].TransitionOut?.Kind);

        int totalTexts = p.AllTimelines().Sum(t => t.Texts.Count);
        int totalOverlays = p.AllTimelines().Sum(t => t.Overlays.Count);
        int totalAudio = p.AllTimelines().Sum(t => t.Audio.Count);

        Assert.True(p.Media.Count >= 30, $"Expected >= 30 media items, got {p.Media.Count}");
        Assert.True(totalTexts >= 12, $"Expected >= 12 text items, got {totalTexts}");
        Assert.True(totalOverlays >= 12, $"Expected >= 12 overlays, got {totalOverlays}");
        Assert.True(totalAudio >= 15, $"Expected >= 15 audio clips, got {totalAudio}");

        // Should warn about unsupported Rotate, Animate("resizeContent"), and ShowFrameNumber
        Assert.Contains(res.Diagnostics, d => d.Message.Contains("rotate", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(res.Diagnostics, d => d.Message.Contains("resizeContent", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(res.Diagnostics, d => d.Message.Contains("showframenumber", StringComparison.OrdinalIgnoreCase));

        // ProjectFile round-trip + script generation both succeed cleanly
        string json = ProjectFile.Serialize(p);
        var reloaded = ProjectFile.Deserialize(json);
        Assert.Empty(ScriptGenerator.Generate(reloaded).Errors);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AvsSplice.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? Directory.GetCurrentDirectory();
    }
}
