// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using AvsSplice.Core;
using AvsSplice.Core.Media;
using AvsSplice.Core.Model;

namespace AvsSplice.Tests;

/// <summary>
/// <see cref="Project.FirstMedia"/> backs the group clip colour and the suggested export name of
/// an unsaved project: it must skip empty clips and groups that hold only empty clips, and recurse
/// into nested groups.
/// </summary>
public class FirstMediaTests
{
    private static MediaItem Video(Project p, string id, string path)
    {
        var m = new MediaItem
        {
            Id = id, Path = path, Kind = MediaKind.Video,
            Info = new MediaInfo { HasVideo = true, Width = 4, Height = 4 },
        };
        p.Media.Add(m);
        return m;
    }

    private static Segment Group(Project p, params int[] segs)
    {
        var plan = Edits.PlanGroup(p, p.Timeline, segs, [], [], []);
        Assert.True(plan.Ok, plan.Error);
        return Edits.ApplyGroup(p, p.Timeline, plan)!;
    }

    [Fact]
    public void FirstMedia_SkipsEmptyClips_AndRecursesThroughNestedGroups()
    {
        var p = new Project();
        var m = Video(p, "m1", @"D:\clips\deep.mp4");
        Edits.AddEmptyClip(p, 10);            // 0
        Edits.AddSegment(p, m);               // 1
        Group(p, 0, 1);                       // inner group: empty + real video
        Edits.AddEmptyClip(p, 10);            // 1
        var outer = Group(p, 0, 1);           // outer group: inner group + empty
        Edits.AddEmptyClip(p, 10);            // 1 (trailing empty)

        Assert.Equal(m, p.FirstMedia());
        Assert.Equal(m, p.FirstMedia(p.FindGroup(outer.GroupId)!.Content));
    }

    [Fact]
    public void FirstMedia_IsNullWithoutRealMedia()
    {
        var p = new Project();
        Edits.AddEmptyClip(p, 10);
        var g = Group(p, 0);                  // group holding only an empty clip
        Edits.AddEmptyClip(p, 10);
        // A clip whose media was removed does not count either.
        p.Timeline.Main.Insert(0, new Segment { Id = p.NewId("s"), MediaId = "gone", Out = 9 });

        Assert.Null(p.FirstMedia());
        Assert.Null(p.FirstMedia(p.FindGroup(g.GroupId)!.Content));
    }
}
