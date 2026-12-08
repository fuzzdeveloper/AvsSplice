// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using AvsSplice.Core.Model;

namespace AvsSplice.App;

/// <summary>Maps the playhead between a group and its trimmed/sped/looped parent clip.</summary>
internal static class GroupNavigation
{
    public static int ToLocal(Segment clip, int start, int parentFrame, int contentLength)
    {
        int cycle = Math.Max(1, clip.SpeedLength(clip.SourceLength));
        int offset = Math.Clamp(parentFrame - start, 0, Math.Max(0, clip.Length - 1));
        return Math.Clamp(clip.In + clip.SourceOffsetAt(offset % cycle), 0, Math.Max(0, contentLength - 1));
    }

    public static int ToParent(Segment clip, int start, int localFrame, int previousParentFrame)
    {
        int cycle = Math.Max(1, clip.SpeedLength(clip.SourceLength));
        int previous = Math.Clamp(previousParentFrame - start, 0, Math.Max(0, clip.Length - 1));
        int target = Math.Clamp(localFrame - clip.In, 0, Math.Max(0, clip.SourceLength - 1));
        int offset = previous % cycle;
        // Keep the exact occurrence if it still shows this frame (slow motion repeats frames).
        if (clip.SourceOffsetAt(offset) != target)
        {
            // Find the closest representable frame. Faster clips may skip the requested frame.
            int lo = 0, hi = cycle - 1;
            while (lo < hi)
            {
                int mid = lo + (hi - lo) / 2;
                if (clip.SourceOffsetAt(mid) < target) lo = mid + 1;
                else hi = mid;
            }
            offset = lo;
            if (offset > 0 && Math.Abs(clip.SourceOffsetAt(offset - 1) - target)
                <= Math.Abs(clip.SourceOffsetAt(offset) - target)) offset--;
        }
        // Stay in the loop that was being viewed when the group was opened.
        return start + Math.Clamp(previous / cycle * cycle + offset, 0, Math.Max(0, clip.Length - 1));
    }
}
