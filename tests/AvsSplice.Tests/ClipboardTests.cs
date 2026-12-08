// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using AvsSplice.Core;
using AvsSplice.Core.Generation;
using AvsSplice.Core.Model;

namespace AvsSplice.Tests;

public class ClipboardTests
{
    private const string VideoPath = @"D:\v\clip.mp4";

    private static Project Clips(params int[] lengths)
    {
        var p = new Project();
        foreach (var n in lengths) Edits.AddEmptyClip(p, n);
        return p;
    }

    private static (Project Project, MediaItem Media) VideoProject(int frames = 300, Rational? fps = null)
    {
        var p = new Project { Settings = new ProjectSettings { Fps = fps ?? Rational.Fps30 } };
        var m = new MediaItem
        {
            Id = "m1", Path = VideoPath, Kind = MediaKind.Video,
            FrameCount = frames, FrameCountFps = fps ?? Rational.Fps30,
            Info = new MediaInfo
            {
                HasVideo = true, Width = 640, Height = 480, Fps = fps ?? Rational.Fps30,
                PixelFormat = "yuv420p", HasAudio = true, AudioRate = 48000, AudioChannels = 2,
                DurationSeconds = 10,
            },
        };
        p.Media.Add(m);
        return (p, m);
    }

    private static Segment Group(Project p, params int[] segs)
    {
        var plan = Edits.PlanGroup(p, p.Timeline, segs, [], [], []);
        Assert.True(plan.Ok, plan.Error);
        return Edits.ApplyGroup(p, p.Timeline, plan)!;
    }

    private static Segment CopyPasteSegment(Project p, int index, int playhead)
    {
        var clip = Edits.CopyClip(p, p.Timeline, TimelineClipKind.Segment, index);
        return p.Timeline.Main[Edits.Paste(p, p.Timeline, clip, playhead).Index];
    }

    [Fact]
    public void PasteSegment_InsertsAfterTheClipUnderThePlayhead()
    {
        var p = Clips(10, 10, 10);
        var source = p.Timeline.Main[2];
        source.Label = "copied";
        source.TransitionOut = new Transition { Kind = TransitionKind.Dissolve, Frames = 3 };
        source.Speed = 2;
        source.CustomCode = "return last";

        var clip = Edits.CopyClip(p, p.Timeline, TimelineClipKind.Segment, 2);
        var pasted = Edits.Paste(p, p.Timeline, clip, 5); // inside clip 0

        Assert.Equal(TimelineClipKind.Segment, pasted.Kind);
        Assert.Equal(1, pasted.Index); // after clip 0
        var copy = p.Timeline.Main[1];
        Assert.Equal("copied", copy.Label);
        Assert.Equal(TransitionKind.Dissolve, copy.TransitionOut!.Kind);
        Assert.Equal(3, copy.TransitionOut.Frames);
        Assert.Equal(2, copy.Speed);
        Assert.Equal("return last", copy.CustomCode);
        Assert.Equal(source.In, copy.In);
        Assert.Equal(source.Out, copy.Out);
        Assert.NotEqual(source.Id, copy.Id);
        Assert.Equal(4, p.Timeline.Main.Count);
        Assert.Equal(10, pasted.Start); // inserted after the first 10-frame clip
    }

    [Fact]
    public void PasteSegment_AtPlayheadPastTheEnd_Appends()
    {
        var p = Clips(10, 10);
        var clip = Edits.CopyClip(p, p.Timeline, TimelineClipKind.Segment, 0);
        var pasted = Edits.Paste(p, p.Timeline, clip, 500);
        Assert.Equal(2, pasted.Index);
        Assert.Equal(20, pasted.Start);
        Assert.Equal(3, p.Timeline.Main.Count);
    }

    [Fact]
    public void CopyEmptyClip_KeepsColourAndLength()
    {
        var p = Clips(10);
        p.Timeline.Main[0].EmptyColor = 0x123456;
        var copy = CopyPasteSegment(p, 0, 0);
        Assert.True(copy.IsEmpty);
        Assert.Equal(0x123456, copy.EmptyColor);
        Assert.Equal(10, copy.Length);
    }

    [Fact]
    public void PasteGroup_DeepCopiesTheSubtreeAndNamesTheCopy()
    {
        var p = Clips(50, 50, 50);
        var nested = Group(p, 0);              // "Group 1"
        var outer = Group(p, 0, 1);            // "Group 2", contains the nested group clip
        outer.TransitionOut = new Transition { Kind = TransitionKind.FadeInFadeOut, Frames = 4 };
        outer.CustomCode = "return last";
        string outerContentBefore = ProjectFile.Serialize(new Project
        {
            Timeline = ProjectFile.Clone(p.FindGroup(outer.GroupId)!.Content),
        });
        int groupsBefore = p.Groups.Count;

        var clip = Edits.CopyClip(p, p.Timeline, TimelineClipKind.Segment, p.Timeline.Main.IndexOf(outer));
        var pasted = Edits.Paste(p, p.Timeline, clip, 0);

        Assert.Equal(TimelineClipKind.Segment, pasted.Kind);
        var copy = p.Timeline.Main[pasted.Index];
        Assert.True(copy.IsGroup);
        Assert.Equal("Group 2 copy", copy.Label);
        Assert.Equal(TransitionKind.FadeInFadeOut, copy.TransitionOut!.Kind);
        Assert.Equal("return last", copy.CustomCode);
        Assert.NotEqual(outer.Id, copy.Id);
        Assert.NotEqual(outer.GroupId, copy.GroupId);
        Assert.NotNull(p.FindGroup(copy.GroupId));
        Assert.Equal(groupsBefore + 2, p.Groups.Count); // the copied outer group and its nested one

        var copiedOuter = p.FindGroup(copy.GroupId)!;
        Assert.Equal(2, copiedOuter.Content.Main.Count);
        var copiedNestedClip = copiedOuter.Content.Main[0];
        Assert.True(copiedNestedClip.IsGroup);
        Assert.Equal("Group 1 copy", copiedNestedClip.Label);
        Assert.NotEqual(nested.GroupId, copiedNestedClip.GroupId);
        Assert.NotNull(p.FindGroup(copiedNestedClip.GroupId));
        // Original groups and their content are untouched.
        Assert.Equal(outerContentBefore, ProjectFile.Serialize(new Project
        {
            Timeline = p.FindGroup(outer.GroupId)!.Content,
        }));
        var script = ScriptGenerator.Generate(p);
        Assert.Empty(script.Errors);
        Assert.Contains("avssplice_group_group_2_copy", script.Text);

        // The pasted clip's content is a copy, not a shared reference.
        copiedOuter.Content.Main[1].Label = "edited";
        Assert.Null(p.FindGroup(outer.GroupId)!.Content.Main[1].Label);
    }

    [Fact]
    public void PasteGroupTwice_AndDuplicate_ContinueTheCopyNumbering()
    {
        var p = Clips(30);
        var original = Group(p, 0);
        Assert.Equal("Group 1", original.Label);

        var clip = Edits.CopyClip(p, p.Timeline, TimelineClipKind.Segment, 0);
        var first = Edits.Paste(p, p.Timeline, clip, 0);
        Assert.Equal("Group 1 copy", p.Timeline.Main[first.Index].Label);
        var second = Edits.Paste(p, p.Timeline, clip, 0);
        Assert.Equal("Group 1 copy2", p.Timeline.Main[second.Index].Label);

        // Duplicating a copy continues the numbering instead of adding " copy" again.
        var copiedCopy = Edits.CopyClip(p, p.Timeline, TimelineClipKind.Segment, second.Index);
        var duplicate = Edits.Duplicate(p, p.Timeline, copiedCopy, second.Index);
        Assert.Equal("Group 1 copy3", p.Timeline.Main[duplicate.Index].Label);
        Assert.Equal(second.Index + 1, duplicate.Index);
    }

    [Fact]
    public void CopyOverlay_PastesAtPlayheadOnAFreeLaneWithMotionAndCode()
    {
        var (p, media) = VideoProject();
        var o = Edits.AddOverlay(p, media, 0, 30);
        o.Keyframes.Add(new OverlayKeyframe { Frame = 0, X = 10, Y = 20, Easing = KeyframeEasing.Smooth });
        o.Keyframes.Add(new OverlayKeyframe { Frame = 10, X = 50, Y = 60 });
        o.CustomCode = "return last";
        o.Mask = OverlayMask.Alpha;

        var clip = Edits.CopyClip(p, p.Timeline, TimelineClipKind.Overlay, 0);
        Assert.Equal(TimelineClipKind.Overlay, clip.Kind);
        var pasted = Edits.Paste(p, p.Timeline, clip, 10);

        Assert.Equal(TimelineClipKind.Overlay, pasted.Kind);
        Assert.Equal(1, pasted.Index);
        Assert.Equal(10, pasted.Start);
        var copy = p.Timeline.Overlays[1];
        Assert.Equal(10, copy.Start);
        Assert.Equal(1, copy.Lane); // lane 0 is taken at the playhead
        Assert.Equal(30, copy.Length);
        Assert.Equal(2, copy.Keyframes.Count);
        Assert.Equal(50, copy.Keyframes[1].X);
        Assert.Equal(KeyframeEasing.Smooth, copy.Keyframes[0].Easing);
        Assert.Equal("return last", copy.CustomCode);
        Assert.Equal(OverlayMask.Alpha, copy.Mask);
        Assert.NotEqual(o.Id, copy.Id);
    }

    [Fact]
    public void CopyText_PastesAtPlayheadWithStyleMotionAndCode()
    {
        var p = Clips(100);
        var t = Edits.AddText(p, 5, 40, "Hello", p.Timeline);
        t.Font = "Tahoma";
        t.Size = 48;
        t.X = 100;
        t.Y = 20;
        t.CustomCode = "return last";
        t.Keyframes.Add(new OverlayKeyframe { Frame = 0, X = 100, Y = 20 });

        var clip = Edits.CopyClip(p, p.Timeline, TimelineClipKind.Text, 0);
        var pasted = Edits.Paste(p, p.Timeline, clip, 10);

        Assert.Equal(TimelineClipKind.Text, pasted.Kind);
        Assert.Equal(10, pasted.Start);
        var copy = p.Timeline.Texts[1];
        Assert.Equal(10, copy.Start);
        Assert.Equal(1, copy.Lane);
        Assert.Equal("Hello", copy.Text);
        Assert.Equal("Tahoma", copy.Font);
        Assert.Equal(48, copy.Size);
        Assert.Equal(100, copy.X);
        Assert.Equal("return last", copy.CustomCode);
        Assert.Single(copy.Keyframes);
        Assert.NotEqual(t.Id, copy.Id);
    }

    [Fact]
    public void CopyAudio_PastesAtPlayheadOnAFreeLane()
    {
        var (p, media) = VideoProject();
        var a = Edits.AddAudio(p, media, 0, 20);
        a.Volume = 0.5;
        a.MainVolume = 0.2;
        a.CustomCode = "return last";
        a.Label = "narration";

        var clip = Edits.CopyClip(p, p.Timeline, TimelineClipKind.Audio, 0);
        var pasted = Edits.Paste(p, p.Timeline, clip, 0);

        Assert.Equal(TimelineClipKind.Audio, pasted.Kind);
        var copy = p.Timeline.Audio[1];
        Assert.Equal(1, copy.Lane);
        Assert.Equal(0.5, copy.Volume);
        Assert.Equal(0.2, copy.MainVolume);
        Assert.Equal("narration", copy.Label);
        Assert.Equal("return last", copy.CustomCode);
        Assert.Equal((a.In, a.Out), (copy.In, copy.Out));
    }

    [Fact]
    public void BrokenGroupClip_IsRefusedBeforeAnythingChanges()
    {
        var p = Clips(10);
        p.Timeline.Main[0].GroupId = "gX"; // hand-edited project with no definition
        var clip = Edits.CopyClip(p, p.Timeline, TimelineClipKind.Segment, 0);

        Assert.NotNull(Edits.PasteProblem(p, clip));
        Assert.Throws<ClipboardPasteException>(() => Edits.Paste(p, p.Timeline, clip, 0));
        Assert.Single(p.Timeline.Main);
        Assert.Empty(p.Groups);
    }

    [Fact]
    public void PasteAcrossProjects_ResolvesMediaByPathNotByCollidingId()
    {
        var (source, media) = VideoProject();
        Edits.AddSegment(source, media, 10, 39);
        var clip = Edits.CopyClip(source, source.Timeline, TimelineClipKind.Segment, 0);

        var target = new Project { Settings = new ProjectSettings { Fps = Rational.Fps30 } };
        target.Media.Add(new MediaItem { Id = "m1", Path = @"D:\v\other.mp4", Kind = MediaKind.Video });
        var other = new MediaItem
        {
            Id = "m9", Path = VideoPath, Kind = MediaKind.Video, FrameCount = 300, FrameCountFps = Rational.Fps30,
            Info = media.Info,
        };
        target.Media.Add(other);

        Assert.Null(Edits.PasteProblem(target, clip));
        var pasted = Edits.Paste(target, target.Timeline, clip, 0);
        var copy = target.Timeline.Main[pasted.Index];
        Assert.Equal("m9", copy.MediaId);
        Assert.Equal((10, 39), (copy.In, copy.Out));
    }

    [Fact]
    public void PasteAcrossProjects_ReportsMissingMediaByFileName()
    {
        var (source, media) = VideoProject();
        Edits.AddSegment(source, media, 0, 29);
        var clip = Edits.CopyClip(source, source.Timeline, TimelineClipKind.Segment, 0);

        var target = new Project();
        string? problem = Edits.PasteProblem(target, clip);
        Assert.NotNull(problem);
        Assert.Contains("clip.mp4", problem);
        Assert.Contains("Import", problem);
        Assert.Throws<ClipboardPasteException>(() => Edits.Paste(target, target.Timeline, clip, 0));
        Assert.Empty(target.Timeline.Main);
    }

    [Fact]
    public void PasteAcrossFrameRates_RescalesRangesTextAndKeyframes()
    {
        var (source, media) = VideoProject(300, Rational.Fps30);
        Edits.AddSegment(source, media, 30, 59);
        var text = Edits.AddText(source, 30, 30, "rate", source.Timeline);
        text.FadeIn = 15;
        text.Keyframes.Add(new OverlayKeyframe { Frame = 0, X = 5, Y = 5 });
        text.Keyframes.Add(new OverlayKeyframe { Frame = 29, X = 50, Y = 50 });

        var segment = Edits.CopyClip(source, source.Timeline, TimelineClipKind.Segment, 0);
        var textClip = Edits.CopyClip(source, source.Timeline, TimelineClipKind.Text, 0);

        var target = new Project { Settings = new ProjectSettings { Fps = new Rational(25, 1) } };
        var targetMedia = new MediaItem
        {
            Id = "m1", Path = VideoPath, Kind = MediaKind.Video, FrameCount = 250, FrameCountFps = new Rational(25, 1),
            Info = media.Info,
        };
        target.Media.Add(targetMedia);

        var pastedSegment = Edits.Paste(target, target.Timeline, segment, 0);
        var copy = target.Timeline.Main[pastedSegment.Index];
        Assert.Equal((25, 49), (copy.In, copy.Out)); // 30 fps frames scaled by 25/30

        var pastedText = Edits.Paste(target, target.Timeline, textClip, 0);
        var copyText = target.Timeline.Texts[pastedText.Index];
        Assert.Equal(25, copyText.Length);
        Assert.Equal(12, copyText.FadeIn); // 15 × 25/30, rounded half to even
        Assert.Equal(0, copyText.Keyframes[0].Frame);
        Assert.Equal(24, copyText.Keyframes[1].Frame); // 29 × 25/30 rounded
        Assert.Equal((5, 50), (copyText.Keyframes[0].X, copyText.Keyframes[1].X));
    }

    [Fact]
    public void ClipboardIsIndependentOfLaterEdits_AndPasteDoesNotMutateIt()
    {
        var p = Clips(100);
        var t = Edits.AddText(p, 0, 20, "original");
        var clip = Edits.CopyClip(p, p.Timeline, TimelineClipKind.Text, 0);

        t.Text = "changed";
        t.Length = 5;

        var first = Edits.Paste(p, p.Timeline, clip, 0);
        var second = Edits.Paste(p, p.Timeline, clip, 50);
        Assert.Equal("original", p.Timeline.Texts[first.Index].Text);
        Assert.Equal(20, p.Timeline.Texts[first.Index].Length);
        Assert.Equal("original", p.Timeline.Texts[second.Index].Text);
        Assert.Equal(50, p.Timeline.Texts[second.Index].Start);
        Assert.NotEqual(p.Timeline.Texts[first.Index].Id, p.Timeline.Texts[second.Index].Id);
    }

    [Fact]
    public void Duplicate_PlacesTheCopyImmediatelyAfterTheSource()
    {
        var p = Clips(10, 10);
        var segment = Edits.CopyClip(p, p.Timeline, TimelineClipKind.Segment, 0);
        var pastedSegment = Edits.Duplicate(p, p.Timeline, segment, 0);
        Assert.Equal(1, pastedSegment.Index);
        Assert.Equal(10, pastedSegment.Start);

        var text = Edits.AddText(p, 20, 10, "dup");
        var textClip = Edits.CopyClip(p, p.Timeline, TimelineClipKind.Text, 0);
        var pastedText = Edits.Duplicate(p, p.Timeline, textClip, 0);
        Assert.Equal(30, p.Timeline.Texts[pastedText.Index].Start); // directly after its end
    }

    [Fact]
    public void PasteIsOneUndoStep_RestoringItemsAndGroups()
    {
        var p = Clips(30);
        var group = Group(p, 0);
        var history = new UndoHistory();
        string before = ProjectFile.Serialize(p, null);

        var clip = Edits.CopyClip(p, p.Timeline, TimelineClipKind.Segment, 0);
        history.Checkpoint(p, "Paste group");
        Edits.Paste(p, p.Timeline, clip, 0);
        Assert.Equal(2, p.Timeline.Main.Count);
        Assert.Equal(2, p.Groups.Count);

        var restored = history.Undo(p)!;
        Assert.Equal(before, ProjectFile.Serialize(restored, null));
        var redone = history.Redo(restored)!;
        Assert.Equal(2, redone.Timeline.Main.Count);
        Assert.Equal("Group 1 copy", redone.Timeline.Main[1].Label);
        Assert.Equal(2, redone.Groups.Count);
        Assert.Equal(group.GroupId, redone.Timeline.Main[0].GroupId);
    }
}
