// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using AvsSplice.Core;
using AvsSplice.Core.Generation;
using AvsSplice.Core.Media;
using AvsSplice.Core.Model;

namespace AvsSplice.Tests;

public class GroupCoreTests
{
    private static Project Clips(params int[] lengths)
    {
        var p = new Project();
        foreach (var n in lengths) Edits.AddEmptyClip(p, n);
        return p;
    }

    private static Segment Group(Project p, params int[] segs)
    {
        var plan = Edits.PlanGroup(p, p.Timeline, segs, [], [], []);
        Assert.True(plan.Ok, plan.Error);
        return Edits.ApplyGroup(p, p.Timeline, plan)!;
    }

    [Fact]
    public void Plan_RequiresAContiguousVideoRun()
    {
        var p = Clips(100, 100, 100);
        var plan = Edits.PlanGroup(p, p.Timeline, [0, 2], [], [], []);
        Assert.False(plan.Ok);
        Assert.Contains("next to each other", plan.Error);
    }

    [Fact]
    public void Plan_RequiresAVideoClip()
    {
        var p = Clips(100);
        var t = Edits.AddText(p, 0, 10, "x");
        var plan = Edits.PlanGroup(p, p.Timeline, [], [], [p.Timeline.Texts.IndexOf(t)], []);
        Assert.False(plan.Ok);
        Assert.Contains("at least one video clip", plan.Error);
    }

    [Fact]
    public void Plan_RejectsItemsOutsideTheRun()
    {
        var p = Clips(100, 100);
        Edits.AddText(p, 200, 10, "late");
        var plan = Edits.PlanGroup(p, p.Timeline, [0], [], [0], []);
        Assert.False(plan.Ok);
        Assert.Contains("outside the selected video range", plan.Error);
    }

    [Fact]
    public void Apply_RebasesHeadTrimsAndTransfersTheTransition()
    {
        var p = Clips(50, 100, 100);                         // group starts at frame 50
        var audioMedia = new MediaItem
        {
            Id = "m1", Path = @"D:\a.wav", Kind = MediaKind.Audio,
            Info = new MediaInfo { HasAudio = true, AudioRate = 48000, AudioChannels = 2, DurationSeconds = 10 },
        };
        p.Media.Add(audioMedia);
        var text = Edits.AddText(p, 20, 60, "hello");        // 20..79 -> 50..79
        var box = Edits.AddBox(p, 20, 60);                   // 20..79 -> 50..79
        var audio = Edits.AddAudio(p, audioMedia, 0, 60);    // 0..59 -> In 50, 50..59
        p.Timeline.Main[2].TransitionOut = new Transition { Kind = TransitionKind.Dissolve, Frames = 7 };

        int parentLength = p.Timeline.LayoutMain().Length;
        var plan = Edits.PlanGroup(p, p.Timeline, [1, 2], [p.Timeline.Overlays.IndexOf(box)],
            [p.Timeline.Texts.IndexOf(text)], [p.Timeline.Audio.IndexOf(audio)]);
        Assert.True(plan.Ok, plan.Error);
        Assert.Equal(50, plan.Start);
        Assert.Equal(200, plan.Length);
        Assert.Contains(plan.Warnings, w => w.Contains("Text") && w.Contains("trimmed to the group start"));
        Assert.Contains(plan.Warnings, w => w.Contains("Overlay") && w.Contains("trimmed to the group start"));
        Assert.Contains(plan.Warnings, w => w.Contains("Audio clip") && w.Contains("trimmed to the group start"));

        var clip = Edits.ApplyGroup(p, p.Timeline, plan)!;
        Assert.Equal(parentLength, p.Timeline.LayoutMain().Length);
        Assert.True(clip.IsGroup);
        Assert.Equal("", clip.MediaId);
        Assert.Equal(0, clip.In);
        Assert.Equal(199, clip.Out);
        Assert.NotNull(clip.TransitionOut);
        Assert.Equal(TransitionKind.Dissolve, clip.TransitionOut!.Kind);
        Assert.Equal(parentLength - 50, p.Timeline.LayoutMain().Length - plan.Start);

        var g = p.FindGroup(clip.GroupId)!;
        Assert.Equal(2, g.Content.Main.Count);
        Assert.Null(g.Content.Main[^1].TransitionOut);
        Assert.Equal(0, g.Content.Main[0].In); // untouched source range

        var gt = Assert.Single(g.Content.Texts);
        Assert.Equal((0, 30), (gt.Start, gt.Length));
        var go = Assert.Single(g.Content.Overlays);
        Assert.Equal((0, 30), (go.Start, go.Length));
        var ga = Assert.Single(g.Content.Audio);
        Assert.Equal((0, 50, 10), (ga.Start, ga.In, ga.Length));
        Assert.Empty(p.Timeline.Texts);
        Assert.Empty(p.Timeline.Overlays);
        Assert.Empty(p.Timeline.Audio);
    }

    [Fact]
    public void Apply_TrimsItemsPastTheTailToTheGroupEnd()
    {
        var p = Clips(50, 100, 100);                          // group [1..2] = frames 50..249 (200 frames)
        var audioMedia = new MediaItem
        {
            Id = "m1", Path = @"D:.wav", Kind = MediaKind.Audio,
            Info = new MediaInfo { HasAudio = true, AudioRate = 48000, AudioChannels = 2, DurationSeconds = 10 },
        };
        p.Media.Add(audioMedia);
        var text = Edits.AddText(p, 200, 100, "long");       // 200..299 -> local 150..199
        var box = Edits.AddBox(p, 240, 20);                  // 240..259 -> local 190..199
        var audio = Edits.AddAudio(p, audioMedia, 200, 100); // 200..299 -> local 150..199
        text.FadeOut = 80;
        text.FadeIn = 20;

        var plan = Edits.PlanGroup(p, p.Timeline, [1, 2], [p.Timeline.Overlays.IndexOf(box)],
            [p.Timeline.Texts.IndexOf(text)], [p.Timeline.Audio.IndexOf(audio)]);
        Assert.True(plan.Ok, plan.Error);
        Assert.Equal(200, plan.Length);
        Assert.Contains(plan.Warnings, w => w.Contains("Text") && w.Contains("trimmed to the group end"));
        Assert.Contains(plan.Warnings, w => w.Contains("Overlay") && w.Contains("trimmed to the group end"));
        Assert.Contains(plan.Warnings, w => w.Contains("Audio clip") && w.Contains("trimmed to the group end"));

        var clip = Edits.ApplyGroup(p, p.Timeline, plan)!;
        var g = p.FindGroup(clip.GroupId)!;
        Assert.Equal(199, g.Content.LayoutMain().Length - 1);

        var gt = Assert.Single(g.Content.Texts);
        Assert.Equal((150, 50), (gt.Start, gt.Length));
        Assert.Equal((20, 50), (gt.FadeIn, gt.FadeOut));     // fades clamp to the trimmed length
        var go = Assert.Single(g.Content.Overlays);
        Assert.Equal((190, 10), (go.Start, go.Length));
        var ga = Assert.Single(g.Content.Audio);
        Assert.Equal((150, 0, 50), (ga.Start, ga.In, ga.Length));
        Assert.Equal(199, ga.End);
    }

    [Fact]
    public void Ungroup_RestoresTheContentAndTransition()
    {
        var p = Clips(100, 100, 100);
        p.Timeline.Main[1].TransitionOut = new Transition { Kind = TransitionKind.FadeInFadeOut, Frames = 5 };
        var t = Edits.AddText(p, 100, 100, "inside");
        var plan = Edits.PlanGroup(p, p.Timeline, [0, 1], [], [p.Timeline.Texts.IndexOf(t)], []);
        var clip = Edits.ApplyGroup(p, p.Timeline, plan)!;
        int before = p.Timeline.LayoutMain().Length;

        Assert.True(Edits.CanUngroup(p, clip, out _));
        Assert.True(Edits.Ungroup(p, p.Timeline, clip));
        Assert.Equal(3, p.Timeline.Main.Count);
        Assert.Empty(p.Groups);
        // The clip's transition is now on the restored last segment.
        Assert.Equal(TransitionKind.FadeInFadeOut, p.Timeline.Main[1].TransitionOut!.Kind);
        Assert.Equal(before, p.Timeline.LayoutMain().Length);
        var restored = Assert.Single(p.Timeline.Texts);
        Assert.Equal((100, 100), (restored.Start, restored.Length));
    }

    [Fact]
    public void Ungroup_RefusesATrimmedOrSpedGroupClip()
    {
        var p = Clips(100, 100);
        var clip = Group(p, 0, 1);
        clip.Out = 149;
        Assert.False(Edits.CanUngroup(p, clip, out var why));
        Assert.Contains("trimmed", why);
        // Says which Out to type, not "the full length" (which is off by one).
        Assert.Contains("Out to 199", why);
        clip.In = 0;
        clip.Out = 199;
        clip.Speed = 2;
        Assert.False(Edits.CanUngroup(p, clip, out why));
        Assert.Contains("speed", why);
    }

    [Fact]
    public void NestedGroups_KeepIdsUniqueAndAreReachable()
    {
        var p = Clips(100, 100, 100);
        var outer = Group(p, 0, 1);
        var innerPlan = Edits.PlanGroup(p, p.FindGroup(outer.GroupId)!.Content, [0, 1], [], [], []);
        Assert.True(innerPlan.Ok, innerPlan.Error);
        var inner = Edits.ApplyGroup(p, p.FindGroup(outer.GroupId)!.Content, innerPlan)!;

        Assert.Equal(2, p.Groups.Count);
        Assert.NotEqual(outer.GroupId, inner.GroupId);
        Assert.Equal(inner.GroupId, p.FindGroup(outer.GroupId)!.Content.Main[0].GroupId);
        var ids = new HashSet<string>();
        foreach (var tl in p.AllTimelines())
            foreach (var id in tl.Main.Select(s => s.Id).Concat(tl.Texts.Select(t => t.Id))
                         .Concat(tl.Audio.Select(a => a.Id)).Concat(tl.Overlays.Select(o => o.Id)))
                Assert.True(ids.Add(id), "duplicate id " + id);
        Assert.All(p.Groups, g => Assert.True(ids.Add(g.Id)));
    }

    [Fact]
    public void DeleteGroupClip_DropsTheDefinition()
    {
        var p = Clips(100, 100, 100);
        var clip = Group(p, 0, 1);
        Assert.Single(p.Groups);
        Edits.DeleteSegment(p, p.Timeline, p.Timeline.Main.IndexOf(clip));
        Assert.Single(p.Timeline.Main);
        Assert.Empty(p.Groups);
    }

    [Fact]
    public void ApplySettings_SscalesGroupContentAndClipWindow()
    {
        var p = Clips(100, 100, 100);
        var clip = Group(p, 0, 1); // content length 200, clip Out 199
        var s = p.Settings.Clone();
        s.Fps = new Rational(60, 1); // 30 -> 60
        Edits.ApplySettings(p, s);
        var g = p.FindGroup(clip.GroupId)!;
        Assert.Equal(200, g.Content.Main[0].Out + 1);
        Assert.Equal(400, g.Content.LayoutMain().Length);
        Assert.Equal(399, clip.Out);
        Assert.Equal(400, clip.SourceLength);
    }

    [Fact]
    public void RemoveMedia_KeepsGroupsWhoseVideoLaneBecomesEmpty()
    {
        var p = new Project();
        var m = new MediaItem
        {
            Id = "m1", Path = @"D:.mp4", Kind = MediaKind.Video,
            Info = new MediaInfo { HasVideo = true, Width = 320, Height = 240, Fps = new Rational(30, 1), DurationSeconds = 5 },
        };
        p.Media.Add(m);
        Edits.AddSegment(p, m);
        Edits.AddSegment(p, m);
        var plan = Edits.PlanGroup(p, p.Timeline, [0, 1], [], [], []);
        Assert.True(plan.Ok, plan.Error);
        var clip = Edits.ApplyGroup(p, p.Timeline, plan)!;
        int inBefore = clip.In, outBefore = clip.Out;
        Assert.Single(p.Groups);

        Edits.RemoveMedia(p, m);
        var g = Assert.Single(p.Groups);
        Assert.Empty(g.Content.Main);
        var groupClip = Assert.Single(p.Timeline.Main);
        Assert.Equal(g.Id, groupClip.GroupId);
        Assert.Equal(inBefore, groupClip.In);
        Assert.Equal(outBefore, groupClip.Out);

        // A parent timeline containing an empty group is an error, but the group stays editable.
        var full = ScriptGenerator.Generate(p);
        Assert.Equal(groupClip.Length, full.FrameCount);
        Assert.Contains("ColorBars(", full.Text);
        Assert.Contains(full.Errors, e => e.Text.Contains("has no video clips"));

        var preview = ScriptGenerator.GenerateGroup(p, g);
        Assert.Equal(outBefore + 1, preview.FrameCount);
        Assert.Contains("ColorBars(", preview.Text);
        Assert.Contains(preview.Errors, e => e.Text.Contains("has no video clips"));
    }

    [Fact]
    public void RemoveMedia_KeepsNestedEmptyGroupsAndTheirParentClips()
    {
        var p = new Project();
        var m = new MediaItem
        {
            Id = "m1", Path = @"D:.mp4", Kind = MediaKind.Video,
            Info = new MediaInfo { HasVideo = true, Width = 320, Height = 240, Fps = new Rational(30, 1), DurationSeconds = 5 },
        };
        p.Media.Add(m);
        Edits.AddSegment(p, m);
        Edits.AddSegment(p, m);
        var inner = Group(p, 0, 1);
        var outer = Group(p, 0);
        var innerId = inner.GroupId!;
        var outerId = outer.GroupId!;
        int innerOut = inner.Out, outerOut = outer.Out;

        Edits.RemoveMedia(p, m);

        Assert.Equal(2, p.Groups.Count);
        Assert.Empty(p.FindGroup(innerId)!.Content.Main);
        var outerContent = p.FindGroup(outerId)!.Content;
        var innerClip = Assert.Single(outerContent.Main);
        Assert.Equal(innerId, innerClip.GroupId);
        Assert.Equal(innerOut, innerClip.Out);
        var outerClip = Assert.Single(p.Timeline.Main);
        Assert.Equal(outerId, outerClip.GroupId);
        Assert.Equal(outerOut, outerClip.Out);

        Assert.Contains(ScriptGenerator.GenerateGroup(p, p.FindGroup(outerId)!).Errors,
            e => e.Text.Contains("has no video clips"));
        Assert.Contains(ScriptGenerator.GenerateGroup(p, p.FindGroup(innerId)!).Errors,
            e => e.Text.Contains("has no video clips"));
    }

    [Fact]
    public void ProjectFile_RoundTripsGroups()
    {
        var p = Clips(100, 100, 100);
        var clip = Group(p, 0, 1);
        clip.Label = "Intro";
        p.FindGroup(clip.GroupId)!.Content.FadeOutFrames = 12;

        string json = ProjectFile.Serialize(p);
        Assert.Contains("\"groups\"", json);
        Assert.Contains("\"groupId\"", json);
        Assert.DoesNotContain("\"name\"", json); // groups carry no name of their own any more
        var q = ProjectFile.Deserialize(json);
        var g = Assert.Single(q.Groups);
        Assert.Equal(12, g.Content.FadeOutFrames);
        Assert.Equal(g.Id, q.Timeline.Main[0].GroupId);
        Assert.Equal(200, q.Timeline.Main[0].SourceLength);
        Assert.Equal("Intro", q.Timeline.Main[0].Label);
        Assert.Equal("Intro", q.GroupLabel(g));
    }

    [Fact]
    public void Grouping_SeedsAUniqueLabel()
    {
        var p = Clips(100, 100, 100, 100);
        var first = Group(p, 0);
        Assert.Equal("Group 1", first.Label);
        Assert.Equal("Group 1", p.GroupLabel(p.FindGroup(first.GroupId)));

        // A second group never starts out with a name already in use.
        var second = Group(p, 1);
        Assert.Equal("Group 2", second.Label);

        // Renaming frees the old name again: the number is picked fresh, not counted up.
        first.Label = "Intro";
        var third = Group(p, 1);
        Assert.Equal("Group 1", third.Label);
        Assert.Equal(new[] { "Intro", "Group 2", "Group 1" }, new[] { first.Label, second.Label, third.Label });

        // An unlabelled group clip shows a plain fallback, not an internal id.
        second.Label = null;
        Assert.Equal("Group", p.ClipName(second));
        Assert.Equal("Group", p.GroupLabel(p.FindGroup(second.GroupId)));
    }

    [Fact]
    public void ProjectFile_MigratesALegacyGroupNameIntoTheClipLabel()
    {
        var p = Clips(100, 100);
        var clip = Group(p, 0, 1);
        var g = p.FindGroup(clip.GroupId)!;
        clip.Label = null;
        string json = ProjectFile.Serialize(p);
        // What an older file looks like: the group carries its name.
        const string NL = "\n      ";
        const string LEGACY_NAME = "\"name\": \"Intro\"";
        json = json.Replace("\"id\": \"" + g.Id + "\"", "\"id\": \"" + g.Id + "\"," + NL + LEGACY_NAME);
        Assert.Contains("\"name\": \"Intro\"", json);

        var q = ProjectFile.Deserialize(json);
        var migrated = Assert.Single(q.Timeline.Main);
        Assert.Equal("Intro", migrated.Label);
        Assert.Equal("Intro", q.GroupLabel(Assert.Single(q.Groups)));

        // A clip that already has a label keeps it.
        clip.Label = "Mine";
        string again = ProjectFile.Serialize(p);
        again = again.Replace("\"id\": \"" + g.Id + "\"", "\"id\": \"" + g.Id + "\"," + NL + LEGACY_NAME);
        Assert.Equal("Mine", Assert.Single(ProjectFile.Deserialize(again).Timeline.Main).Label);
    }

    [Fact]
    public void Plan_NamesAMediaOverlayByItsFile()
    {
        var p = Clips(100);
        var m = new MediaItem
        {
            Id = "m1", Path = @"D:\heart.png", Kind = MediaKind.Image,
            Info = new MediaInfo { HasVideo = true, Width = 10, Height = 10 },
        };
        p.Media.Add(m);
        var ov = Edits.AddOverlay(p, m, 300, lane: 0);
        var plan = Edits.PlanGroup(p, p.Timeline, [0], [p.Timeline.Overlays.IndexOf(ov)], [], []);
        Assert.False(plan.Ok);
        Assert.Contains("heart.png", plan.Error);
        Assert.DoesNotContain(ov.Id, plan.Error);
    }
}

public class GroupGeneratorTests
{
    private static Project TwoClips()
    {
        var p = new Project();
        Edits.AddEmptyClip(p, 100);
        Edits.AddEmptyClip(p, 100);
        Edits.AddEmptyClip(p, 100);
        p.Timeline.Main[0].TransitionOut = new Transition { Kind = TransitionKind.Dissolve, Frames = 10 };
        return p;
    }

    private static Segment Group(Project p, Timeline tl, params int[] segs)
    {
        var plan = Edits.PlanGroup(p, tl, segs, [], [], []);
        Assert.True(plan.Ok, plan.Error);
        return Edits.ApplyGroup(p, tl, plan)!;
    }

    private static Project VideoProject()
    {
        var p = new Project();
        for (int i = 1; i <= 2; i++)
            p.Media.Add(new MediaItem
            {
                Id = "m" + i, Path = $@"D:\clip{i}.mp4", Kind = MediaKind.Video,
                Info = new MediaInfo
                {
                    HasVideo = true, Width = 320, Height = 240, Fps = new Rational(30, 1),
                    DurationSeconds = 5, HasAudio = true, AudioRate = 48000, AudioChannels = 2,
                },
            });
        Edits.AddSegment(p, p.Media[0]);
        Edits.AddSegment(p, p.Media[1]);
        return p;
    }

    [Fact]
    public void EmitsAGroupFunctionAndCallsItAsOneClip()
    {
        var p = TwoClips();                                  // 100 + 90 + 100 = 290 frames
        var plan = Edits.PlanGroup(p, p.Timeline, [0, 1], [], [], []);
        Assert.True(plan.Ok, plan.Error);
        Assert.Equal(190, plan.Length);
        var clip = Edits.ApplyGroup(p, p.Timeline, plan)!;
        var g = ScriptGenerator.Generate(p);

        Assert.Empty(g.Errors);
        Assert.Contains("function avssplice_group_group_1() {", g.Text);
        Assert.Contains("avssplice_seg_1 = avssplice_group_group_1().Trim(0, length=190)", g.Text);
        Assert.Contains("\r\navssplice_seg_1 ++ avssplice_seg_2\r\n", g.Text);
        Assert.Equal(290, g.FrameCount);
        Assert.Equal(p.Timeline.LayoutMain().Length, g.FrameCount);
        // The dissolve inside the group stays inside; it shortens the group's own output.
        Assert.Equal(190, p.FindGroup(clip.GroupId)!.Content.LayoutMain().Length);
    }

    [Fact]
    public void GroupPreviewScriptOnlyContainsThatGroup()
    {
        var p = TwoClips();
        var plan = Edits.PlanGroup(p, p.Timeline, [0, 1], [], [], []);
        var clip = Edits.ApplyGroup(p, p.Timeline, plan)!;
        var g = ScriptGenerator.GenerateGroup(p, p.FindGroup(clip.GroupId)!);

        Assert.Empty(g.Errors);
        Assert.Contains("function avssplice_group_group_1() {", g.Text);
        Assert.EndsWith("return avssplice_group_group_1()\r\n", g.Text);
        Assert.DoesNotContain("avssplice_seg_3 = avssplice_group_group_1()", g.Text);
        Assert.Equal(190, g.FrameCount);
        Assert.Equal(p.FindGroup(clip.GroupId)!.Content.LayoutMain().Length, g.FrameCount);
    }

    [Fact]
    public void NestedGroups_EmitInnerFunctionsFirst()
    {
        var p = TwoClips();
        var outer = Group(p, p.Timeline, 0, 1);
        var outerContent = p.FindGroup(outer.GroupId)!.Content;
        var inner = Group(p, outerContent, 0, 1);
        var g = ScriptGenerator.Generate(p);

        Assert.Empty(g.Errors);
        int innerAt = g.Text.IndexOf("function avssplice_group_group_2()", StringComparison.Ordinal);
        int outerAt = g.Text.IndexOf("function avssplice_group_group_1()", StringComparison.Ordinal);
        Assert.True(innerAt >= 0 && outerAt > innerAt, "inner group must be defined before the outer one calls it");
        Assert.Contains("avssplice_group_group_2().Trim(0, length=190)", g.Text);
        Assert.Contains("avssplice_seg_1 = avssplice_group_group_1().Trim(0, length=190)", g.Text);
        Assert.Equal(290, g.FrameCount);
        _ = inner;
    }

    [Fact]
    public void GroupProblems_CarryTheGroupNameAndVariable()
    {
        var p = TwoClips();
        var plan = Edits.PlanGroup(p, p.Timeline, [0, 1], [], [], []);
        var clip = Edits.ApplyGroup(p, p.Timeline, plan)!;
        var content = p.FindGroup(clip.GroupId)!.Content;
        Edits.AddText(p, 180, 100, "overhang", content); // group content is 190 frames

        var g = ScriptGenerator.Generate(p);
        var w = Assert.Single(g.Warnings);
        Assert.Equal("Group 1", w.Group);
        Assert.Equal("avssplice_txt_1", w.Variable);
        Assert.StartsWith("group \"Group 1\" › avssplice_txt_1: ", w.Describe());
        Assert.Contains("cut off at the end of the video", w.Text);
    }

    [Fact]
    public void GroupClipTrim_ChangesTheParentLengthNotTheContent()
    {
        var p = TwoClips();
        var plan = Edits.PlanGroup(p, p.Timeline, [0, 1], [], [], []);
        var clip = Edits.ApplyGroup(p, p.Timeline, plan)!;
        clip.In = 10;
        clip.Out = 99;

        var g = ScriptGenerator.Generate(p);
        Assert.Empty(g.Errors);
        Assert.Contains("avssplice_seg_1 = avssplice_group_group_1().Trim(10, length=90)", g.Text);
        Assert.Equal(90 + 100, g.FrameCount);
        Assert.Equal(190, p.FindGroup(clip.GroupId)!.Content.LayoutMain().Length);
    }


    [Fact]
    public void GroupFunctions_TakeTheirMediaAsParameters()
    {
        var p = VideoProject();
        var audio = new MediaItem
        {
            Id = "m3", Path = @"D:\music.wav", Kind = MediaKind.Audio,
            Info = new MediaInfo { HasAudio = true, AudioRate = 48000, AudioChannels = 2, DurationSeconds = 5 },
        };
        p.Media.Add(audio);
        var clip = Group(p, p.Timeline, 0, 1);
        var content = p.FindGroup(clip.GroupId)!.Content;
        Edits.AddAudio(p, audio, 0, 100, timeline: content);

        var g = ScriptGenerator.Generate(p);
        Assert.Empty(g.Errors);
        // AviSynth top-level variables are not visible inside functions, so the group takes
        // every clip it needs (video and audio) as a parameter.
        Assert.Contains("function avssplice_group_group_1(clip avssplice_video_clip1, clip avssplice_video_clip2, clip avssplice_audio_music) {", g.Text);
        // A lone clip is written as a bare statement (it becomes `last`).
        Assert.Contains("\r\navssplice_group_group_1(avssplice_video_clip1, avssplice_video_clip2, avssplice_audio_music).Trim(0, length=300)  # seg 1", g.Text);
        Assert.Contains("avssplice_audio_music = ", g.Text);
        Assert.Equal(300, g.FrameCount);

        var preview = ScriptGenerator.GenerateGroup(p, p.FindGroup(clip.GroupId)!);
        Assert.Empty(preview.Errors);
        Assert.EndsWith("return avssplice_group_group_1(avssplice_video_clip1, avssplice_video_clip2, avssplice_audio_music)\r\n", preview.Text);
    }

    [Fact]
    public void NestedGroupFunctions_PassTheMediaTheyUse()
    {
        var p = VideoProject();
        var outer = Group(p, p.Timeline, 0, 1);
        var content = p.FindGroup(outer.GroupId)!.Content;
        Group(p, content, 0);

        var g = ScriptGenerator.Generate(p);
        Assert.Empty(g.Errors);
        Assert.Contains("function avssplice_group_group_2(clip avssplice_video_clip1) {", g.Text);
        Assert.Contains("function avssplice_group_group_1(clip avssplice_video_clip1, clip avssplice_video_clip2) {", g.Text);
        Assert.Contains("avssplice_group_group_2(avssplice_video_clip1).Trim(0, length=150)", g.Text);
        Assert.Contains("\r\navssplice_group_group_1(avssplice_video_clip1, avssplice_video_clip2).Trim(0, length=300)  # seg 1", g.Text);
        Assert.Equal(300, g.FrameCount);
    }

    [Fact]
    public void MissingGroup_IsAnError()
    {
        var p = TwoClips();
        p.Timeline.Main.Insert(1, new Segment { Id = "x", GroupId = "nope", Out = 9 });
        var g = ScriptGenerator.Generate(p);
        Assert.Contains(g.Errors, e => e.Text.Contains("missing group"));
    }

    [Fact]
    public void GroupLabel_DrivesFunctionName_AndEnforcesUniqueness()
    {
        var p = TwoClips();
        var a = Group(p, p.Timeline, 0);
        var b = Group(p, p.Timeline, 1);

        Assert.True(Edits.ValidateGroupLabel(p, a, "Title Screen!", out _));
        a.Label = "Title Screen!";

        // Same sanitized identifier (case/punctuation differences) is rejected.
        Assert.False(Edits.ValidateGroupLabel(p, b, "title_screen", out var err));
        Assert.Contains("avssplice_group_title_screen", err);
        Assert.False(Edits.ValidateGroupLabel(p, b, "   ", out _));
        Assert.False(Edits.ValidateGroupLabel(p, b, "!!!", out _));
        // Keeping own label (even with different casing/punctuation) is allowed.
        Assert.True(Edits.ValidateGroupLabel(p, a, "Title-Screen", out _));

        // NextGroupLabel skips labels whose sanitized form collides (e.g. "Group-1" vs "Group 1").
        b.Label = "Group-1";
        Assert.Equal("Group 2", Edits.NextGroupLabel(p));

        var g = ScriptGenerator.Generate(p);
        Assert.Empty(g.Errors);
        Assert.Contains("function avssplice_group_title_screen() {", g.Text);
        Assert.Contains("function avssplice_group_group_1() {", g.Text);
    }

    [Fact]
    public void ProjectLoad_ForciblyRenamesDuplicateOrBlankGroupLabels()
    {
        var p = TwoClips();
        var a = Group(p, p.Timeline, 0);
        var b = Group(p, p.Timeline, 1);
        a.Label = "Intro";
        b.Label = "intro"; // hand-edited duplicate
        string json = ProjectFile.Serialize(p);

        var loaded = ProjectFile.Deserialize(json);
        Assert.Equal("Intro", loaded.Timeline.Main[0].Label);
        Assert.Equal("Group 1", loaded.Timeline.Main[1].Label);

        // Blank label is also repaired on load.
        loaded.Timeline.Main[0].Label = null;
        var loaded2 = ProjectFile.Deserialize(ProjectFile.Serialize(loaded));
        Assert.Equal("Group 2", loaded2.Timeline.Main[0].Label);
        Assert.Equal("Group 1", loaded2.Timeline.Main[1].Label);
    }
}
