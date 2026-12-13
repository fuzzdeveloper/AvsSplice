// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using AvsSplice.Avs;
using AvsSplice.Core;
using AvsSplice.Core.Generation;
using AvsSplice.Core.Model;

namespace AvsSplice.Tests;

public class TextAnimationTests
{
    [Fact]
    public void Keyframes_EditTrimRoundTripAndRemove()
    {
        var p = new Project();
        var t = Edits.AddText(p, 10, 30, "Title");
        Assert.DoesNotContain("keyframes", ProjectFile.Serialize(p));
        Assert.Equal((960.0, 1078.0), t.DefaultAnchor(1920, 1080));
        t.SetStaticPosition(10, 20);
        Edits.EnableAnimation(t);
        Edits.SetOverlayPosition(t, 20, 110, 60);
        Assert.Equal((60, 40), t.PositionAt(10));
        Assert.False(Edits.SetOverlayPosition(t, -1, 0, 0));
        Edits.TrimOverlayStart(t, 15, 25);
        Assert.Equal(-5, t.Keyframes[0].Frame);
        Assert.Equal((60, 40), t.PositionAt(5));
        var loaded = ProjectFile.Deserialize(ProjectFile.Serialize(p)).Timeline.Texts.Single();
        Assert.Equal(t.PositionAt(5), loaded.PositionAt(5));
        Edits.RemoveAnimation(loaded, 5);
        Assert.Equal(60.0, loaded.X);
        Assert.False(loaded.IsAnimated);
    }

    [Fact]
    public void GroupingAndFpsChangesPreserveMotion()
    {
        var p = new Project();
        Edits.AddBlankClip(p, 10); Edits.AddBlankClip(p, 30);
        var t = Edits.AddText(p, 5, 35, "Title");
        t.SetStaticPosition(10, 20); Edits.EnableAnimation(t);
        Edits.SetOverlayPosition(t, 34, 110, 120);
        var expected = t.PositionAt(15);
        var plan = Edits.PlanGroup(p, p.Timeline, [1], [], [0], []);
        Assert.True(plan.Ok, plan.Error);
        Edits.ApplyGroup(p, p.Timeline, plan);
        Assert.Equal(-5, t.Keyframes[0].Frame);
        Assert.Equal(expected, t.PositionAt(10));
        var settings = ProjectFile.Deserialize(ProjectFile.Serialize(p)).Settings;
        settings.Fps = new Rational(p.Settings.Fps.Num * 2, p.Settings.Fps.Den);
        Edits.ApplySettings(p, settings);
        Assert.Equal(-10, t.Keyframes[0].Frame);
        Assert.Equal(expected, t.PositionAt(20));
        var script = ScriptGenerator.Generate(p, TestSourceTools.Discover());
        Assert.Empty(script.Errors);
        Assert.True(script.Text.IndexOf("function avssplice_txt_motion_", StringComparison.Ordinal)
                    < script.Text.IndexOf("function avssplice_group_", StringComparison.Ordinal));
        using var env = new ScriptEnvironment();
        using var clip = env.Eval(script.Text);
        Assert.Equal(80, clip.Info.NumFrames);
    }

    [Theory]
    [InlineData(PixelType.RGB32, false)]
    [InlineData(PixelType.YV12, false)]
    [InlineData(PixelType.RGB32, true)]
    [InlineData(PixelType.YV12, true)]
    public void RenderedMotionMatchesStaticTextIncludingFadesOpacityAndCustomCode(PixelType type, bool custom)
    {
        var p = new Project();
        p.Settings.Width = 320; p.Settings.Height = 240; p.Settings.PixelType = type;
        Edits.AddBlankClip(p, 28);
        var t = Edits.AddText(p, 3, 20, "Moving\ntext");
        t.Align = 7; t.Size = 22; t.X = 10; t.Y = 10; t.Opacity = 0.6;
        t.FadeIn = 4; t.FadeOut = 4;
        t.CustomCode = custom ? "Invert()" : "";
        Edits.EnableAnimation(t);
        Edits.SetOverlayPosition(t, 19, 180, 150);
        Edits.SetKeyframeEasing(t, 0, KeyframeEasing.Smooth);
        var options = TestSourceTools.Discover();
        var generated = ScriptGenerator.Generate(p, options);
        Assert.Empty(generated.Errors);
        using var env = new ScriptEnvironment();
        using var moving = env.Eval(generated.Text);
        using var rgb = env.Invoke("ConvertToRGB32", moving);
        var a = new byte[320 * 240 * 4]; var b = new byte[a.Length];
        var keys = t.Keyframes;
        foreach (int f in new[] { 0, 3, 4, 8, 12, 19, 22, 27 })
        {
            var pos = t.PositionAt(Math.Clamp(f - t.Start, 0, t.Length - 1));
            t.Keyframes = []; t.X = pos.X; t.Y = pos.Y;
            using var still = env.Eval(ScriptGenerator.Generate(p, options).Text);
            using var stillRgb = env.Invoke("ConvertToRGB32", still);
            rgb.CopyFrameBgra(f, a, 320 * 4); stillRgb.CopyFrameBgra(f, b, 320 * 4);
            Assert.True(a.AsSpan().SequenceEqual(b), $"Frame {f} differs");
            Assert.Equal(still.Info.NumAudioSamples, moving.Info.NumAudioSamples);
            t.Keyframes = keys;
        }
    }
}
