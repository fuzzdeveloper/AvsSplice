// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using AvsSplice.Core.Model;

namespace AvsSplice.App.Controls;

/// <summary>
/// Frame-level snapping used by timeline drags and media drops. The UI owns the pixel threshold
/// and the model owns the geometry; this helper only answers "which existing edge is nearest?".
/// </summary>
internal static class TimelineSnap
{
    /// <summary>Snap distance in device-independent pixels, regardless of zoom.</summary>
    public const double Pixels = 4;

    /// <summary>
    /// Nearest candidate within <paramref name="thresholdFrames"/>, or false when none is close.
    /// An exact match always wins because distances are whole frames.
    /// </summary>
    public static bool TrySnap(int frame, IReadOnlyList<int> candidates, double thresholdFrames, out int snapped)
    {
        snapped = frame;
        double best = double.MaxValue;
        foreach (int candidate in candidates)
        {
            double distance = Math.Abs((double)candidate - frame);
            if (distance <= thresholdFrames && distance < best)
            {
                best = distance;
                snapped = candidate;
            }
        }
        return best != double.MaxValue;
    }

    /// <summary>
    /// Snaps either edge of a moving span. The nearer edge wins (a tie keeps the start edge), so
    /// dragging a clip whose end lines up with a cut does not jump needlessly.
    /// </summary>
    public static bool TrySnapSpan(int start, int length, IReadOnlyList<int> candidates,
        double thresholdFrames, out int newStart, out int snappedEdge)
    {
        newStart = start;
        snappedEdge = start;
        bool hasStart = TrySnap(start, candidates, thresholdFrames, out int startEdge);
        bool hasEnd = TrySnap(start + length, candidates, thresholdFrames, out int endEdge);
        if (!hasStart && !hasEnd) return false;

        double startDistance = hasStart ? Math.Abs((double)startEdge - start) : double.MaxValue;
        double endDistance = hasEnd ? Math.Abs((double)endEdge - (start + length)) : double.MaxValue;
        if (startDistance <= endDistance)
        {
            newStart = startEdge;
            snappedEdge = startEdge;
        }
        else
        {
            newStart = endEdge - length;
            snappedEdge = endEdge;
        }
        return true;
    }

    /// <summary>
    /// Every frame a drag can line up with: the playhead, frame 0, and both edges of every item
    /// on every visible lane. The item being dragged is left out (and its original edges removed
    /// even if the playhead or another item shares them), otherwise it would stick to itself.
    /// Returns sorted, unique frames.
    /// </summary>
    public static List<int> BuildCandidates(Timeline timeline, int playhead,
        bool showOverlays, TimelineSel exclude)
    {
        var set = new SortedSet<int>();
        void Add(int frame)
        {
            if (frame >= 0) set.Add(frame);
        }

        Add(0);
        Add(playhead);

        var (starts, _) = timeline.LayoutMain();
        for (int i = 0; i < timeline.Main.Count; i++)
        {
            if (exclude == new TimelineSel(TimelineItemKind.Segment, i)) continue;
            Add(starts[i]);
            Add(starts[i] + timeline.Main[i].Length);
        }

        if (showOverlays)
            for (int i = 0; i < timeline.Overlays.Count; i++)
            {
                if (exclude == new TimelineSel(TimelineItemKind.Overlay, i)) continue;
                Add(timeline.Overlays[i].Start);
                Add(timeline.Overlays[i].Start + timeline.Overlays[i].Length);
            }

        for (int i = 0; i < timeline.Texts.Count; i++)
        {
            if (exclude == new TimelineSel(TimelineItemKind.Text, i)) continue;
            Add(timeline.Texts[i].Start);
            Add(timeline.Texts[i].Start + timeline.Texts[i].Length);
        }

        for (int i = 0; i < timeline.Audio.Count; i++)
        {
            if (exclude == new TimelineSel(TimelineItemKind.Audio, i)) continue;
            Add(timeline.Audio[i].Start);
            Add(timeline.Audio[i].Start + timeline.Audio[i].Length);
        }

        // The dragged item's current edges are never useful targets: snapping to them would hold
        // the item still for the first few pixels of the drag (including via the playhead).
        if (ExcludeEdges(timeline, exclude) is { } edges)
        {
            set.Remove(edges.Start);
            set.Remove(edges.End);
        }

        return [.. set];
    }

    private static (int Start, int End)? ExcludeEdges(Timeline timeline, TimelineSel exclude)
    {
        switch (exclude.Kind)
        {
            case TimelineItemKind.Segment:
            {
                var (starts, _) = timeline.LayoutMain();
                if ((uint)exclude.Index >= (uint)timeline.Main.Count) return null;
                int start = starts[exclude.Index];
                return (start, start + timeline.Main[exclude.Index].Length);
            }
            case TimelineItemKind.Overlay:
                if ((uint)exclude.Index >= (uint)timeline.Overlays.Count) return null;
                return (timeline.Overlays[exclude.Index].Start, timeline.Overlays[exclude.Index].Start + timeline.Overlays[exclude.Index].Length);
            case TimelineItemKind.Text:
                if ((uint)exclude.Index >= (uint)timeline.Texts.Count) return null;
                return (timeline.Texts[exclude.Index].Start, timeline.Texts[exclude.Index].Start + timeline.Texts[exclude.Index].Length);
            case TimelineItemKind.Audio:
                if ((uint)exclude.Index >= (uint)timeline.Audio.Count) return null;
                return (timeline.Audio[exclude.Index].Start, timeline.Audio[exclude.Index].Start + timeline.Audio[exclude.Index].Length);
            default:
                return null;
        }
    }
}
