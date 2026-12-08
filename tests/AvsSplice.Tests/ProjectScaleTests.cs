// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using AvsSplice.Avs;
using AvsSplice.Core;
using AvsSplice.Core.Generation;
using AvsSplice.Core.Model;

namespace AvsSplice.Tests;

/// <summary>
/// A project frame-size change rescales overlay and text placement: horizontal values by the width
/// ratio, vertical ones by the height ratio (text font size follows the height).
/// </summary>
public class ProjectScaleTests
{
    private static Project NewProject(int width = 1920, int height = 1080)
    {
        var p = new Project();
        p.Settings.Width = width;
        p.Settings.Height = height;
        Edits.AddEmptyClip(p, 120);
        return p;
    }

    private static ProjectSettings Resized(Project p, int width, int height)
    {
        var s = p.Settings.Clone();
        s.Width = width;
        s.Height = height;
        return s;
    }

    private static MediaItem Logo() => new()
    {
        Id = "m1", Path = @"C:\vids\logo.png", Kind = MediaKind.Image,
        Info = new MediaInfo { HasVideo = true, Width = 640, Height = 360 },
    };

    [Fact]
    public void OverlaysScalePositionAndSizeWithTheFrame()
    {
        var p = NewProject();
        var box = Edits.AddBox(p, 0, 60, 400, 90);
        box.X = 100;
        box.Y = 30;
        Edits.EnableAnimation(box);
        Edits.SetOverlayPosition(box, 59, 300, 600);

        Edits.ApplySettings(p, Resized(p, 960, 720));   // half the width, two thirds of the height

        Assert.Equal((50, 20), (box.X, box.Y));
        Assert.Equal((200, 60), (box.Width, box.Height));
        Assert.Equal((50, 20), (box.Keyframes[0].X, box.Keyframes[0].Y));
        Assert.Equal((150, 400), (box.Keyframes[1].X, box.Keyframes[1].Y));
        // Only placement changes, not timing.
        Assert.Equal((0, 60, 59), (box.Start, box.Length, box.Keyframes[1].Frame));
    }

    [Fact]
    public void NativeSizeMediaOverlaysGetExplicitScaledSize()
    {
        var p = NewProject();
        var m = Logo();
        p.Media.Add(m);
        var native = Edits.AddOverlay(p, m, 0, 30);
        native.X = 64;
        native.Y = 36;
        Assert.Null(native.Width);
        var stretched = Edits.AddOverlay(p, m, 0, 30, lane: 1);
        stretched.Width = 320;                          // height follows the 640x360 media aspect (180)
        var axisStretch = Edits.AddOverlay(p, m, 0, 30, lane: 2);
        (axisStretch.Width, axisStretch.Height) = (640, 100);   // deliberate distortion

        Edits.ApplySettings(p, Resized(p, 960, 540));

        Assert.Equal((32, 18), (native.X, native.Y));
        Assert.Equal((320, 180), (native.Width, native.Height));
        Assert.Equal((160, 90), (stretched.Width, stretched.Height));
        Assert.Equal((320, 50), (axisStretch.Width, axisStretch.Height));
    }

    [Fact]
    public void ScalingBackNearTheNativeSizeGoesNativeAgain()
    {
        var p = NewProject();
        var m = Logo();
        p.Media.Add(m);
        var overlay = Edits.AddOverlay(p, m, 0, 30);
        var stretched = Edits.AddOverlay(p, m, 0, 30, lane: 1);
        (stretched.Width, stretched.Height) = (640, 100);       // deliberate distortion

        Edits.ApplySettings(p, Resized(p, 1280, 720));          // two thirds: 640x360 -> 427x240
        Assert.Equal((427, 240), (overlay.Width, overlay.Height));
        Assert.Equal((427, 67), (stretched.Width, stretched.Height));

        Edits.ApplySettings(p, Resized(p, 1920, 1080));         // back up: rounding lands near native
        Assert.Null(overlay.Width);
        Assert.Null(overlay.Height);
        Assert.Equal((640, 100), (stretched.Width, stretched.Height));   // not native, stays explicit
    }

    [Fact]
    public void MediaOverlaysWithoutProbedInfoKeepTheirNativeSize()
    {
        var p = NewProject();
        var m = new MediaItem { Id = "m1", Path = @"C:\vids\logo.png", Kind = MediaKind.Image };   // not probed
        p.Media.Add(m);
        var overlay = Edits.AddOverlay(p, m, 0, 30);
        overlay.X = 64;

        Edits.ApplySettings(p, Resized(p, 960, 540));

        Assert.Equal(32, overlay.X);
        Assert.Null(overlay.Width);
        Assert.Null(overlay.Height);
    }

    [Fact]
    public void TextScalesSizeByHeightAndPositionByAxis()
    {
        var p = NewProject();
        var anchored = Edits.AddText(p, 0, 60, "Title");
        anchored.Size = 72;
        anchored.X = 100;
        anchored.Y = -1;                                // Subtitle's centring sentinel
        var automatic = Edits.AddText(p, 0, 60, "Automatic");
        var nearLeft = Edits.AddText(p, 0, 60, "Near left");
        nearLeft.X = -2;                                // halving rounds it onto the -1 sentinel
        var moving = Edits.AddText(p, 0, 60, "Moving");
        moving.SetStaticPosition(10, 20);
        Edits.EnableAnimation(moving);
        Edits.SetOverlayPosition(moving, 30, 300, 60);

        Edits.ApplySettings(p, Resized(p, 960, 720));   // rx 1/2, ry 2/3

        Assert.Equal(48, anchored.Size, 3);
        Assert.Equal(50, anchored.X!.Value, 3);
        Assert.Equal(-1, anchored.Y!.Value, 3);
        Assert.Null(automatic.X);
        Assert.Null(automatic.Y);
        Assert.NotEqual(-1, nearLeft.X!.Value);
        Assert.Equal((5, 13), (moving.Keyframes[0].X, moving.Keyframes[0].Y));
        Assert.Equal((150, 40), (moving.Keyframes[1].X, moving.Keyframes[1].Y));
    }

    [Fact]
    public void SizeChangeReachesGroupContent()
    {
        var p = NewProject();
        var box = new OverlayItem
        {
            Id = "o9", Kind = OverlayKind.Box, Start = 0, Length = 10,
            X = 100, Y = 50, Width = 200, Height = 100, BoxColor = 0x000000,
        };
        var text = new TextItem { Id = "t9", Start = 0, Length = 10, Text = "in", Size = 60, X = 200, Y = 100 };
        p.Groups.Add(new Group { Id = "g1", Content = new Timeline { Overlays = [box], Texts = [text] } });

        Edits.ApplySettings(p, Resized(p, 960, 540));

        Assert.Equal((50, 25, 100, 50), (box.X, box.Y, box.Width!.Value, box.Height!.Value));
        Assert.Equal((100, 50), ((int)text.X!.Value, (int)text.Y!.Value));
        Assert.Equal(30, text.Size, 3);
    }

    [Fact]
    public void FpsChangeLeavesPlacementAndTextSizeAlone()
    {
        var p = NewProject();
        var box = Edits.AddBox(p, 0, 60, 400, 90);
        box.X = 100;
        box.Y = 30;
        var text = Edits.AddText(p, 0, 60, "Title");
        text.Size = 72;
        text.X = 100;

        var s = p.Settings.Clone();
        s.Fps = new Rational(60, 1);
        Edits.ApplySettings(p, s);

        Assert.Equal((100, 30, 400, 90), (box.X, box.Y, box.Width!.Value, box.Height!.Value));
        Assert.Equal(72, text.Size);
        Assert.Equal(100, text.X!.Value);
    }

    [Fact]
    public void ScaledProjectGeneratesAValidScript()
    {
        var p = NewProject(320, 240);      // 120-frame empty main track
        var box = Edits.AddBox(p, 0, 24, 40, 20);
        box.X = 10;
        box.Y = 10;
        var text = Edits.AddText(p, 0, 24, "Title");
        text.Size = 24;
        text.X = 100;
        text.Y = 60;

        Edits.ApplySettings(p, Resized(p, 160, 120));

        var script = ScriptGenerator.Generate(p, TestSourceTools.Discover());
        Assert.Empty(script.Errors);
        using var env = new ScriptEnvironment();
        using var clip = env.Eval(script.Text);
        Assert.Equal((160, 120, 120), (clip.Info.Width, clip.Info.Height, clip.Info.NumFrames));
    }

    [Fact]
    public void ScaledSizesNeverCollapseToZero()
    {
        var p = NewProject();
        var box = Edits.AddBox(p, 0, 10, 1, 1);

        Edits.ApplySettings(p, Resized(p, 64, 64));

        Assert.Equal((1, 1), (box.Width, box.Height));
    }
}
