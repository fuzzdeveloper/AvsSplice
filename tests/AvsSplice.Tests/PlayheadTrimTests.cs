// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using AvsSplice.Core;
using AvsSplice.Core.Model;

namespace AvsSplice.Tests;

public class PlayheadTrimTests
{
    private static Project Video()
    {
        var p = new Project();
        p.Timeline.Main.Add(new Segment { Id = "s1", In = 10, Out = 19, BlankColor = 0 });
        p.Timeline.Main.Add(new Segment { Id = "s2", In = 20, Out = 29, BlankColor = 1 });
        p.Timeline.Main.Add(new Segment { Id = "s3", In = 30, Out = 39, BlankColor = 2 });
        return p;
    }

    [Theory]
    [InlineData(true, 15, 2, 25, 29, 15)]
    [InlineData(false, 15, 2, 20, 25, 16)]
    [InlineData(true, 10, 2, 20, 29, 20)]
    [InlineData(false, 9, 1, 10, 19, 10)]
    [InlineData(false, 0, 1, 10, 10, 1)]
    [InlineData(true, 30, 0, 0, 0, 0)]
    public void VideoRangeKeepsPlayheadFrame(bool before, int frame, int count, int start, int end, int length)
    {
        var p = Video();
        Assert.True(Edits.TrimAtPlayhead(p, frame, before, false));
        Assert.Equal(count, p.Timeline.Main.Count);
        Assert.Equal(length, p.Timeline.LayoutMain().Length);
        if (count == 0) return;
        var edge = before ? p.Timeline.Main[0] : p.Timeline.Main[^1];
        Assert.Equal(start, edge.In);
        Assert.Equal(end, edge.Out);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OptOutLeavesAllPinnedItemsUntouched(bool before)
    {
        var p = Video();
        p.Timeline.Texts.Add(new TextItem { Id = "t", Start = 0, Length = 40 });
        p.Timeline.Audio.Add(new AudioClip { Id = "a", Start = 4, In = 7, Out = 40 });
        p.Timeline.Overlays.Add(new OverlayItem { Id = "o", Start = 25, Length = 20 });
        var texts = ProjectFile.Clone(p).Timeline;
        Assert.True(Edits.TrimAtPlayhead(p, 15, before, false));
        Assert.Equal(texts.Texts[0].Start, p.Timeline.Texts[0].Start);
        Assert.Equal(texts.Texts[0].Length, p.Timeline.Texts[0].Length);
        Assert.Equal(4, p.Timeline.Audio[0].Start);
        Assert.Equal(7, p.Timeline.Audio[0].In);
        Assert.Equal(40, p.Timeline.Audio[0].Out);
        Assert.Equal(25, p.Timeline.Overlays[0].Start);
        Assert.Equal(20, p.Timeline.Overlays[0].Length);
    }

    [Fact]
    public void BeforeIncludesAllLanesAndPreservesSourceAndMotion()
    {
        var p = Video();
        p.Media.Add(new MediaItem { Id = "m", Kind = MediaKind.Video });
        var tl = p.Timeline;
        tl.Texts.Add(new TextItem { Id = "deleted", Start = 0, Length = 15 });
        var text = new TextItem { Id = "text", Start = 10, Length = 20, FadeIn = 30,
            Keyframes = [new OverlayKeyframe { Frame = 0, X = 0, Y = 0 }, new OverlayKeyframe { Frame = 10, X = 10, Y = 20 }] };
        tl.Texts.Add(text);
        tl.Texts.Add(new TextItem { Id = "later", Start = 50, Length = 10, Lane = 2 });
        var overlay = new OverlayItem { Id = "overlay", MediaId = "m", Start = 12, In = 8, Length = 20 };
        tl.Overlays.Add(overlay);
        var audio = new AudioClip { Id = "audio", Start = 5, In = 4, Out = 28, FadeOut = 100 };
        tl.Audio.Add(audio);
        var position = text.PositionAt(5);
        Assert.True(Edits.TrimAtPlayhead(p, 15, true, true));
        Assert.Equal(2, tl.Texts.Count);
        Assert.Equal(0, text.Start);
        Assert.Equal(15, text.Length);
        Assert.Equal(position, text.PositionAt(0));
        Assert.Equal(-5, text.Keyframes[0].Frame);
        Assert.Equal(15, text.FadeIn);
        Assert.Equal(35, tl.Texts[1].Start);
        Assert.Equal(2, tl.Texts[1].Lane);
        Assert.Equal(0, overlay.Start);
        Assert.Equal(11, overlay.In);
        Assert.Equal(17, overlay.Length);
        Assert.Equal(0, audio.Start);
        Assert.Equal(14, audio.In);
        Assert.Equal(28, audio.Out);
        Assert.Equal(15, audio.FadeOut);
    }

    [Fact]
    public void AfterIncludesCrossingItemsWithoutShiftingStarts()
    {
        var p = Video();
        var tl = p.Timeline;
        tl.Texts.Add(new TextItem { Id = "cross", Start = 10, Length = 20, FadeOut = 30 });
        tl.Texts.Add(new TextItem { Id = "delete", Start = 16, Length = 20 });
        tl.Overlays.Add(new OverlayItem { Id = "o", Start = 15, In = 9, Length = 20 });
        tl.Audio.Add(new AudioClip { Id = "a", Start = 5, In = 10, Out = 40 });
        Assert.True(Edits.TrimAtPlayhead(p, 15, false, true));
        var text = Assert.Single(tl.Texts);
        Assert.Equal(10, text.Start);
        Assert.Equal(6, text.Length);
        Assert.Equal(6, text.FadeOut);
        Assert.Equal(15, tl.Overlays[0].Start);
        Assert.Equal(9, tl.Overlays[0].In);
        Assert.Equal(1, tl.Overlays[0].Length);
        Assert.Equal(5, tl.Audio[0].Start);
        Assert.Equal(10, tl.Audio[0].In);
        Assert.Equal(20, tl.Audio[0].Out);
    }

    [Fact]
    public void DialogDetectionIncludesAllLanesBeforeAndOnlyDeletedAreaAfter()
    {
        var tl = new Timeline();
        Assert.False(Edits.PlayheadTrimAffectsOtherLanes(tl, 10, true));
        tl.Texts.Add(new TextItem { Start = 0, Length = 11 });
        Assert.True(Edits.PlayheadTrimAffectsOtherLanes(tl, 10, true));
        Assert.False(Edits.PlayheadTrimAffectsOtherLanes(tl, 10, false));
        tl.Audio.Add(new AudioClip { Start = 10, Out = 1 });
        Assert.True(Edits.PlayheadTrimAffectsOtherLanes(tl, 10, false));
        tl.Audio.Clear();
        tl.Overlays.Add(new OverlayItem { Start = 100, Length = 1 });
        Assert.True(Edits.PlayheadTrimAffectsOtherLanes(tl, 10, false));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OpenGroupTrimNeverChangesParent(bool before)
    {
        var p = Video();
        var content = p.Timeline;
        var group = new Group { Id = "g", Content = content };
        p.Groups.Add(group);
        p.Timeline = new Timeline();
        var clip = new Segment { Id = "parent", GroupId = "g", In = 3, Out = 25 };
        p.Timeline.Main.Add(clip);
        p.Timeline.Texts.Add(new TextItem { Id = "parentText", Start = 10, Length = 10 });
        var parentJson = ProjectFile.Serialize(p);
        Assert.True(Edits.TrimAtPlayhead(p, 15, before, true, content));
        Assert.Same(clip, Assert.Single(p.Timeline.Main));
        Assert.Equal(3, clip.In);
        Assert.Equal(25, clip.Out);
        Assert.Equal(10, Assert.Single(p.Timeline.Texts).Start);
        Assert.Single(p.Groups);
        Assert.NotEqual(parentJson, ProjectFile.Serialize(p));
    }

    [Theory]
    [InlineData(true, 3, 17)]
    [InlineData(false, 4, 8)]
    public void DissolveTrimsBothContributions(bool before, int overlap, int length)
    {
        var p = new Project();
        p.Timeline.Main.Add(new Segment { Id = "a", Out = 9, TransitionOut = new Transition { Kind = TransitionKind.Dissolve, Frames = 6 } });
        p.Timeline.Main.Add(new Segment { Id = "b", Out = 19 });
        Assert.True(Edits.TrimAtPlayhead(p, 7, before, false));
        Assert.Equal(overlap, p.Timeline.Main[0].TransitionOut!.Frames);
        Assert.Equal(length, p.Timeline.LayoutMain().Length);
        Assert.Equal(before ? 7 : 0, p.Timeline.Main[0].In);
        Assert.Equal(before ? 3 : 0, p.Timeline.Main[1].In);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PartialLoopsRetainPlaybackOrder(bool before)
    {
        var p = new Project();
        p.Timeline.Main.Add(new Segment { Id = "s", In = 10, Out = 19, Loops = 3, Volume = 0.3, CustomCode = "last" });
        Assert.True(Edits.TrimAtPlayhead(p, 15, before, false));
        Assert.Equal(before ? 15 : 16, p.Timeline.LayoutMain().Length);
        int[] frames = p.Timeline.Main.SelectMany(s => Enumerable.Range(0, s.Loops)
            .SelectMany(_ => Enumerable.Range(s.In, s.SourceLength))).ToArray();
        int[] original = Enumerable.Range(0, 3).SelectMany(_ => Enumerable.Range(10, 10)).ToArray();
        Assert.Equal(before ? original.Skip(15) : original.Take(16), frames);
        Assert.Equal(p.Timeline.Main.Count, p.Timeline.Main.Select(s => s.Id).Distinct().Count());
        Assert.All(p.Timeline.Main, s => { Assert.Equal(0.3, s.Volume); Assert.Equal("last", s.CustomCode); });
    }

    [Theory]
    [InlineData(true, 2, 14, 29, 8)]
    [InlineData(false, 2, 10, 15, 3)]
    [InlineData(true, 0.5, 11, 29, 38)]
    [InlineData(false, 0.5, 10, 10, 2)]
    public void SpeedTrimsUseNormalizedSourceFrames(bool before, double speed, int start, int end, int length)
    {
        var p = new Project();
        p.Timeline.Main.Add(new Segment { Id = "s", In = 10, Out = 29, Speed = speed });
        Assert.True(Edits.TrimAtPlayhead(p, 2, before, false));
        var s = Assert.Single(p.Timeline.Main);
        Assert.Equal(start, s.In);
        Assert.Equal(end, s.Out);
        Assert.Equal(speed, s.Speed);
        Assert.Equal(length, s.Length);
    }

    [Fact]
    public void DeletedGroupsArePrunedButSurvivingGroupContentsAreNotEdited()
    {
        var p = new Project();
        var first = new Group { Id = "first" };
        var second = new Group { Id = "second" };
        first.Content.Main.Add(new Segment { Id = "f", Out = 9 });
        second.Content.Main.Add(new Segment { Id = "s", Out = 9 });
        second.Content.Texts.Add(new TextItem { Start = 0, Length = 10 });
        p.Groups.AddRange([first, second]);
        p.Timeline.Main.Add(new Segment { Id = "a", GroupId = first.Id, Out = 9 });
        p.Timeline.Main.Add(new Segment { Id = "b", GroupId = second.Id, Out = 9 });
        Assert.True(Edits.TrimAtPlayhead(p, 15, true, true));
        Assert.Same(second, Assert.Single(p.Groups));
        Assert.Equal(5, Assert.Single(p.Timeline.Main).In);
        Assert.Equal(10, second.Content.LayoutMain().Length);
        Assert.Equal(0, second.Content.Texts[0].Start);
        Assert.Equal(10, second.Content.Texts[0].Length);
    }

    [Fact]
    public void CannotCreateMultipleReferencesToOneLoopedGroup()
    {
        var p = new Project();
        p.Timeline.Main.Add(new Segment { Id = "s", GroupId = "g", Out = 9, Loops = 3 });
        string original = ProjectFile.Serialize(p);
        Assert.False(Edits.CanTrimAtPlayhead(p, 15, true, true, out var reason));
        Assert.Contains("group repetitions", reason);
        Assert.False(Edits.TrimAtPlayhead(p, 15, true, true));
        Assert.Equal(original, ProjectFile.Serialize(p));
    }

    [Fact]
    public void NoOpDoesNotMutateAndOtherLaneOnlyTimelinesCanTrim()
    {
        var p = Video();
        string original = ProjectFile.Serialize(p);
        Assert.False(Edits.TrimAtPlayhead(p, 0, true, true));
        Assert.False(Edits.TrimAtPlayhead(p, 29, false, true));
        Assert.Equal(original, ProjectFile.Serialize(p));
        p.Timeline.Main.Clear();
        p.Timeline.Texts.Add(new TextItem { Start = 5, Length = 20 });
        Assert.False(Edits.TrimAtPlayhead(p, 10, true, false));
        Assert.True(Edits.TrimAtPlayhead(p, 10, true, true));
        Assert.Equal(0, p.Timeline.Texts[0].Start);
        Assert.Equal(15, p.Timeline.Texts[0].Length);
    }
}
