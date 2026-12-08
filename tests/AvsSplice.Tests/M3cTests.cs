// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using AvsSplice.Core;
using AvsSplice.Core.Generation;
using AvsSplice.Core.Model;

namespace AvsSplice.Tests;

/// <summary>M3c model, edits and generator output: speed, loops, crop, blur boxes.</summary>
public class M3cTests
{
    private static (Project P, MediaItem M) Setup()
    {
        var p = new Project();
        var m = new MediaItem
        {
            Id = "m1", Path = @"D:\v\kiosk.mp4", Kind = MediaKind.Video, FrameCount = 300, FrameCountFps = Rational.Fps30,
            Info = new MediaInfo { HasVideo = true, Width = 1920, Height = 1080, Fps = Rational.Fps30, PixelFormat = "yuv420p",
                                   HasAudio = true, AudioRate = 48000, AudioChannels = 2, DurationSeconds = 10 },
        };
        p.Media.Add(m);
        return (p, m);
    }

    [Theory]
    [InlineData(100, 1.5, 67)]    // 66.67 rounds up (ChangeFPS counts n / speed, rounded half up)
    [InlineData(101, 1.5, 67)]
    [InlineData(7, 0.4, 18)]      // 17.5 -> 18
    [InlineData(10, 0.7, 14)]
    [InlineData(3, 0.25, 12)]
    [InlineData(3, 2, 2)]         // 1.5 -> 2
    [InlineData(1, 3, 0)]         // too short for the speed
    [InlineData(50, 1, 50)]
    public void SpeedLength_MatchesChangeFps(int frames, double speed, int expected)
    {
        var s = new Segment { In = 0, Out = frames - 1, Speed = speed };
        Assert.Equal(expected, s.Length);
        Assert.Equal(frames, s.SourceLength);
    }

    [Fact]
    public void Loops_MultiplyTheTimelineLength()
    {
        var s = new Segment { In = 10, Out = 10, Loops = 45 };   // a 1.5 s freeze frame
        Assert.Equal(45, s.Length);
        s = new Segment { In = 0, Out = 99, Speed = 2, Loops = 3 };
        Assert.Equal(150, s.Length);
        Assert.Equal((2, 1), s.SpeedRatio);
        Assert.Equal((333, 1000), new Segment { Speed = 0.3333333 }.SpeedRatio);   // 1/1000 precision
    }

    [Fact]
    public void ProjectFile_RoundTripsSpeedLoopsCropAndBlur()
    {
        var (p, m) = Setup();
        var s = Edits.AddSegment(p, m, 0, 99);
        s.Speed = 1.5;
        s.Loops = 2;
        s.Crop = new CropRect { Left = 10, Top = 20, Right = 30, Bottom = 40 };
        var b = Edits.AddBlur(p, 5, 40);
        b.BlurStrength = 16;
        var back = ProjectFile.Deserialize(ProjectFile.Serialize(p));
        var s2 = back.Timeline.Main[0];
        Assert.Equal((1.5, 2), (s2.Speed, s2.Loops));
        Assert.Equal(s.Crop, s2.Crop);
        var b2 = back.Timeline.Overlays[0];
        Assert.Equal((OverlayKind.Blur, 16, 480, 270, 720, 405), (b2.Kind, b2.BlurStrength, b2.Width!.Value, b2.Height!.Value, b2.X, b2.Y));
        // Old projects without the new fields load with the defaults.
        var old = ProjectFile.Deserialize("""{"version":1,"timeline":{"main":[{"id":"s1","mediaId":"m1","in":0,"out":9}]}}""");
        Assert.Equal((1.0, 1, null, 10), (old.Timeline.Main[0].Speed, old.Timeline.Main[0].Loops, old.Timeline.Main[0].Crop, old.Timeline.Main[0].Length));
    }

    [Fact]
    public void Split_UsesTheSourceFrameShownAtThePlayhead_AndRefusesLoops()
    {
        var (p, m) = Setup();
        var a = Edits.AddSegment(p, m, 0, 99);
        a.Speed = 2;                                   // 50 timeline frames
        var b = Edits.SplitAt(p, 20)!;                 // timeline frame 20 shows source frame 40
        Assert.Equal((0, 39, 40, 99), (a.In, a.Out, b.In, b.Out));
        Assert.Equal(2, b.Speed);
        Assert.Equal(50, p.Timeline.LayoutMain().Length);

        b.Loops = 3;
        Assert.False(Edits.CanSplitAt(p, 30));
        Assert.Null(Edits.SplitAt(p, 30));
    }

    [Fact]
    public void ChangingFps_KeepsSpeedAndRescalesSourceFrames()
    {
        var (p, m) = Setup();
        var s = Edits.AddSegment(p, m, 30, 89);
        s.Speed = 2;
        Assert.Equal(30, s.Length);
        var ns = p.Settings.Clone();
        ns.Fps = new Rational(60, 1);
        Edits.ApplySettings(p, ns);
        Assert.Equal((60, 179, 2.0), (s.In, s.Out, s.Speed));
        Assert.Equal(60, s.Length);
    }

    [Fact]
    public void Generator_EmitsTrimSpeedLoopVolumeInOrder()
    {
        var (p, m) = Setup();
        var s = Edits.AddSegment(p, m, 30, 89);
        s.Speed = 1.5;
        s.Loops = 2;
        s.Volume = 0;
        var g = ScriptGenerator.Generate(p);
        Assert.Empty(g.Errors);
        Assert.Contains("\r\navssplice_video_kiosk.Trim(30, length=60).AssumeFPS(45, 1, sync_audio=true).ChangeFPS(30, 1).ResampleAudio(48000).Trim(0, length=40).Loop(2).Amplify(0.0)", g.Text);
        Assert.Contains("speed 1.5x, plays 2 times: 80 frames", g.Text);
        Assert.Equal(80, g.FrameCount);
        Assert.Equal(p.Timeline.LayoutMain().Length, g.FrameCount);
    }

    [Fact]
    public void Generator_NtscSpeedUsesExactRationals()
    {
        var (p, m) = Setup();
        p.Settings.Fps = new Rational(30000, 1001);
        Edits.AddSegment(p, m, 0, 99).Speed = 0.5;
        var g = ScriptGenerator.Generate(p);
        Assert.Contains(".AssumeFPS(15000, 1001, sync_audio=true).ChangeFPS(30000, 1001)", g.Text);
    }

    [Fact]
    public void Generator_RejectsBadSpeedLoopsAndOverCrop()
    {
        var (p, m) = Setup();
        Edits.AddSegment(p, m, 0, 0).Speed = 3;                  // 1 frame at 3x = 0 frames
        Edits.AddSegment(p, m, 0, 9).Loops = 0;
        Edits.AddSegment(p, m, 0, 9).Speed = -1;
        var g = ScriptGenerator.Generate(p);
        Assert.Equal(3, g.Errors.Count);

        var (p2, m2) = Setup();
        Edits.AddSegment(p2, m2, 0, 9).Crop = new CropRect { Left = 1000, Right = 920 };
        var g2 = ScriptGenerator.Generate(p2);
        Assert.Contains(g2.Errors, e => e.Text.Contains("removes the whole"));
        Assert.DoesNotContain(".Crop(", g2.Text);
    }

    [Fact]
    public void Generator_CropsBeforeFitting_AndSharesSourcesPerCrop()
    {
        var (p, m) = Setup();
        Edits.AddSegment(p, m, 0, 9);
        Edits.AddSegment(p, m, 10, 19).Crop = new CropRect { Top = 80, Bottom = 200 };
        Edits.AddSegment(p, m, 20, 29).Crop = new CropRect { Top = 80, Bottom = 200 };
        Edits.AddSegment(p, m, 30, 39).Crop = new CropRect { Left = 3, Right = 5 };   // odd on 4:2:0
        var g = ScriptGenerator.Generate(p);
        Assert.Empty(g.Errors);
        string s = g.Text;
        // Crop, then 1920x800 fitted into 1920x1080 (letterboxed), all in one chain.
        Assert.Contains(".Crop(0, 80, 0, -200).AddBorders(0, 140, 0, 140, color=$000000)  # crop left/top/right/bottom -> 1920x800; fit 1920x800 into 1920x1080", s);
        Assert.Contains("avssplice_seg_2 = avssplice_video_kiosk_crop.Trim(10", s);
        Assert.Contains("avssplice_seg_3 = avssplice_video_kiosk_crop.Trim(20", s);
        Assert.Matches(@"(?m)^avssplice_video_kiosk_crop_2 = ProjectVideoSource\(.*\.Crop\(2, 0, -4, 0\)", s);
        Assert.Contains(g.Warnings, w => w.Text.Contains("rounded"));
        Assert.Contains("avssplice_seg_1 = avssplice_video_kiosk.Trim(0", s);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(s, @"^avssplice_video_kiosk_crop = ProjectVideoSource", System.Text.RegularExpressions.RegexOptions.Multiline));
    }

    [Fact]
    public void Generator_BlurBoxIsClippedToTheFrameAndMadeEven()
    {
        var p = new Project();
        p.Settings.Width = 320;
        p.Settings.Height = 240;
        var b = Edits.AddBlur(p, 10, 20, 61, 41, x: 290, y: -5);
        b.FadeIn = 4;
        b.Mask = OverlayMask.MaskClip;          // ignored for blurs
        b.MaskMediaId = "missing";
        var g = ScriptGenerator.Generate(p);
        Assert.Empty(g.Errors);
        // x 290..320 (30 wide), y 0..36 (36 high); strength 8 -> quarter size, at least 4 px.
        Assert.Contains("avssplice_ov_pic_1 = last.Trim(10, length=20).BilinearResize(8, 8, 290, 0, 30, 36).Blur(1.0).BilinearResize(30, 36)", g.Text);
        Assert.Contains("avssplice_ov_1 = Overlay(last.Trim(10, length=20), avssplice_ov_pic_1, x=290, y=0, mask=avssplice_ov_mask_1)", g.Text);
        Assert.Contains("avssplice_ov_mask_1 = BlankClip(avssplice_ov_pic_1, length=20, pixel_type=\"Y8\", colors=[255]).FadeIn0(4)  # white mask to fade", g.Text);

        b.X = 400;
        Assert.Contains(ScriptGenerator.Generate(p).Warnings, w => w.Text.Contains("outside the frame"));
    }
}
