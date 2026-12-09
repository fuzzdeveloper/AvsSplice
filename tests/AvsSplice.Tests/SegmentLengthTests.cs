// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using AvsSplice.Core;
using AvsSplice.Core.Model;

namespace AvsSplice.Tests;

public class SegmentLengthTests
{
    [Theory]
    [InlineData(1, 1, 40, 49, 40)]
    [InlineData(0.5, 1, 1, 10, 2)]
    [InlineData(0.5, 1, 7, 13, 8)]
    [InlineData(2, 1, 1, 10, 1)]
    [InlineData(3, 1, 1, 11, 1)]
    [InlineData(2, 1, 7, 22, 7)]
    [InlineData(0.4, 3, 19, 11, 15)]
    [InlineData(1, 3, 10, 12, 9)]
    [InlineData(1, 3, 11, 13, 12)]
    [InlineData(0.5, 2, int.MaxValue, 99, 360)]
    public void LengthUsesClosestSourceWindowAndPreservesProperties(double speed, int loops, int requested, int expectedOut, int expectedLength)
    {
        foreach (bool group in new[] { false, true })
        {
            var (p, seg) = Create(group, speed, loops);
            seg.Out = Edits.SegmentOutForLength(p, seg, requested);
            Assert.Equal(expectedOut, seg.Out);
            Assert.Equal(expectedLength, seg.Length);
            Assert.Equal(10, seg.In);
            Assert.Equal(speed, seg.Speed);
            Assert.Equal(loops, seg.Loops);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OutClampsToSourceAndCannotProduceZeroTimelineFrames(bool group)
    {
        var (p, seg) = Create(group, 10, 2);
        seg.Out = Edits.ClampSegmentOut(p, seg, 0);
        Assert.Equal(14, seg.Out); // Five source frames round up to one per play.
        Assert.Equal(2, seg.Length);
        seg.Out = Edits.ClampSegmentOut(p, seg, int.MaxValue);
        Assert.Equal(99, seg.Out);
        Assert.Equal(18, seg.Length);
        Assert.Equal(seg.Out, Edits.SegmentOutForLength(p, seg, 0));
        Assert.Equal(seg.Out, Edits.SegmentOutForLength(p, seg, -1));
    }

    [Fact]
    public void UnboundedSourcesStillHavePositiveRepresentableDurations()
    {
        var p = new Project();
        foreach (double speed in new[] { 0.001, 0.5, 1, 3, 1000 })
        foreach (int loops in new[] { 1, 100_000 })
        {
            var seg = new Segment { In = 10, Out = 9999, Speed = speed, Loops = loops };
            seg.Out = Edits.SegmentOutForLength(p, seg, int.MaxValue);
            Assert.InRange(seg.Length, 1, int.MaxValue);
            Assert.True(seg.Out >= seg.In);
            seg.Out = Edits.SegmentOutForLength(p, seg, 1);
            Assert.InRange(seg.Length, 1, int.MaxValue);
        }
    }

    [Fact]
    public void EmptyGroupCannotGrowPastItsMissingContent()
    {
        var p = new Project();
        var group = new Group { Id = "g1" };
        p.Groups.Add(group);
        var seg = new Segment { GroupId = group.Id, Out = 0 };
        Assert.Equal(0, Edits.SegmentOutForLength(p, seg, 100));
        Assert.Equal(0, Edits.ClampSegmentOut(p, seg, 100));
    }

    private static (Project, Segment) Create(bool group, double speed, int loops)
    {
        var p = new Project();
        var seg = new Segment { In = 10, Out = 29, Speed = speed, Loops = loops };
        if (group)
        {
            var definition = new Group { Id = "g1" };
            definition.Content.Main.Add(new Segment { Out = 99 });
            p.Groups.Add(definition);
            seg.GroupId = definition.Id;
        }
        else
        {
            var media = new MediaItem { Id = "m1", FrameCount = 100, FrameCountFps = p.Settings.Fps };
            p.Media.Add(media);
            seg.MediaId = media.Id;
        }
        return (p, seg);
    }
}
