// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using AvsSplice.App.Controls;
using AvsSplice.Core.Model;

namespace AvsSplice.Tests;

/// <summary>
/// Timeline snapping is a pure frame-level calculation in front of the existing drag code:
/// nearest edge inside a pixel-derived threshold, either edge of a moving span, and the list of
/// edges the playhead/drag can line up with (excluding the item being dragged).
/// </summary>
public class TimelineSnapTests
{
    [Fact]
    public void TrySnap_PicksTheNearestCandidateInsideTheThreshold()
    {
        int[] candidates = [10, 20, 100];

        Assert.True(TimelineSnap.TrySnap(23, candidates, 8, out int snapped));
        Assert.Equal(20, snapped);

        Assert.True(TimelineSnap.TrySnap(97, candidates, 8, out snapped));
        Assert.Equal(100, snapped);
    }

    [Fact]
    public void TrySnap_LeavesTheFrameAloneWhenNothingIsClose()
    {
        int[] candidates = [10, 20, 100];

        Assert.False(TimelineSnap.TrySnap(30, candidates, 8, out int snapped));
        Assert.Equal(30, snapped);
        Assert.False(TimelineSnap.TrySnap(0, [], 8, out _));
    }

    [Fact]
    public void TrySnap_ExactMatchAlwaysWinsEvenAtSubFrameThresholds()
    {
        int[] candidates = [42, 100];

        Assert.True(TimelineSnap.TrySnap(42, candidates, 0.1, out int snapped));
        Assert.Equal(42, snapped);
    }

    [Fact]
    public void TrySnapSpan_SnapsTheStartEdge()
    {
        int[] candidates = [50, 200];

        Assert.True(TimelineSnap.TrySnapSpan(48, 10, candidates, 3, out int newStart, out int edge));
        Assert.Equal(50, newStart);
        Assert.Equal(50, edge);
    }

    [Fact]
    public void TrySnapSpan_SnapsTheEndEdgeByMovingTheStart()
    {
        int[] candidates = [112];

        Assert.True(TimelineSnap.TrySnapSpan(100, 10, candidates, 3, out int newStart, out int edge));
        Assert.Equal(102, newStart); // end 110 snaps to 112
        Assert.Equal(112, edge);
    }

    [Fact]
    public void TrySnapSpan_KeepsTheStartEdgeOnATie()
    {
        int[] candidates = [50, 60];

        // Start 52 is 2 frames from 50; end 62 is 2 frames from 60.
        Assert.True(TimelineSnap.TrySnapSpan(52, 10, candidates, 3, out int newStart, out int edge));
        Assert.Equal(50, newStart);
        Assert.Equal(50, edge);
    }

    [Fact]
    public void TrySnapSpan_DoesNothingWhenNeitherEdgeIsClose()
    {
        int[] candidates = [10, 20];

        Assert.False(TimelineSnap.TrySnapSpan(100, 10, candidates, 3, out int newStart, out _));
        Assert.Equal(100, newStart);
    }

    [Fact]
    public void BuildCandidates_ContainsEveryEdgeAndThePlayheadSortedAndUnique()
    {
        var timeline = SampleTimeline();

        var candidates = TimelineSnap.BuildCandidates(timeline, playhead: 75,
            showOverlays: true, TimelineSel.None);

        Assert.Equal([0, 30, 40, 50, 65, 75, 100, 120, 130, 150, 200, 210], candidates);
        Assert.Equal(candidates.OrderBy(f => f), candidates);
    }

    [Fact]
    public void BuildCandidates_LeavesOutTheItemBeingDragged()
    {
        var timeline = SampleTimeline();

        var candidates = TimelineSnap.BuildCandidates(timeline, playhead: 0,
            showOverlays: true, new TimelineSel(TimelineItemKind.Text, 1));

        Assert.DoesNotContain(120, candidates);
        Assert.DoesNotContain(130, candidates);
        Assert.Contains(200, candidates); // the overlay is still a snap target
    }

    [Fact]
    public void BuildCandidates_LeavesOutHiddenOverlays()
    {
        var timeline = SampleTimeline();

        var candidates = TimelineSnap.BuildCandidates(timeline, playhead: 0,
            showOverlays: false, TimelineSel.None);

        Assert.DoesNotContain(200, candidates);
        Assert.DoesNotContain(210, candidates);
        Assert.DoesNotContain(30, candidates); // overlay edges are not snap targets while hidden
    }

    [Fact]
    public void BuildCandidates_RemovesTheDraggedItemsEdgeEvenWhenThePlayheadSharesIt()
    {
        var timeline = SampleTimeline();

        // Text t1 starts at 40 and the playhead is parked there; that would be a sticky no-op
        // snap for the first pixels of a drag, so the item's own edge is removed.
        var candidates = TimelineSnap.BuildCandidates(timeline, playhead: 40,
            showOverlays: true, new TimelineSel(TimelineItemKind.Text, 0));

        Assert.DoesNotContain(40, candidates);
        Assert.Contains(75, TimelineSnap.BuildCandidates(timeline, playhead: 75,
            showOverlays: true, TimelineSel.None));
    }

    private static Timeline SampleTimeline()
    {
        var timeline = new Timeline();
        // main: 0..99 and 100..149 (gapless)
        timeline.Main.Add(new Segment { Id = "s1", In = 0, Out = 99 });
        timeline.Main.Add(new Segment { Id = "s2", In = 0, Out = 49 });
        // overlay at 30..49, text at 40..49, audio at 50..64
        timeline.Overlays.Add(new OverlayItem { Id = "o1", Start = 30, Length = 20 });
        timeline.Texts.Add(new TextItem { Id = "t1", Start = 40, Length = 10 });
        timeline.Audio.Add(new AudioClip { Id = "a1", Start = 50, In = 0, Out = 14 });
        // a second text and overlay further out, used by the exclusion tests
        timeline.Texts.Add(new TextItem { Id = "t2", Start = 120, Length = 10 });
        timeline.Overlays.Add(new OverlayItem { Id = "o2", Start = 200, Length = 10 });
        return timeline;
    }
}
