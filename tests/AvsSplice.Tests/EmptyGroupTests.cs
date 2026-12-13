// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Reflection;
using AvsSplice.App.Controls;
using AvsSplice.Avs;
using AvsSplice.Core;
using AvsSplice.Core.Generation;
using AvsSplice.Core.Model;

namespace AvsSplice.Tests;

public class EmptyGroupTests
{
    private static Project Create(bool nested, double speed = 1, int loops = 1)
    {
        var p = new Project { Settings = new() { Width = 320, Height = 240, Fps = new(30000, 1001) } };
        p.Groups.Add(new Group { Id = "g1" });
        var clip = new Segment { Id = "s1", GroupId = "g1", In = 17, Out = 216, Speed = speed, Loops = loops };
        if (nested)
        {
            p.Groups.Add(new Group { Id = "g2", Content = new Timeline { Main = [clip] } });
            clip = new Segment { Id = "s2", GroupId = "g2", Out = clip.Length - 1 };
        }
        p.Timeline.Main = [
            new Segment { Id = "before", BlankColor = 0xFF0000, Out = 29 },
            clip,
            new Segment { Id = "after", BlankColor = 0x00FF00, Out = 39 },
        ];
        return p;
    }

    [Theory]
    [InlineData(30, 1, 150)]
    [InlineData(60, 1, 300)]
    [InlineData(30000, 1001, 150)]
    public void NewEmptyGroupUsesDefaultContentLengthAndExistingErrorPlaceholder(int num, int den, int frames)
    {
        var p = new Project { Settings = new() { Fps = new(num, den) } };
        p.Settings.DefaultImageFrames = p.Settings.Fps.FramesFor(5);
        var clip = Edits.AddEmptyGroup(p);
        var group = Assert.Single(p.Groups);
        Assert.Empty(group.Content.Main);
        Assert.Empty(p.Media);
        Assert.Equal(group.Id, clip.GroupId);
        Assert.Equal("Group 1", clip.Label);
        Assert.Equal(0, clip.In);
        Assert.Equal(frames - 1, clip.Out);
        Assert.False(clip.IsBlank);
        var generated = ScriptGenerator.Generate(p);
        Assert.Equal(frames, generated.FrameCount);
        Assert.Contains(generated.Errors, e => e.Text.Contains("has no video clips"));
        Assert.Contains("ColorBars(", generated.Text);
        Assert.Equal(frames, ScriptGenerator.GenerateGroup(p, group).FrameCount);
        Assert.Equal(clip.Out, Edits.ClampSegmentOut(p, clip, 1));
        Assert.Equal(clip.Out, Edits.SegmentOutForLength(p, clip, 1));
        Edits.AddBlankClip(p, frames, timeline: group.Content);
        Assert.Empty(ScriptGenerator.Generate(p).Errors);
        Assert.Equal(frames, ScriptGenerator.Generate(p).FrameCount);
        Assert.DoesNotContain("ColorBars(", ScriptGenerator.Generate(p).Text);
    }

    [Fact]
    public void NewEmptyGroupsInsertIntoRequestedTimelineWithUniqueNamesAndPersistThroughUndo()
    {
        var p = new Project();
        var first = Edits.AddBlankClip(p, 10);
        var last = Edits.AddBlankClip(p, 10);
        p.Settings.DefaultImageFrames = 75;
        var undo = new UndoHistory();
        undo.Checkpoint(p, "Add empty group");
        var outer = Edits.AddEmptyGroup(p, index: 1);
        var content = p.FindGroup(outer.GroupId)!.Content;
        p.Settings.DefaultImageFrames = 300;
        var inner = Edits.AddEmptyGroup(p, timeline: content);
        Assert.Equal(new[] { first, outer, last }, p.Timeline.Main);
        Assert.Same(inner, Assert.Single(content.Main));
        Assert.Equal("Group 1", outer.Label);
        Assert.Equal("Group 2", inner.Label);
        Assert.NotEqual(outer.Id, inner.Id);
        Assert.NotEqual(outer.GroupId, inner.GroupId);
        Assert.Equal(75, outer.Length);
        Assert.Equal(300, inner.Length);
        var saved = ProjectFile.Deserialize(ProjectFile.Serialize(p));
        Assert.Equal(2, saved.Groups.Count);
        Assert.Empty(saved.FindGroup(inner.GroupId)!.Content.Main);
        Assert.Contains(ScriptGenerator.Generate(saved).Errors, e => e.Text.Contains("has no video clips"));
        Assert.Empty(undo.Undo(p)!.Groups);
        Assert.Equal(2, undo.Redo(p)!.Groups.Count);
    }

    [Theory]
    [InlineData(false, 1, 1)]
    [InlineData(true, 1, 1)]
    [InlineData(false, 2, 3)]
    [InlineData(true, 2, 3)]
    public void PlaceholderPreservesParentPlacementAndReportsErrors(bool nested, double speed, int loops)
    {
        var p = Create(nested, speed, loops);
        var generated = ScriptGenerator.Generate(p);
        Assert.Equal(p.Timeline.LayoutMain().Length, generated.FrameCount);
        Assert.Contains(generated.Errors, e => e.Text.Contains("has no video clips"));
        Assert.Contains("ColorBars(", generated.Text);
        Assert.Contains(".Loop(217).AssumeFPS(30000, 1001)", generated.Text);
        Assert.Contains(".Trim(17, length=200)", generated.Text);
        Assert.DoesNotContain(generated.Warnings, e => e.Text.Contains("past the end"));
        var preview = ScriptGenerator.GenerateGroup(p, p.Groups[0]);
        Assert.Equal(217, preview.FrameCount);
        Assert.Contains(preview.Errors, e => e.Text.Contains("has no video clips"));
    }

    [Theory]
    [InlineData(TransitionKind.Dissolve)]
    [InlineData(TransitionKind.FadeInFadeOut)]
    public void EmptyGroupKeepsBoundaryTransitions(TransitionKind kind)
    {
        var p = Create(false);
        p.Timeline.Main[0].TransitionOut = new Transition { Kind = kind, Frames = 5 };
        p.Timeline.Main[1].TransitionOut = new Transition { Kind = kind, Frames = 7 };
        var generated = ScriptGenerator.Generate(p);
        Assert.Equal(p.Timeline.LayoutMain().Length, generated.FrameCount);
        Assert.Contains(kind == TransitionKind.Dissolve ? "Dissolve(" : ".FadeOut0(", generated.Text);
        Assert.NotEmpty(generated.Errors);
    }

    [Fact]
    public void RemainingTimedItemsDoNotChangeTheEmptyGroupWindow()
    {
        var p = Create(false);
        p.Groups[0].Content.Texts.Add(new TextItem { Id = "t1", Text = "Still editable", Length = 500 });
        var preview = ScriptGenerator.GenerateGroup(p, p.Groups[0]);
        Assert.Equal(217, preview.FrameCount);
        Assert.Contains("ColorBars(", preview.Text);
        Assert.Contains("Still editable", preview.Text);
        Assert.NotEmpty(preview.Errors);
    }

    [Theory]
    [InlineData(false, PixelType.RGB32)]
    [InlineData(true, PixelType.YV12)]
    [InlineData(false, PixelType.YV16)]
    [InlineData(true, PixelType.YV24)]
    public void RuntimePlaceholderHasExactFramesSilentAudioAndUnshiftedFollowingClip(bool nested, PixelType pixelType)
    {
        var p = Create(nested, speed: 2, loops: 3);
        p.Settings.PixelType = pixelType;
        var g = ScriptGenerator.Generate(p);
        using var env = new ScriptEnvironment();
        using var clip = env.Eval(CoreOnly(g.Text));
        Assert.Equal(g.FrameCount, clip.Info.NumFrames);
        Assert.Equal(p.Settings.Fps.Num * clip.Info.FpsDenominator, p.Settings.Fps.Den * clip.Info.FpsNumerator);
        Assert.Equal(p.Settings.AudioRate, clip.Info.AudioSamplesPerSecond);
        Assert.Equal(p.Settings.AudioChannels, clip.Info.NChannels);
        Assert.True(clip.IsFloatAudio);
        Assert.InRange(clip.Info.NumAudioSamples - g.FrameCount * (double)p.Settings.AudioRate * p.Settings.Fps.Den / p.Settings.Fps.Num, -2, 2);
        byte[] audio = new byte[1000 * clip.BytesPerAudioFrame];
        clip.GetAudio(50000, 1000, audio);
        Assert.All(audio, b => Assert.Equal((byte)0, b));
        using var rgb = pixelType == PixelType.RGB32 ? env.Invoke("ConvertToRGB32", clip) : env.Invoke("ConvertToRGB32", clip, ("matrix", "Rec601"));
        byte[] bars = new byte[320 * 240 * 4], following = new byte[bars.Length];
        int afterStart = p.Timeline.LayoutMain().Starts[2];
        rgb.CopyFrameBgra(afterStart - 1, bars, 320 * 4);
        rgb.CopyFrameBgra(afterStart, following, 320 * 4);
        Assert.False(bars.SequenceEqual(following));
        Assert.InRange(following[1], 250, 255);
        Assert.InRange(following[0], 0, 5);
        Assert.InRange(following[2], 0, 5);
        rgb.CopyFrameBgra(g.FrameCount - 1, following, 320 * 4);
        using var preview = env.Eval(CoreOnly(ScriptGenerator.GenerateGroup(p, p.Groups[0]).Text));
        Assert.Equal(217, preview.Info.NumFrames);
    }

    // Synthetic clips never call the decoder helpers; don't require an external source plugin.
    private static string CoreOnly(string script) => string.Join("\r\n",
        script.Split('\n').Where(line => !line.StartsWith("LoadPlugin(")));

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void TimelineTrimDoesNotMutateEmptyGroupOrStartAnEdit(int loops)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                var p = Create(false, loops: loops);
                var view = new TimelineView { Project = p };
                var selection = new TimelineSel(TimelineItemKind.Segment, 1);
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                typeof(TimelineView).GetField("_dragItem", flags)!.SetValue(view, selection);
                typeof(TimelineView).GetMethod("RememberOriginal", flags)!.Invoke(view, [selection]);
                typeof(TimelineView).GetMethod("Trim", flags)!.Invoke(view, [false, -100]);
                Assert.Equal(17, p.Timeline.Main[1].In);
                Assert.Equal(216, p.Timeline.Main[1].Out);
                Assert.Equal(loops, p.Timeline.Main[1].Loops);
                Assert.False((bool)typeof(TimelineView).GetField("_editStarted", flags)!.GetValue(view)!);
            }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)));
        if (error != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }
}
