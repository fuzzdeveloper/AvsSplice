// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using AvsSplice.Core;
using AvsSplice.Core.Generation;
using AvsSplice.Core.Media;
using AvsSplice.Core.Model;

namespace AvsSplice.Tests;

public class CoreModelTests
{
    [Theory]
    [InlineData("30000/1001", 30000, 1001)]
    [InlineData("30", 30, 1)]
    [InlineData("29.97", 30000, 1001)]
    [InlineData("1497/50", 1497, 50)]
    [InlineData("60/2", 30, 1)]
    public void Rational_Parses(string s, long num, long den)
    {
        Assert.True(Rational.TryParse(s, out var r));
        Assert.Equal(new Rational(num, den), r);
    }

    [Theory]
    [InlineData(true, 30, "VFR")]
    [InlineData(true, 0, "VFR")]
    [InlineData(false, 30, "30 fps")]
    [InlineData(false, 0, null)]
    public void MediaInfo_FrameRateLabel(bool variable, int fps, string? label)
    {
        var info = new MediaInfo
        {
            HasVideo = true, Width = 1920, Height = 1200, PixelFormat = "yuv420p",
            IsVariableFrameRate = variable, Fps = fps > 0 ? new Rational(fps, 1) : default,
            HasAudio = true, AudioRate = 48000, AudioChannels = 2,
        };
        Assert.Equal("1920x1200, yuv420p, " + (label == null ? "" : label + ", ") + "48000 Hz 2ch", info.ToString());
    }

    [Fact]
    public void Layout_AccountsForDissolveOverlap()
    {
        var tl = new Timeline
        {
            Main =
            {
                new Segment { Id = "s1", In = 0, Out = 99, TransitionOut = new Transition { Kind = TransitionKind.Dissolve, Frames = 10 } },
                new Segment { Id = "s2", In = 0, Out = 49, TransitionOut = new Transition { Kind = TransitionKind.FadeOutFadeIn, Frames = 5 } },
                new Segment { Id = "s3", In = 10, Out = 19 },
            },
        };
        var (starts, length) = tl.LayoutMain();
        Assert.Equal([0, 90, 140], starts);
        Assert.Equal(150, length);
    }

    [Fact]
    public void ProjectFile_RoundTripsWithRelativePaths()
    {
        string dir = Path.Combine(Path.GetTempPath(), "avsed-proj-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string projPath = Path.Combine(dir, "test.avsproj");
            var p = new Project();
            p.Settings.Fps = new Rational(30000, 1001);
            p.Media.Add(new MediaItem { Id = "m1", Path = Path.Combine(dir, "clips", "a.mp4"), Kind = MediaKind.Video,
                Info = new MediaInfo { HasVideo = true, Width = 640, Height = 480, Fps = new Rational(25, 1) } });
            p.Timeline.Main.Add(new Segment { Id = "s1", MediaId = "m1", In = 5, Out = 50,
                TransitionOut = new Transition { Kind = TransitionKind.Dissolve, Frames = 12 } });

            ProjectFile.Save(p, projPath);
            string json = File.ReadAllText(projPath);
            Assert.Contains(@"clips\\a.mp4", json);
            Assert.DoesNotContain(dir.Replace(@"\", @"\\"), json);
            Assert.Contains("\"30000/1001\"", json);
            Assert.Contains("\"dissolve\"", json);

            var q = ProjectFile.Load(projPath);
            Assert.Equal(Path.Combine(dir, "clips", "a.mp4"), q.Media[0].Path);
            Assert.Equal(new Rational(30000, 1001), q.Settings.Fps);
            Assert.Equal(TransitionKind.Dissolve, q.Timeline.Main[0].TransitionOut!.Kind);
            Assert.Equal(46, q.Timeline.Main[0].Length);
            // In-memory paths stay absolute after saving.
            Assert.Equal(Path.Combine(dir, "clips", "a.mp4"), p.Media[0].Path);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void ProjectFile_RoundTripsOverlays()
    {
        string dir = Path.Combine(Path.GetTempPath(), "avsed-proj-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string projPath = Path.Combine(dir, "overlays.avsproj");
            var p = new Project();
            p.Media.Add(new MediaItem { Id = "m1", Path = Path.Combine(dir, "a.png"), Kind = MediaKind.Image });
            p.Media.Add(new MediaItem { Id = "m2", Path = Path.Combine(dir, "mask.png"), Kind = MediaKind.Image });
            p.Timeline.Overlays.Add(new OverlayItem
            {
                Id = "o1", Kind = OverlayKind.Media, MediaId = "m1", In = 7, Start = 12, Length = 40, Lane = 2,
                X = -30, Y = 25, Width = 200, Height = 120, Opacity = 0.35, FadeIn = 6, FadeOut = 9,
                Mode = OverlayMode.Multiply, Mask = OverlayMask.MaskClip, MaskMediaId = "m2", Label = "logo",
            });
            p.Timeline.Overlays.Add(new OverlayItem
            {
                Id = "o2", Kind = OverlayKind.Box, Start = 0, Length = 15, Width = 300, Height = 80,
                BoxColor = 0x112233, Mask = OverlayMask.ColorKey, KeyColor = 0x00FF00, KeyTolerance = 42,
            });

            ProjectFile.Save(p, projPath);
            var q = ProjectFile.Load(projPath);
            Assert.Equal(2, q.Timeline.Overlays.Count);
            var a = q.Timeline.Overlays[0];
            Assert.Equal("m1", a.MediaId);
            Assert.Equal(7, a.In);
            Assert.Equal(12, a.Start);
            Assert.Equal(40, a.Length);
            Assert.Equal(2, a.Lane);
            Assert.Equal(-30, a.X);
            Assert.Equal(25, a.Y);
            Assert.Equal(200, a.Width);
            Assert.Equal(120, a.Height);
            Assert.Equal(0.35, a.Opacity);
            Assert.Equal(6, a.FadeIn);
            Assert.Equal(9, a.FadeOut);
            Assert.Equal(OverlayMode.Multiply, a.Mode);
            Assert.Equal(OverlayMask.MaskClip, a.Mask);
            Assert.Equal("m2", a.MaskMediaId);
            Assert.Equal("logo", a.Label);
            Assert.Equal(46, a.Out); // computed, not stored
            var b = q.Timeline.Overlays[1];
            Assert.Equal(OverlayKind.Box, b.Kind);
            Assert.Equal(0x112233, b.BoxColor);
            Assert.Equal(OverlayMask.ColorKey, b.Mask);
            Assert.Equal(0x00FF00, b.KeyColor);
            Assert.Equal(42, b.KeyTolerance);
            Assert.Equal(300, b.Width);
            Assert.Equal(80, b.Height);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void MediaItem_FileStampDetectsReplacement()
    {
        string dir = Path.Combine(Path.GetTempPath(), "avsed-stamp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string file = Path.Combine(dir, "clip.mp4");
            File.WriteAllText(file, "original");
            var m = new MediaItem { Id = "m1", Path = file, Kind = MediaKind.Video };
            Assert.False(m.HasFileStamp);
            Assert.False(m.FileStampMatches(file)); // no stamp yet: probe once

            Assert.True(m.CaptureFileStamp(file));
            Assert.True(m.HasFileStamp);
            Assert.True(m.FileStampMatches(file));

            // A bigger replacement file is detected by size.
            File.WriteAllText(file, "a longer replacement");
            Assert.False(m.FileStampMatches(file));

            // Same size but a different write time is detected too.
            File.WriteAllText(file, "original");
            File.SetLastWriteTimeUtc(file, m.FileWriteTimeUtc!.Value.AddMinutes(1));
            Assert.False(m.FileStampMatches(file));

            // A missing file never matches.
            File.Delete(file);
            Assert.False(m.FileStampMatches(file));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void ProjectFile_RoundTripsMediaFileStamp()
    {
        string dir = Path.Combine(Path.GetTempPath(), "avsed-stamp-proj-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string media = Path.Combine(dir, "clip.mp4");
            File.WriteAllText(media, "content");
            string projPath = Path.Combine(dir, "stamp.avsproj");
            var p = new Project();
            var m = new MediaItem { Id = "m1", Path = media, Kind = MediaKind.Video };
            Assert.True(m.CaptureFileStamp(media));
            p.Media.Add(m);

            ProjectFile.Save(p, projPath);
            var q = ProjectFile.Load(projPath);

            Assert.Equal(m.FileSize, q.Media[0].FileSize);
            Assert.Equal(m.FileWriteTimeUtc, q.Media[0].FileWriteTimeUtc);
            Assert.True(q.Media[0].FileStampMatches(media));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void MediaInfo_SameAsComparesAllProbedDetails()
    {
        var a = new MediaInfo
        {
            Container = "mov", DurationSeconds = 12.5, HasVideo = true, VideoCodec = "h264",
            Width = 1920, Height = 1080, Fps = new Rational(30000, 1001), PixelFormat = "yuv420p",
            BitDepth = 8, HasAlpha = false, ColorMatrix = "bt709",
            HasAudio = true, AudioCodec = "aac", AudioRate = 48000, AudioChannels = 2,
        };
        var b = new MediaInfo
        {
            Container = "mov", DurationSeconds = 12.5, HasVideo = true, VideoCodec = "h264",
            Width = 1920, Height = 1080, Fps = new Rational(30000, 1001), PixelFormat = "yuv420p",
            BitDepth = 8, HasAlpha = false, ColorMatrix = "bt709",
            HasAudio = true, AudioCodec = "aac", AudioRate = 48000, AudioChannels = 2,
        };
        Assert.True(a.SameAs(b));
        Assert.False(a.SameAs(null));

        b.Width = 1280;
        Assert.False(a.SameAs(b));
        b.Width = 1920;
        b.HasAlpha = true;
        Assert.False(a.SameAs(b));
        b.HasAlpha = false;
        b.AudioChannels = 6;
        Assert.False(a.SameAs(b));
    }

    [Fact]
    public void AddOverlay_UsesTheFirstFreeLaneAndFollowsTheFrameRate()
    {
        var p = new Project();
        p.Media.Add(new MediaItem
        {
            Id = "m1", Path = "a.png", Kind = MediaKind.Image,
            Info = new MediaInfo { HasVideo = true, Width = 100, Height = 100, PixelFormat = "rgba", HasAlpha = true },
        });
        var m = p.Media[0];

        var a = Edits.AddOverlay(p, m, 0, 30);
        Assert.Equal(0, a.Lane);
        Assert.Equal(OverlayMask.Alpha, a.Mask); // alpha images default to the alpha mask
        var b = Edits.AddOverlay(p, m, 10, 30);
        Assert.Equal(1, b.Lane); // overlaps a, so it goes one lane up
        var c = Edits.AddOverlay(p, m, 30, 30);
        Assert.Equal(0, c.Lane); // starts where a ends, so lane 0 is free again
        Assert.Equal(5, Edits.AddBox(p, 0, 60, 50, 20, 0x123456, lane: 5).Lane);

        var s = p.Settings.Clone();
        s.Fps = new Rational(60, 1);
        Edits.ApplySettings(p, s);
        Assert.Equal(60, a.Length);
        Assert.Equal(20, b.Start);
        Assert.Equal(60, c.Start);
    }

    [Fact]
    public void OverlayIn_IsClampedToTheSourceAndOnlyShrinksTheLengthWhenNeeded()
    {
        var p = new Project();
        p.Media.Add(new MediaItem
        {
            Id = "m1", Path = "clip.mp4", Kind = MediaKind.Video,
            FrameCount = 100, FrameCountFps = p.Settings.Fps,
        });
        var o = Edits.AddOverlay(p, p.Media[0], 0);
        Assert.Equal((0, 100), (o.In, o.Length));
        Assert.Equal(100, Edits.OverlayMaxLength(p, o));
        Assert.True(Edits.OverlayHasSource(p, o));

        Assert.False(Edits.SetOverlayIn(p, o, 0)); // no change
        Assert.True(Edits.SetOverlayIn(p, o, 40));
        Assert.Equal((40, 60), (o.In, o.Length)); // in + length ran past the clip, so length shrank
        Assert.Equal(99, o.Out);

        Assert.True(Edits.SetOverlayIn(p, o, 20)); // in decreased: the length stays
        Assert.Equal((20, 60), (o.In, o.Length));

        Assert.True(Edits.SetOverlayIn(p, o, 999)); // past the end reverts to the last frame
        Assert.Equal((99, 1), (o.In, o.Length));

        Assert.True(Edits.SetOverlayIn(p, o, -5)); // negatives clamp to 0
        Assert.Equal((0, 1), (o.In, o.Length));
        Assert.Equal(100, Edits.OverlayMaxLength(p, o));
    }

    [Fact]
    public void OverlayIn_IsIgnoredForStillsAndBoxes()
    {
        var p = new Project();
        p.Media.Add(new MediaItem
        {
            Id = "i1", Path = "a.png", Kind = MediaKind.Image,
            Info = new MediaInfo { HasVideo = true, Width = 10, Height = 10 },
        });
        var img = Edits.AddOverlay(p, p.Media[0], 0, 60);
        Assert.False(Edits.OverlayHasSource(p, img));
        Assert.False(Edits.SetOverlayIn(p, img, 5));
        Assert.Equal(0, img.In);
        Assert.Equal(int.MaxValue, Edits.OverlayMaxLength(p, img));

        var box = Edits.AddBox(p, 0, 30, 40, 10);
        Assert.False(Edits.OverlayHasSource(p, box));
        Assert.False(Edits.SetOverlayIn(p, box, 5));
        Assert.Equal(int.MaxValue, Edits.OverlayMaxLength(p, box));
    }

    [Fact]
    public void Prober_ParsesVfrMkvWithoutAudio()
    {
        const string json = """
        { "streams": [ { "codec_type": "video", "codec_name": "h264", "width": 1920, "height": 1200,
            "pix_fmt": "yuv420p", "color_range": "tv", "color_space": "bt709",
            "r_frame_rate": "1000/1", "avg_frame_rate": "0/0" } ],
          "format": { "format_name": "matroska,webm", "duration": "2971.457000" } }
        """;
        var info = MediaProber.Parse(json, "x.mkv");
        Assert.True(info.HasVideo);
        Assert.False(info.HasAudio);
        Assert.True(info.IsVariableFrameRate);
        Assert.False(info.Fps.IsValid);
        Assert.Equal(8, info.BitDepth);
        Assert.Equal(2971.457, info.DurationSeconds, 3);
    }

    [Fact]
    public void Prober_ParsesFullRangeAndHighBitDepthAndImages()
    {
        const string fraps = """
        { "streams": [ { "codec_type": "video", "width": 2560, "height": 1440, "pix_fmt": "yuvj420p",
            "r_frame_rate": "30/1", "avg_frame_rate": "30/1" },
          { "codec_type": "audio", "sample_rate": "192000", "channels": 2 } ],
          "format": { "format_name": "avi", "duration": "55.73" } }
        """;
        var f = MediaProber.Parse(fraps, "f.avi");
        Assert.True(f.IsFullRange);
        Assert.False(f.IsVariableFrameRate);
        Assert.Equal(192000, f.AudioRate);

        const string png = """
        { "streams": [ { "codec_type": "video", "width": 248, "height": 252, "pix_fmt": "rgba", "color_range": "pc",
            "r_frame_rate": "25/1", "avg_frame_rate": "0/0" } ], "format": { "format_name": "png_pipe" } }
        """;
        var p = MediaProber.Parse(png, "heart.png");
        Assert.True(p.HasAlpha);
        Assert.Equal(MediaKind.Image, MediaProber.GuessKind("heart.png", p));

        var hb = MediaProber.Parse("""{ "streams": [ { "codec_type": "video", "pix_fmt": "yuv420p10le" } ] }""");
        Assert.Equal(10, hb.BitDepth);
    }

    [Fact]
    public void AvsSyntax_QuotesSafely()
    {
        Assert.Equal("\"C:\\a b\\c.mp4\"", AvsSyntax.Quote(@"C:\a b\c.mp4"));
        Assert.Equal("\"\"\"say \"hi\" now\"\"\"", AvsSyntax.Quote("say \"hi\" now"));
        Assert.Equal("$FF8000", AvsSyntax.Color(0xFF8000));
    }
}

public class ScriptGeneratorTests
{
    private static Project TwoClipProject()
    {
        var p = new Project();
        p.Media.Add(new MediaItem
        {
            Id = "m1", Path = @"D:\v\kiosk.mp4", Kind = MediaKind.Video,
            Info = new MediaInfo { HasVideo = true, Width = 1920, Height = 1080, Fps = new Rational(1497, 50), PixelFormat = "yuv420p",
                                   HasAudio = true, AudioRate = 48000, AudioChannels = 2, DurationSeconds = 38.5 },
        });
        p.Media.Add(new MediaItem
        {
            Id = "m2", Path = @"D:\v\small.mp4", Kind = MediaKind.Video,
            Info = new MediaInfo { HasVideo = true, Width = 640, Height = 424, Fps = new Rational(30000, 1001), PixelFormat = "yuv420p",
                                   DurationSeconds = 6 },
        });
        p.Timeline.Main.Add(new Segment { Id = "s1", MediaId = "m1", In = 100, Out = 199,
            TransitionOut = new Transition { Kind = TransitionKind.Dissolve, Frames = 10 } });
        p.Timeline.Main.Add(new Segment { Id = "s2", MediaId = "m2", In = 0, Out = 59,
            TransitionOut = new Transition { Kind = TransitionKind.FadeOutFadeIn, Frames = 8 } });
        p.Timeline.Main.Add(new Segment { Id = "s3", MediaId = "m1", In = 300, Out = 329 });
        p.Timeline.FadeInFrames = 5;
        p.Timeline.FadeOutFrames = 15;
        return p;
    }

    [Fact]
    public void Generates_NormalizedSourcesTrimsAndTransitions()
    {
        var p = TwoClipProject();
        var g = ScriptGenerator.Generate(p, new GeneratorOptions { Ffms2Path = @"C:\ffms\ffms2.dll" });
        string s = g.Text;

        Assert.Empty(g.Errors);
        Assert.Contains("LoadPlugin(\"C:\\ffms\\ffms2.dll\")", s);
        // Media loaded once even though used twice.
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(s, @"^avssplice_video_kiosk = ProjectVideoSource", System.Text.RegularExpressions.RegexOptions.Multiline));
        Assert.Contains("avssplice_video_kiosk = ProjectVideoSource(\"D:\\v\\kiosk.mp4\", fpsnum=30, fpsden=1)", s);
        Assert.Contains("29.94 fps -> 30 fps", s);
        // 640x424 letterboxed into 1920x1080: scale 2.547 -> 1630x1080, pillarbox 144/146.
        Assert.Contains("avssplice_video_small = ProjectVideoSource(\"D:\\v\\small.mp4\", fpsnum=30, fpsden=1).BilinearResize(1630, 1080).AddBorders(144, 0, 146, 0, color=$000000)  # fit 640x424 into 1920x1080", s);
        Assert.Contains("BlankClip(avssplice_video_small, audio_rate=48000, channels=2, sample_type=\"float\")", s);
        Assert.DoesNotContain("avssplice_audio_kiosk = ProjectAudioSource(\"D:\\v\\kiosk.mp4\", av_sync=true).ConvertAudioToFloat().ResampleAudio", s);
        Assert.Contains("avssplice_seg_1 = avssplice_video_kiosk.Trim(100, length=100)", s);
        Assert.Contains("avssplice_seg_3 = avssplice_video_kiosk.Trim(300, length=30)", s);
        // One statement per join run; the fade-out applies to the dissolve result as a whole.
        Assert.Contains("\r\nDissolve(avssplice_seg_1, avssplice_seg_2, 10)\r\nlast.FadeOut0(8, color=$000000) ++ avssplice_seg_3.FadeIn0(8, color=$000000)\r\n", s);
        Assert.DoesNotContain("last = ", s);
        Assert.Contains("FadeIn0(5, color=$000000)", s);
        Assert.Contains("FadeOut0(15, color=$000000)", s);
        Assert.EndsWith("return last\r\n", s);
        Assert.Equal(100 + 60 - 10 + 30, g.FrameCount);
        Assert.Equal(p.Timeline.LayoutMain().Length, g.FrameCount);
    }

    [Fact]
    public void FullRangeHighRateAudioAndMono_AreNormalized()
    {
        var p = new Project();
        p.Media.Add(new MediaItem
        {
            Id = "m1", Path = @"D:\v\fraps.avi", Kind = MediaKind.Video,
            Info = new MediaInfo { HasVideo = true, Width = 2560, Height = 1440, Fps = new Rational(30, 1), PixelFormat = "yuvj420p",
                                   IsFullRange = true, HasAudio = true, AudioRate = 192000, AudioChannels = 1, DurationSeconds = 10 },
        });
        p.Timeline.Main.Add(new Segment { Id = "s1", MediaId = "m1", In = 0, Out = 29 });
        string s = ScriptGenerator.Generate(p).Text;
        Assert.Contains("ColorYUV(levels=\"PC->TV\")", s);
        Assert.Contains("avssplice_video_fraps = ProjectVideoSource(\"D:\\v\\fraps.avi\", fpsnum=30, fpsden=1).ColorYUV(levels=\"PC->TV\").BilinearResize(1920, 1080)  # full-range source; fit", s);
        Assert.DoesNotContain("AddBorders", s);
        Assert.DoesNotContain("ConvertToYV12", s);
        Assert.Contains("avssplice_audio_fraps = ProjectAudioSource(\"D:\\v\\fraps.avi\", av_sync=true).ConvertAudioToFloat().ResampleAudio(48000)", s);
        Assert.Contains("avssplice_audio_fraps = MergeChannels(avssplice_audio_fraps, avssplice_audio_fraps)", s);
        Assert.DoesNotContain("# variable frame rate", s);
    }

    [Fact]
    public void Images_AreLoadedForTheNeededLengthAndConverted()
    {
        var p = new Project();
        p.Media.Add(new MediaItem
        {
            Id = "img", Path = @"D:\v\heart.png", Kind = MediaKind.Image,
            Info = new MediaInfo { HasVideo = true, Width = 248, Height = 252, PixelFormat = "rgba", HasAlpha = true },
        });
        p.Timeline.Main.Add(new Segment { Id = "s1", MediaId = "img", In = 0, Out = 89, Fit = FitMode.Stretch });
        string s = ScriptGenerator.Generate(p).Text;
        Assert.Contains("avssplice_video_heart = ImageSource(\"D:\\v\\heart.png\", end=89, pixel_type=\"RGB32\").AssumeFPS(30, 1).BilinearResize(1920, 1080).ConvertToYV12(matrix=\"Rec709\")\r\n", s);
        Assert.DoesNotContain("avssplice_video_heart = avssplice_video_heart.", s);
    }

    [Fact]
    public void EmptyTimeline_RendersPlaceholder()
    {
        var g = ScriptGenerator.Generate(new Project());
        Assert.Contains("BlankClip(length=30, width=1920, height=1080", g.Text);
        Assert.Equal(0, g.FrameCount);
    }

    [Fact]
    public void Render444_BuildsPreviewInYV24_AndLeavesProjectFormatAlone()
    {
        var p = new Project();
        p.Media.Add(new MediaItem
        {
            Id = "m1", Path = @"D:\v\clip.mp4", Kind = MediaKind.Video,
            Info = new MediaInfo { HasVideo = true, Width = 1920, Height = 1080, Fps = new Rational(30, 1), PixelFormat = "yuv420p", DurationSeconds = 10 },
        });
        p.Timeline.Main.Add(new Segment { Id = "s1", MediaId = "m1", In = 0, Out = 29 });
        Edits.AddBlankClip(p, 10);
        string plain = ScriptGenerator.Generate(p).Text;
        string preview = ScriptGenerator.Generate(p, new GeneratorOptions { Render444 = true }).Text;

        // Sources and blanks become 4:4:4 in the preview script only; nothing else changes.
        Assert.Contains("avssplice_video_clip = ProjectVideoSource(\"D:\\v\\clip.mp4\", fpsnum=30, fpsden=1)", preview);
        Assert.Contains("avssplice_video_clip = ProjectVideoSource(\"D:\\v\\clip.mp4\", fpsnum=30, fpsden=1).ConvertToYV24()", preview);
        Assert.Contains("pixel_type=\"YV24\"", preview);
        Assert.DoesNotContain("pixel_type=\"YV12\"", preview);
        Assert.Contains("pixel_type=\"YV12\"", plain);
        Assert.DoesNotContain("ConvertToYV24", plain);
        Assert.Equal(ScriptGenerator.Generate(p).FrameCount, ScriptGenerator.Generate(p, new GeneratorOptions { Render444 = true }).FrameCount);
    }

    [Fact]
    public void Render444_KeepsARgbProjectInRgb_AndDoesNotDownconvertYv24()
    {
        var p = new Project();
        p.Settings.PixelType = PixelType.RGB32;
        Edits.AddBlankClip(p, 10);
        string s = ScriptGenerator.Generate(p, new GeneratorOptions { Render444 = true }).Text;
        Assert.Contains("pixel_type=\"RGB32\"", s);
        Assert.DoesNotContain("ConvertToYV24", s);

        var q = new Project();
        q.Settings.PixelType = PixelType.YV24;
        Edits.AddBlankClip(q, 10);
        string t = ScriptGenerator.Generate(q, new GeneratorOptions { Render444 = true }).Text;
        Assert.Contains("pixel_type=\"YV24\"", t);
        Assert.DoesNotContain("ConvertToYV12", t);
    }

    [Fact]
    public void BadSegments_AreReportedNotEmitted()
    {
        var p = new Project();
        p.Timeline.Main.Add(new Segment { Id = "s1", MediaId = "nope", In = 0, Out = 10 });
        var g = ScriptGenerator.Generate(p);
        Assert.NotEmpty(g.Errors);
        Assert.Contains("(timeline is empty)", g.Text);
    }

    [Fact]
    public void OversizedDissolve_IsClampedWithWarning()
    {
        var p = TwoClipProject();
        p.Timeline.Main[0].TransitionOut!.Frames = 500;
        var g = ScriptGenerator.Generate(p);
        Assert.Contains("Dissolve(avssplice_seg_1, avssplice_seg_2, 60)", g.Text);
        Assert.Contains(g.Warnings, w => w.Text.Contains("shortened"));
    }

    [Fact]
    public void OverlayCutOff_WarnsPlainlyAndKeepsTheVariableForTheScriptTab()
    {
        var p = TwoClipProject();                          // main track: frames 0..179
        Edits.AddOverlay(p, p.Media[0], 150, 100);          // 150..249: runs 70 frames past it
        var g = ScriptGenerator.Generate(p);
        Assert.Empty(g.Errors);
        var w = Assert.Single(g.Warnings);
        Assert.Equal(ScriptProblemKind.Overlay, w.Kind);
        Assert.Equal("avssplice_ov_1", w.Variable);
        Assert.Equal("Overlay is cut off at the end of the video (70 frames).", w.Text);
        Assert.StartsWith("avssplice_ov_1: Overlay is cut off", w.Describe());
        Assert.StartsWith("Warning: avssplice_ov_1: ", w.ToString());
    }

    [Fact]
    public void TextCutOffAtTheEndOfTheVideo_IsReported()
    {
        var p = TwoClipProject();
        Edits.AddText(p, 150, 100, "Title");
        var g = ScriptGenerator.Generate(p);
        var w = Assert.Single(g.Warnings);
        Assert.Equal(ScriptProblemKind.Text, w.Kind);
        Assert.Equal("avssplice_txt_1", w.Variable);
        Assert.Contains("is cut off at the end of the video (70 frames)", w.Text);
    }

    [Theory]
    [InlineData("My Movie (2025)!.mp4", "my_movie_2025_mp4")]
    [InlineData("Group 1", "group_1")]
    [InlineData("  ---Intro___Scene---  ", "intro_scene")]
    [InlineData("café", "caf")]
    [InlineData("日本語!!!", "")]
    public void SanitizeIdentifierPart_NormalizesAndCollapsesUnderscores(string input, string expected) =>
        Assert.Equal(expected, AvsSyntax.SanitizeIdentifierPart(input));

    [Fact]
    public void MediaNames_UseSanitizedFileStemsWithNumericAffixOnCollision_AndShareAudio()
    {
        var p = new Project();
        var a = new MediaItem
        {
            Id = "m1", Path = @"D:\dir1\My Clip!.mp4", Kind = MediaKind.Video,
            Info = new MediaInfo { HasVideo = true, Width = 1920, Height = 1080, Fps = Rational.Fps30, PixelFormat = "yuv420p", HasAudio = true, AudioRate = 48000, AudioChannels = 2, DurationSeconds = 5 },
        };
        var b = new MediaItem
        {
            Id = "m2", Path = @"D:\dir2\my-clip.mkv", Kind = MediaKind.Video,
            Info = new MediaInfo { HasVideo = true, Width = 1920, Height = 1080, Fps = Rational.Fps30, PixelFormat = "yuv420p", HasAudio = false, DurationSeconds = 5 },
        };
        var c = new MediaItem
        {
            Id = "m3", Path = @"D:\dir3\日本語.mp4", Kind = MediaKind.Video,
            Info = new MediaInfo { HasVideo = true, Width = 1920, Height = 1080, Fps = Rational.Fps30, PixelFormat = "yuv420p", HasAudio = false, DurationSeconds = 5 },
        };
        p.Media.AddRange([a, b, c]);
        // Timeline order differs from bin order: b is first, but a still owns the unsuffixed stem.
        Edits.AddSegment(p, b, 0, 29);
        Edits.AddSegment(p, a, 0, 29);
        Edits.AddSegment(p, c, 0, 29);
        Edits.AddAudio(p, a, 0, length: 30);

        var g = ScriptGenerator.Generate(p);
        Assert.Empty(g.Errors);
        Assert.Contains("avssplice_video_my_clip = ProjectVideoSource(\"D:\\dir1\\My Clip!.mp4\"", g.Text);
        Assert.Contains("avssplice_video_my_clip_2 = ProjectVideoSource(\"D:\\dir2\\my-clip.mkv\"", g.Text);
        Assert.Contains("avssplice_video_m3 = ProjectVideoSource(\"D:\\dir3\\日本語.mp4\"", g.Text);
        // Video a's audio is decoded once and shared between main-track AudioDub and the audio lane.
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(g.Text, @"^avssplice_audio_my_clip = ProjectAudioSource", System.Text.RegularExpressions.RegexOptions.Multiline));
        Assert.Contains("AudioDub(avssplice_video_my_clip, avssplice_audio_my_clip)", g.Text);
        Assert.Contains("AudioDub(BlankClip(last, length=30), avssplice_audio_my_clip)", g.Text);
    }
}

public class EditsTests
{
    private static (Project P, MediaItem M) Setup()
    {
        var p = new Project();
        var m = new MediaItem { Id = "m1", Path = @"D:\a.mp4", Kind = MediaKind.Video,
            Info = new MediaInfo { HasVideo = true, DurationSeconds = 10 }, FrameCount = 300, FrameCountFps = Rational.Fps30 };
        p.Media.Add(m);
        return (p, m);
    }

    [Fact]
    public void AddSegment_ClampsToMeasuredLength()
    {
        var (p, m) = Setup();
        var s = Edits.AddSegment(p, m, 10, 1000);
        Assert.Equal((10, 299), (s.In, s.Out));
        var all = Edits.AddSegment(p, m, index: 0);
        Assert.Equal((0, 299), (all.In, all.Out));
        Assert.Same(all, p.Timeline.Main[0]);
        Assert.NotEqual(s.Id, all.Id);
    }

    [Fact]
    public void TextAndAudio_GetFreeLanes_RescaleWithFps_AndFollowMediaRemoval()
    {
        var (p, m) = Setup();
        var t1 = Edits.AddText(p, 0, 60, "a");
        var t2 = Edits.AddText(p, 30, 60, "b");      // overlaps t1
        var t3 = Edits.AddText(p, 60, 30, "c");      // after t1 ends
        Assert.Equal((0, 1, 0), (t1.Lane, t2.Lane, t3.Lane));
        var a = Edits.AddAudio(p, m, 15, 90);
        Assert.Equal((0, 89), (a.In, a.Out));
        Assert.Matches(@"^a\d+$", a.Id);
        Assert.Equal(300, Edits.AddAudio(p, m, 0).Length);

        a.FadeIn = 10;
        t2.FadeOut = 6;
        var ns = p.Settings.Clone();
        ns.Fps = new Rational(60, 1);
        Edits.ApplySettings(p, ns);
        Assert.Equal((60, 120, 12), (t2.Start, t2.Length, t2.FadeOut));
        Assert.Equal((30, 0, 179, 20), (a.Start, a.In, a.Out, a.FadeIn));

        var other = new MediaItem { Id = "m2", Path = @"D:\b.mp4", Kind = MediaKind.Video, AudioReplacementId = "m1" };
        p.Media.Add(other);
        Edits.RemoveMedia(p, m);
        Assert.Empty(p.Timeline.Audio);
        Assert.Null(other.AudioReplacementId);
        Assert.Equal(3, p.Timeline.Texts.Count);
    }

    [Fact]
    public void AddAudio_UsesFirstFreeLaneFromGivenLane()
    {
        var (p, m) = Setup();
        var dropped = Edits.AddAudio(p, m, 10, lane: 2);
        Assert.Equal((2, 10, 0, 299), (dropped.Lane, dropped.Start, dropped.In, dropped.Out));
        Assert.Equal(0, Edits.AddAudio(p, m, 0, 90).Lane);
        Assert.Equal(1, Edits.AddAudio(p, m, 0, 90).Lane);
        Assert.Equal(3, Edits.AddAudio(p, m, 100, 10, lane: 2).Lane);   // overlaps the clip on lane 2
    }

    [Fact]
    public void Split_KeepsTimelineLengthAndMovesTransition()
    {
        var (p, m) = Setup();
        var a = Edits.AddSegment(p, m, 0, 99);
        a.TransitionOut = new Transition { Kind = TransitionKind.Dissolve, Frames = 10 };
        Edits.AddSegment(p, m, 200, 249);
        int before = p.Timeline.LayoutMain().Length;

        var b = Edits.SplitAt(p, 40)!;
        Assert.Equal((0, 39), (a.In, a.Out));
        Assert.Equal((40, 99), (b.In, b.Out));
        Assert.Null(a.TransitionOut);
        Assert.Equal(TransitionKind.Dissolve, b.TransitionOut!.Kind);
        Assert.Equal(before, p.Timeline.LayoutMain().Length);
        Assert.Null(Edits.SplitAt(p, 40)); // already a boundary
        Assert.Equal(2, Edits.HitTest(p, 95)); // inside the dissolve: the later segment wins
    }

    [Fact]
    public void ChangingFps_RescalesFrames()
    {
        var (p, m) = Setup();
        var s = Edits.AddSegment(p, m, 30, 89);
        s.TransitionOut = new Transition { Kind = TransitionKind.Dissolve, Frames = 15 };
        p.Timeline.FadeInFrames = 30;
        var ns = p.Settings.Clone();
        ns.Fps = new Rational(60, 1);
        Edits.ApplySettings(p, ns);
        Assert.Equal((60, 179), (s.In, s.Out));
        Assert.Equal(30, s.TransitionOut.Frames);
        Assert.Equal(60, p.Timeline.FadeInFrames);
    }

    [Fact]
    public void UndoRedo_RestoresSnapshots()
    {
        var (p, m) = Setup();
        var h = new UndoHistory();
        h.Checkpoint(p, "add");
        Edits.AddSegment(p, m);
        h.Checkpoint(p, "label", "k");
        p.Timeline.Main[0].Label = "x";
        h.Checkpoint(p, "label", "k"); // coalesced
        p.Timeline.Main[0].Label = "xy";

        var u1 = h.Undo(p)!;
        Assert.Null(u1.Timeline.Main[0].Label);
        var u2 = h.Undo(u1)!;
        Assert.Empty(u2.Timeline.Main);
        Assert.False(h.CanUndo);
        var r = h.Redo(u2)!;
        Assert.Single(r.Timeline.Main);
        Assert.Equal(300, r.Media[0].FrameCount);
    }

    [Fact]
    public void AddBoxAndBlur_DefaultToTheProjectsContentLength()
    {
        var p = new Project();
        p.Settings.DefaultImageFrames = 75;

        Assert.Equal(75, Edits.AddBox(p, 0).Length);
        Assert.Equal(75, Edits.AddBlur(p, 10).Length);

        p.Settings.DefaultImageFrames = 300;
        Assert.Equal(300, Edits.AddBox(p, 0).Length);
        Assert.Equal(300, Edits.AddBlur(p, 10).Length);

        // An explicit length still wins.
        Assert.Equal(40, Edits.AddBox(p, 0, 40).Length);
        Assert.Equal(20, Edits.AddBlur(p, 0, 20).Length);
    }

    [Fact]
    public void UndoRedo_RememberTheTimelineContextAndView()
    {
        var (p, m) = Setup();
        var h = new UndoHistory();
        h.Checkpoint(p, "add", context: "g1", playhead: 42, pixelsPerFrame: 3.5, scroll: 10);
        Edits.AddSegment(p, m);
        h.Checkpoint(p, "label", context: "", playhead: 7, pixelsPerFrame: 1.25, scroll: 2);
        p.Timeline.Main[0].Label = "x";

        var u1 = h.UndoWithContext(p)!;
        Assert.Equal("", u1.Context);
        Assert.Equal(new UndoView(7, 1.25, 2), u1.View);

        var u2 = h.UndoWithContext(u1.Project)!;
        Assert.Equal("g1", u2.Context);
        Assert.Equal(new UndoView(42, 3.5, 10), u2.View);
        Assert.Empty(u2.Project.Timeline.Main);

        var r = h.RedoWithContext(u2.Project)!;
        Assert.Equal("g1", r.Context);
        Assert.Equal(new UndoView(42, 3.5, 10), r.View);
        Assert.Single(r.Project.Timeline.Main);
    }
}

