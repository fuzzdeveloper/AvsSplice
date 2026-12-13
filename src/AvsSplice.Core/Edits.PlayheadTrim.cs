// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using AvsSplice.Core.Model;

namespace AvsSplice.Core;

public static partial class Edits
{
    /// <summary>Whether other lanes are affected if included in this playhead trim.</summary>
    public static bool PlayheadTrimAffectsOtherLanes(Timeline tl, int frame, bool before) => before
        ? tl.Overlays.Count + tl.Texts.Count + tl.Audio.Count > 0
        : tl.Overlays.Any(o => o.End > frame) || tl.Texts.Any(t => t.End > frame) || tl.Audio.Any(a => a.End > frame);

    /// <summary>Validates a trim before checkpointing. The playhead frame is retained.</summary>
    public static bool CanTrimAtPlayhead(Project p, int frame, bool before, bool includeOtherLanes,
        out string? reason, Timeline? timeline = null)
    {
        var tl = timeline ?? p.Timeline;
        reason = null;
        if (frame < 0 || (before && frame == 0))
        {
            reason = "Nothing to trim here.";
            return false;
        }
        var (starts, _) = tl.LayoutMain();
        bool changes = includeOtherLanes && PlayheadTrimAffectsOtherLanes(tl, frame, before);
        for (int i = 0; i < tl.Main.Count; i++)
        {
            var s = tl.Main[i];
            int lo = before ? Math.Clamp(frame - starts[i], 0, s.Length) : 0;
            int hi = before ? s.Length : (int)Math.Clamp((long)frame + 1 - starts[i], 0, s.Length);
            if (lo == 0 && hi == s.Length) continue;
            changes = true;
            if (lo < hi && s.IsGroup && s.Loops > 1 && SliceSegment(s, lo, hi).Count > 1)
            {
                reason = "A trim across group repetitions needs separate group clips. Open the group or reset its Loop to 1 first.";
                return false;
            }
            if (lo < hi && SliceSegment(s, lo, hi).Any(part => part.Length < 1))
            {
                reason = "The trim would leave less than one source frame at this speed. Move the playhead slightly.";
                return false;
            }
        }
        if (!changes) reason = "Nothing to trim here.";
        return changes;
    }

    /// <summary>
    /// Deletes frames before (exclusive) or after (exclusive) the playhead. Before trims rebase
    /// included lanes to zero; excluded pinned lanes are untouched. Only the supplied timeline
    /// is edited, including when it is an open group's content. Speed trims round to source frames.
    /// </summary>
    public static bool TrimAtPlayhead(Project p, int frame, bool before, bool includeOtherLanes,
        Timeline? timeline = null)
    {
        var tl = timeline ?? p.Timeline;
        if (!CanTrimAtPlayhead(p, frame, before, includeOtherLanes, out _, tl)) return false;
        var (starts, _) = tl.LayoutMain();
        var main = new List<Segment>();
        var originalIndices = new List<int>();
        for (int i = 0; i < tl.Main.Count; i++)
        {
            var s = tl.Main[i];
            int lo = before ? Math.Clamp(frame - starts[i], 0, s.Length) : 0;
            int hi = before ? s.Length : (int)Math.Clamp((long)frame + 1 - starts[i], 0, s.Length);
            if (lo >= hi) continue;
            var parts = lo == 0 && hi == s.Length ? new List<Segment> { s } : SliceSegment(s, lo, hi);
            for (int k = 0; k < parts.Count; k++)
            {
                parts[k].Id = k == 0 ? s.Id : p.NewId("s");
                if (k < parts.Count - 1) parts[k].TransitionOut = null;
                main.Add(parts[k]);
                originalIndices.Add(i);
            }
        }
        // Keep only the surviving portion of each dissolve, using the original layout rather
        // than hit testing (both clips contribute inside an overlap).
        for (int i = 0; i < main.Count; i++)
        {
            if (i == main.Count - 1) { main[i].TransitionOut = null; continue; }
            if (main[i].TransitionOut is not { Kind: TransitionKind.Dissolve } t) continue;
            int original = originalIndices[i];
            int overlapStart = starts[originalIndices[i + 1]];
            int overlapEnd = starts[original] + tl.Main[original].Length;
            int overlap = before ? overlapEnd - Math.Max(frame, overlapStart)
                : (int)(Math.Min((long)frame + 1, overlapEnd) - overlapStart);
            overlap = Math.Clamp(overlap, 0, Math.Max(0, Math.Min(main[i].Length, main[i + 1].Length)));
            main[i].TransitionOut = overlap > 0 ? new Transition { Kind = t.Kind, Frames = overlap } : null;
        }
        tl.Main = main;
        if (includeOtherLanes)
        {
            if (before)
            {
                tl.Overlays.RemoveAll(o => o.End < frame);
                tl.Texts.RemoveAll(t => t.End < frame);
                tl.Audio.RemoveAll(a => a.End < frame);
                foreach (var o in tl.Overlays) RebaseOverlay(p, o, frame, int.MaxValue);
                foreach (var t in tl.Texts) RebaseText(t, frame, int.MaxValue);
                foreach (var a in tl.Audio) RebaseAudio(a, frame, int.MaxValue);
            }
            else
            {
                tl.Overlays.RemoveAll(o => o.Start > frame);
                tl.Texts.RemoveAll(t => t.Start > frame);
                tl.Audio.RemoveAll(a => a.Start > frame);
                foreach (var o in tl.Overlays)
                {
                    o.Length = Math.Min(o.Length, frame - o.Start + 1);
                    o.FadeIn = Math.Min(o.FadeIn, o.Length);
                    o.FadeOut = Math.Min(o.FadeOut, o.Length);
                }
                foreach (var t in tl.Texts)
                {
                    t.Length = Math.Min(t.Length, frame - t.Start + 1);
                    t.FadeIn = Math.Min(t.FadeIn, t.Length);
                    t.FadeOut = Math.Min(t.FadeOut, t.Length);
                }
                foreach (var a in tl.Audio)
                {
                    a.Out = a.In + Math.Min(a.Length, frame - a.Start + 1) - 1;
                    a.FadeIn = Math.Min(a.FadeIn, a.Length);
                    a.FadeOut = Math.Min(a.FadeOut, a.Length);
                }
            }
        }
        PruneGroups(p);
        return true;
    }

    // A partial loop becomes an edge fragment plus the remaining full repetitions. This keeps
    // the played source order without changing the source range of every repetition.
    private static List<Segment> SliceSegment(Segment s, int lo, int hi)
    {
        var parts = new List<Segment>();
        int playLength = s.SpeedLength(s.SourceLength);
        int firstLoop = lo / playLength, lastLoop = (hi - 1) / playLength;
        void Add(int start, int end, int loops)
        {
            parts.Add(new Segment
            {
                Id = s.Id, MediaId = s.MediaId, GroupId = s.GroupId, BlankColor = s.BlankColor,
                In = s.In + start, Out = s.In + end - 1, Loops = loops, Speed = s.Speed,
                Fit = s.Fit, Label = s.Label, Volume = s.Volume, Crop = s.Crop,
                CustomCode = s.CustomCode, TransitionOut = s.TransitionOut,
            });
        }
        int startOffset = lo % playLength, endOffset = (hi - 1) % playLength + 1;
        int SourceEnd(int offset) => offset == playLength ? s.SourceLength : Math.Min(s.SourceLength, s.SourceOffsetAt(offset));
        if (firstLoop == lastLoop)
            Add(s.SourceOffsetAt(startOffset), SourceEnd(endOffset), 1);
        else
        {
            if (startOffset > 0) { Add(s.SourceOffsetAt(startOffset), s.SourceLength, 1); firstLoop++; }
            int full = lastLoop - firstLoop + (endOffset == playLength ? 1 : 0);
            if (full > 0) Add(0, s.SourceLength, full);
            if (endOffset < playLength) Add(0, SourceEnd(endOffset), 1);
        }
        return parts;
    }
}
