// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using AvsSplice.Avs;
using AvsSplice.Core;
using AvsSplice.Core.Generation;
using AvsSplice.Core.Model;
using Xunit.Abstractions;

namespace AvsSplice.Tests;

/// <summary>Overlay motion keyframes: model, edits, generation and the rendered positions.</summary>
public class AnimationTests(ITestOutputHelper output)
{
    private static GeneratorOptions Opts => TestSourceTools.Discover();

    private static OverlayKeyframe K(int frame, int x, int y, KeyframeEasing e = KeyframeEasing.Linear) =>
        new() { Frame = frame, X = x, Y = y, Easing = e };

    /// <summary>A black main track of <paramref name="frames"/> frames and one white box.</summary>
    private static (Project P, OverlayItem Box) BoxProject(int frames = 60, int start = 0, int? length = null,
        int w = 320, int h = 240, PixelType pt = PixelType.YV12)
    {
        var p = new Project();
        p.Settings.Width = w;
        p.Settings.Height = h;
        p.Settings.PixelType = pt;
        Edits.AddEmptyClip(p, frames);
        var box = Edits.AddBox(p, start, length ?? frames - start, 20, 20, 0xFFFFFF);
        return (p, box);
    }

    // ---- interpolation ----------------------------------------------------------------

    [Fact]
    public void Ease_HitsTheEndpointsAndShapesTheMove()
    {
        foreach (var e in Enum.GetValues<KeyframeEasing>())
        {
            Assert.Equal(100, OverlayMotion.Ease(10, 10, 30, 100, 300, e));
            Assert.Equal(300, OverlayMotion.Ease(30, 10, 30, 100, 300, e));
        }
        Assert.Equal(200, OverlayMotion.Ease(20, 10, 30, 100, 300, KeyframeEasing.Linear));
        Assert.Equal(150, OverlayMotion.Ease(20, 10, 30, 100, 300, KeyframeEasing.EaseIn));    // p² = 1/4
        Assert.Equal(250, OverlayMotion.Ease(20, 10, 30, 100, 300, KeyframeEasing.EaseOut));   // p(2-p) = 3/4
        Assert.Equal(200, OverlayMotion.Ease(20, 10, 30, 100, 300, KeyframeEasing.Smooth));    // symmetric
        Assert.True(OverlayMotion.Ease(12, 10, 30, 100, 300, KeyframeEasing.Smooth) < OverlayMotion.Ease(12, 10, 30, 100, 300, KeyframeEasing.Linear));
        // Halves round up (towards +infinity), the same as Floor(v + 0.5) in the script.
        Assert.Equal(1, OverlayMotion.Ease(1, 0, 2, 0, 1, KeyframeEasing.Linear));
        Assert.Equal(0, OverlayMotion.Ease(1, 0, 2, 0, -1, KeyframeEasing.Linear));
    }

    [Fact]
    public void At_HoldsBeforeAndAfterAndUsesEachMovesEasing()
    {
        var keys = new List<OverlayKeyframe> { K(10, 0, 0, KeyframeEasing.EaseIn), K(20, 100, 50), K(30, 100, 50), K(40, 0, 0) };
        Assert.Equal((0, 0), OverlayMotion.At(keys, -5));
        Assert.Equal((0, 0), OverlayMotion.At(keys, 10));
        Assert.Equal((25, 13), OverlayMotion.At(keys, 15));     // ease in: 1/4 of the way (12.5 rounds up)
        Assert.Equal((100, 50), OverlayMotion.At(keys, 25));    // hold
        Assert.Equal((50, 25), OverlayMotion.At(keys, 35));     // linear
        Assert.Equal((0, 0), OverlayMotion.At(keys, 99));
    }

    // ---- edits ----------------------------------------------------------------------------

    [Fact]
    public void EnablingAnchorsTheCurrentPosition_AndEditsRecordKeyframes()
    {
        var (_, o) = BoxProject();
        o.X = 10; o.Y = 20;
        Assert.True(Edits.EnableAnimation(o));
        Assert.Equal([(0, 10, 20)], o.Keyframes.Select(k => (k.Frame, k.X, k.Y)));
        Assert.False(Edits.EnableAnimation(o));

        Assert.True(Edits.SetOverlayPosition(o, 30, 110, 20));
        Assert.Equal((60, 20), o.PositionAt(15));              // moving from the anchor
        Assert.Equal((10, 20), (o.X, o.Y));                     // the static position is untouched
        Assert.False(Edits.SetOverlayPosition(o, 30, 110, 20)); // unchanged
        Assert.True(Edits.SetOverlayPosition(o, 30, 120, 20));  // updates in place
        Assert.Equal(2, o.Keyframes.Count);

        // Outside the overlay nothing is recorded.
        Assert.False(Edits.CanSetOverlayPositionAt(o, 60));
        Assert.False(Edits.SetOverlayPosition(o, 60, 0, 0));
        Assert.False(Edits.SetOverlayPosition(o, -1, 0, 0));

        // A new keyframe inherits the easing of the move it splits.
        Assert.True(Edits.SetKeyframeEasing(o, 5, KeyframeEasing.Smooth));
        Assert.True(Edits.SetOverlayPosition(o, 10, 50, 50));
        Assert.Equal([KeyframeEasing.Smooth, KeyframeEasing.Smooth, KeyframeEasing.Linear], o.Keyframes.Select(k => k.Easing));
        Assert.Equal([0, 10, 30], o.Keyframes.Select(k => k.Frame));
    }

    [Fact]
    public void AddKeyframe_HoldsTheCurrentPosition()
    {
        var (_, o) = BoxProject();
        Edits.EnableAnimation(o);
        Edits.SetOverlayPosition(o, 40, 200, 0);
        var before = o.PositionAt(20);
        Assert.True(Edits.AddKeyframe(o, 20));
        Assert.False(Edits.AddKeyframe(o, 20));
        Assert.False(Edits.AddKeyframe(o, 60));
        Assert.Equal(before, o.PositionAt(20));
        Assert.Equal((before.X, before.Y), (Edits.KeyframeAt(o, 20)!.X, Edits.KeyframeAt(o, 20)!.Y));
        // Now "stay, then move": edit the end keyframe back to the hold position.
        Edits.SetOverlayPosition(o, 40, before.X, before.Y);
        Assert.Equal(before, o.PositionAt(30));
    }

    [Fact]
    public void Navigation_VisitsOnlyKeyframesInsideTheOverlay()
    {
        var (_, o) = BoxProject();
        o.Keyframes = [K(-10, 0, 0), K(0, 1, 1), K(20, 2, 2), K(59, 3, 3), K(80, 4, 4)];
        Assert.Equal([0, 20, 59], Edits.VisibleKeyframes(o).Select(k => k.Frame));
        Assert.Null(Edits.PreviousKeyframe(o, 0));
        Assert.Equal(0, Edits.PreviousKeyframe(o, 20));
        Assert.Equal(20, Edits.NextKeyframe(o, 0));
        Assert.Equal(59, Edits.NextKeyframe(o, 30));
        Assert.Null(Edits.NextKeyframe(o, 59));
    }

    [Fact]
    public void RemoveClearsKeyframesAndKeepsTheShownPosition_EnableStartsClean()
    {
        var (_, o) = BoxProject();
        o.X = 5; o.Y = 5;
        Edits.EnableAnimation(o);
        Edits.SetOverlayPosition(o, 40, 205, 5);
        Assert.True(Edits.RemoveAnimation(o, 20));
        Assert.False(o.IsAnimated);
        Assert.Empty(o.Keyframes);
        Assert.Equal((105, 5), (o.X, o.Y));                     // where it was at the playhead
        Assert.False(Edits.RemoveAnimation(o, 20));

        Assert.True(Edits.EnableAnimation(o));                  // starts again from the current position
        Assert.Equal([(0, 105, 5)], o.Keyframes.Select(k => (k.Frame, k.X, k.Y)));
    }

    [Fact]
    public void DeletingTheLastKeyframe_TurnsAnimationOffInPlace()
    {
        var (_, o) = BoxProject();
        Edits.EnableAnimation(o);
        Edits.SetOverlayPosition(o, 30, 100, 50);
        Assert.True(Edits.DeleteKeyframe(o, 0));
        Assert.False(Edits.DeleteKeyframe(o, 0));
        Assert.True(o.IsAnimated);
        Assert.Equal((100, 50), o.PositionAt(0));               // the remaining keyframe holds
        Assert.True(Edits.DeleteKeyframe(o, 30));
        Assert.False(o.IsAnimated);
        Assert.Equal((100, 50), (o.X, o.Y));
    }

    [Fact]
    public void TrimmingTheStart_KeepsTheMotionFixedOnTheTimeline()
    {
        var (_, o) = BoxProject(100, 10, 80);
        Edits.EnableAnimation(o);
        Edits.SetOverlayPosition(o, 40, 200, 100);
        Edits.SetOverlayPosition(o, 79, 0, 0);
        var absolute = Enumerable.Range(10, 80).ToDictionary(f => f, f => o.PositionAt(f - o.Start));

        Edits.TrimOverlayStart(o, 30, 60);                       // drag the start edge right
        Assert.Equal(-20, o.Keyframes[0].Frame);                 // the anchor is now hidden, not lost
        foreach (int f in Enumerable.Range(30, 60)) Assert.Equal(absolute[f], o.PositionAt(f - o.Start));
        Assert.Equal([20, 59], Edits.VisibleKeyframes(o).Select(k => k.Frame));

        Edits.TrimOverlayStart(o, 10, 80);                       // and back: nothing changed
        foreach (int f in Enumerable.Range(10, 80)) Assert.Equal(absolute[f], o.PositionAt(f - o.Start));

        o.Start += 5;                                            // moving the overlay moves its motion
        Assert.Equal(absolute[50], o.PositionAt(50 + 5 - o.Start));
    }

    [Fact]
    public void Grouping_KeepsTheMotionFixedOnTheTimeline()
    {
        var p = new Project();
        Edits.AddEmptyClip(p, 50);
        Edits.AddEmptyClip(p, 100);
        var o = Edits.AddBox(p, 20, 80, 20, 20, 0xFFFFFF);       // starts 30 frames before the second clip
        Edits.EnableAnimation(o);
        Edits.SetOverlayPosition(o, 79, 300, 0);
        var absolute = Enumerable.Range(50, 50).ToDictionary(f => f, f => o.PositionAt(f - o.Start));

        var plan = Edits.PlanGroup(p, p.Timeline, [1], [0], [], []);
        Assert.True(plan.Ok, plan.Error);
        var clip = Edits.ApplyGroup(p, p.Timeline, plan)!;
        var moved = p.FindGroup(clip.GroupId)!.Content.Overlays.Single();
        Assert.Equal(0, moved.Start);
        foreach (int f in Enumerable.Range(50, 50)) Assert.Equal(absolute[f], moved.PositionAt(f - 50));
    }

    [Fact]
    public void FpsChange_RescalesKeyframes()
    {
        var (p, o) = BoxProject(100);
        Edits.EnableAnimation(o);
        Edits.SetOverlayPosition(o, 30, 100, 0);
        Edits.SetOverlayPosition(o, 31, 100, 50);
        var s = p.Settings.Clone();
        s.Fps = new Rational(p.Settings.Fps.Num * 2, p.Settings.Fps.Den);
        Edits.ApplySettings(p, s);
        Assert.Equal([0, 60, 62], o.Keyframes.Select(k => k.Frame));
        s = p.Settings.Clone();
        s.Fps = new Rational(p.Settings.Fps.Num, p.Settings.Fps.Den * 10);   // a tenth: 60 and 62 collide
        Edits.ApplySettings(p, s);
        Assert.Equal([0, 6], o.Keyframes.Select(k => k.Frame));
        Assert.Equal((100, 50), (o.Keyframes[1].X, o.Keyframes[1].Y));    // the later one wins
    }

    [Fact]
    public void Json_RoundTripsKeyframes_AndNormalisesHandEditedOnes()
    {
        var (p, o) = BoxProject();
        Edits.EnableAnimation(o);
        Edits.SetOverlayPosition(o, 30, 100, 50);
        Edits.SetKeyframeEasing(o, 0, KeyframeEasing.EaseOut);
        var json = ProjectFile.Serialize(p);
        Assert.Contains("\"easeOut\"", json);
        var back = ProjectFile.Deserialize(json).Timeline.Overlays.Single();
        Assert.True(back.IsAnimated);
        Assert.Equal(o.Keyframes.Select(k => (k.Frame, k.X, k.Y, k.Easing)), back.Keyframes.Select(k => (k.Frame, k.X, k.Y, k.Easing)));

        // Unsorted / duplicate frames in a hand-edited file; older files have no keyframes at all.
        string edited = json.Replace("\"keyframes\": [", "\"keyframes\": [ { \"frame\": 30, \"x\": 1, \"y\": 2 }, { \"frame\": 5, \"x\": 3, \"y\": 4 },");
        var fixedUp = ProjectFile.Deserialize(edited).Timeline.Overlays.Single();
        Assert.Equal([0, 5, 30], fixedUp.Keyframes.Select(k => k.Frame));
        Assert.Equal((100, 50), (fixedUp.Keyframes[2].X, fixedUp.Keyframes[2].Y));
        var node = System.Text.Json.Nodes.JsonNode.Parse(json)!;
        var ov = node["timeline"]!["overlays"]![0]!.AsObject();
        ov.Remove("keyframes");
        string old = node.ToJsonString();
        Assert.DoesNotContain("keyframes", old);
        var fromOld = ProjectFile.Deserialize(old).Timeline.Overlays.Single();
        Assert.False(fromOld.IsAnimated);
        Assert.Empty(fromOld.Keyframes);

        // A static overlay (never animated, or animation removed) writes nothing about it.
        Edits.RemoveAnimation(o);
        string plain = ProjectFile.Serialize(p);
        Assert.DoesNotContain("keyframes", plain, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("animat", plain, StringComparison.OrdinalIgnoreCase);
    }

    // ---- generation -------------------------------------------------------------------

    [Fact]
    public void StaticOverlays_KeepTheExistingScript()
    {
        var (p, o) = BoxProject();
        o.X = 10; o.Y = 20;
        string plain = ScriptGenerator.Generate(p, Opts).Text;
        Assert.DoesNotContain("Animate(", plain);

        Edits.EnableAnimation(o);                                // one keyframe = a fixed position
        Assert.Equal(plain, ScriptGenerator.Generate(p, Opts).Text);
        Edits.SetOverlayPosition(o, 30, 100, 20);
        Edits.RemoveAnimation(o);                                // removed: back to the static script
        Assert.Equal(plain, ScriptGenerator.Generate(p, Opts).Text);

        Edits.EnableAnimation(o);
        o.Length = 1;                                            // one frame: no Animate
        string one = ScriptGenerator.Generate(p, Opts).Text;
        Assert.DoesNotContain("Animate(", one);
        Assert.Contains("x=10, y=20", one);
    }

    [Fact]
    public void AnimatedOverlays_GetAMotionHelperAndOneAnimateCall()
    {
        var (p, o) = BoxProject();
        o.Label = "Logo";
        Edits.EnableAnimation(o);
        Edits.SetOverlayPosition(o, 30, 100, 0);
        Edits.SetKeyframeEasing(o, 0, KeyframeEasing.Smooth);
        o.FadeIn = 5;
        var blur = Edits.AddBlur(p, 0, 60, 40, 40, 0, 0);
        Edits.EnableAnimation(blur);
        Edits.SetOverlayPosition(blur, 59, 280, 200);
        var g = ScriptGenerator.Generate(p, Opts);
        output.WriteLine(g.Text);
        Assert.Empty(g.Errors);
        string s = g.Text;
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(s, @"function avssplice_ease\("));
        Assert.Contains("function avssplice_ov_motion_1(clip c, float t, clip pic, clip mask) {", s);
        Assert.Contains("x = f <= 0 ? 0 : f < 30 ? avssplice_ease(f, 0, 30, 0, 100, 3) : 100", s);
        Assert.Contains("    y = 0\r\n", s);
        Assert.Contains("#   0: (0, 0) smooth", s);
        Assert.Contains("avssplice_ov_1 = Animate(last.Trim(0, length=60), 0, 59, \"avssplice_ov_motion_1\", 0.0, avssplice_ov_pic_1, avssplice_ov_mask_1, 59.0, avssplice_ov_pic_1, avssplice_ov_mask_1)", s);
        Assert.Contains("function avssplice_ov_motion_2(clip c, float t) {", s);
        Assert.Contains("avssplice_ov_2 = Animate(last.Trim(0, length=60), 0, 59, \"avssplice_ov_motion_2\", 0.0, 59.0)", s);
        Assert.True(s.IndexOf("function avssplice_ov_motion_1", StringComparison.Ordinal) < s.IndexOf("avssplice_ov_1 = Animate(", StringComparison.Ordinal));
    }

    [Fact]
    public void MotionHelpersInGroups_HaveUniqueNamesAndComeBeforeTheGroupFunctions()
    {
        var p = new Project();
        Edits.AddEmptyClip(p, 50);
        Edits.AddEmptyClip(p, 50);
        var inner = Edits.AddBox(p, 50, 50, 20, 20, 0xFFFFFF);
        Edits.EnableAnimation(inner);
        Edits.SetOverlayPosition(inner, 49, 100, 0);
        var plan = Edits.PlanGroup(p, p.Timeline, [1], [0], [], []);
        Assert.True(plan.Ok, plan.Error);
        Edits.ApplyGroup(p, p.Timeline, plan);
        var outer = Edits.AddBox(p, 0, 50, 20, 20, 0xFFFFFF);     // overlay 1 at the top level too
        Edits.EnableAnimation(outer);
        Edits.SetOverlayPosition(outer, 49, 0, 100);
        var g = ScriptGenerator.Generate(p, Opts);
        output.WriteLine(g.Text);
        Assert.Empty(g.Errors);
        Assert.Contains("function avssplice_ov_motion_1(", g.Text);
        Assert.Contains("function avssplice_ov_motion_2(", g.Text);
        Assert.Contains("in group \"Group 1\"", g.Text);
        Assert.True(g.Text.IndexOf("function avssplice_ov_motion_2(", StringComparison.Ordinal)
                    < g.Text.IndexOf("function avssplice_group_", StringComparison.Ordinal));

        using var env = new ScriptEnvironment();
        using var clip = env.Eval(g.Text);
        Assert.Equal(100, clip.Info.NumFrames);
    }

    // ---- rendering ------------------------------------------------------------------------

    /// <summary>Top-left corner of the bright pixels in a frame, or null when there are none.</summary>
    private static (int X, int Y)? Bright(Clip rgb, int frame, byte[] buf)
    {
        int w = rgb.Info.Width, h = rgb.Info.Height;
        rgb.CopyFrameBgra(frame, buf, w * 4);
        int minX = int.MaxValue, minY = int.MaxValue;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                if (buf[y * w * 4 + x * 4 + 1] > 128) { minX = Math.Min(minX, x); minY = Math.Min(minY, y); }
        return minX == int.MaxValue ? null : (minX, minY);
    }

    [Theory]
    [InlineData(PixelType.YV12)]
    [InlineData(PixelType.RGB32)]
    public void RenderedBox_IsWherePositionAtSaysOnEveryFrame(PixelType pt)
    {
        var (p, o) = BoxProject(130, 5, 120, pt: pt);
        o.Keyframes =
        [
            K(-7, -40, 3, KeyframeEasing.EaseIn),  // hidden, partly off screen
            K(17, 101, 33, KeyframeEasing.Smooth),
            K(50, 7, 211, KeyframeEasing.EaseOut),
            K(51, 290, 211),                        // a jump
            K(77, 290, 211, KeyframeEasing.EaseIn), // hold
            K(119, 13, 0),
        ];
        var g = ScriptGenerator.Generate(p, Opts);
        output.WriteLine(g.Text);
        Assert.Empty(g.Errors);
        using var env = new ScriptEnvironment();
        using var src = env.Eval(g.Text);
        using var rgb = env.Invoke("ConvertToRGB32", src);
        Assert.Equal(130, rgb.Info.NumFrames);
        var buf = new byte[rgb.Info.Width * rgb.Info.Height * 4];
        Assert.Null(Bright(rgb, 4, buf));
        Assert.Null(Bright(rgb, 125, buf));
        for (int f = 0; f < 120; f++)
        {
            var (x, y) = o.PositionAt(f);
            (int, int)? expected = x + 20 <= 0 || y + 20 <= 0 ? null : (Math.Max(0, x), Math.Max(0, y));
            Assert.Equal(expected, Bright(rgb, 5 + f, buf));
        }
    }

    [Fact]
    public void AnimatedBlur_SamplesWhereTheBoxIs_AndMatchesAStaticBlurAtEachKeyframe()
    {
        // Stripes everywhere, so a blur shows wherever it is.
        var p = new Project();
        p.Settings.Width = 320;
        p.Settings.Height = 240;
        Edits.AddEmptyClip(p, 40);
        for (int i = 0; i < 40; i++) Edits.AddBox(p, 0, 40, 4, 240, 0xFFFFFF, lane: 0).X = i * 8;
        var blur = Edits.AddBlur(p, 0, 40, 61, 51, 0, 0, lane: 1);
        blur.Keyframes = [K(0, -21, 31), K(20, 131, 95, KeyframeEasing.Smooth), K(39, 290, 200)];   // in, across and out of frame
        var g = ScriptGenerator.Generate(p, Opts);
        output.WriteLine(g.Text);
        Assert.Empty(g.Errors);

        using var env = new ScriptEnvironment();
        using var animated = env.Eval(g.Text);
        var a = new byte[320 * 240 * 4];
        var b = new byte[320 * 240 * 4];
        using var aRgb = env.Invoke("ConvertToRGB32", animated);
        foreach (int f in new[] { 0, 7, 20, 33, 39 })
        {
            var (x, y) = blur.PositionAt(f);
            var still = new Project { Settings = p.Settings, Media = p.Media, Timeline = new Timeline
            {
                Main = p.Timeline.Main,
                Overlays = p.Timeline.Overlays.Where(o => o != blur).Append(new OverlayItem
                {
                    Id = "still", Kind = OverlayKind.Blur, Start = 0, Length = 40, Lane = blur.Lane,
                    Width = 61, Height = 51, X = x, Y = y,
                }).ToList(),
            } };
            using var s = env.Eval(ScriptGenerator.Generate(still, Opts).Text);
            using var sRgb = env.Invoke("ConvertToRGB32", s);
            aRgb.CopyFrameBgra(f, a, 320 * 4);
            sRgb.CopyFrameBgra(f, b, 320 * 4);
            Assert.True(a.AsSpan().SequenceEqual(b), $"frame {f} at ({x}, {y}) differs from a static blur there");
        }
    }

    [Fact]
    public void AnimatedImageOverlay_WithFadesAndCustomCode_RendersAndKeepsTheAudio()
    {
        var (p, o) = BoxProject(60, 10, 40);
        o.FadeIn = 10;
        o.FadeOut = 10;
        o.CustomCode = "Subtitle(String(FrameCount()))";   // sees the whole item
        Edits.EnableAnimation(o);
        Edits.SetOverlayPosition(o, 39, 200, 150);
        var g = ScriptGenerator.Generate(p, Opts);
        output.WriteLine(g.Text);
        Assert.Empty(g.Errors);
        using var env = new ScriptEnvironment();
        using var clip = env.Eval(g.Text);
        Assert.Contains("Animate(", g.Text);
        var keys = o.Keyframes;
        o.Keyframes = [];
        using var still = env.Eval(ScriptGenerator.Generate(p, Opts).Text);
        Assert.Equal(still.Info.NumFrames, clip.Info.NumFrames);
        Assert.Equal(still.Info.NumAudioSamples, clip.Info.NumAudioSamples);
        using var rgb = env.Invoke("ConvertToRGB32", clip);
        var buf = new byte[320 * 240 * 4];
        o.Keyframes = keys;
        var (x, y) = o.PositionAt(15);
        Assert.Equal((x, y), Bright(rgb, 25, buf));
        Assert.NotEqual(o.PositionAt(0), o.PositionAt(15));
    }
}
