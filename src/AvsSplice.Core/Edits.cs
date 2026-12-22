// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using AvsSplice.Core.Model;

namespace AvsSplice.Core;

/// <summary>Editing operations on a project's timelines. All frame values are project frames.</summary>
public static partial class Edits
{
    /// <summary>Index of the segment under a timeline frame (the later one inside a dissolve), or -1.</summary>
    public static int HitTest(Project p, int frame, Timeline? timeline = null)
    {
        var tl = timeline ?? p.Timeline;
        var (starts, _) = tl.LayoutMain();
        for (int i = starts.Length - 1; i >= 0; i--)
            if (frame >= starts[i] && frame < starts[i] + tl.Main[i].Length) return i;
        return -1;
    }

    /// <summary>
    /// Adds a segment using frames [in, out] of the media. Out is clamped to the media's length.
    /// Inserts at <paramref name="index"/> (or appends when -1). Returns the new segment.
    /// </summary>
    public static Segment AddSegment(Project p, MediaItem media, int @in = 0, int? @out = null, int index = -1, Timeline? timeline = null)
    {
        var tl = timeline ?? p.Timeline;
        int total = media.FramesAt(p.Settings.Fps) ?? p.Settings.DefaultImageFrames;
        int o = Math.Clamp(@out ?? total - 1, 0, media.Kind == MediaKind.Image ? int.MaxValue : Math.Max(0, total - 1));
        int i = Math.Clamp(@in, 0, o);
        var seg = new Segment { Id = p.NewId("s"), MediaId = media.Id, In = i, Out = o };
        if (index < 0 || index > tl.Main.Count) tl.Main.Add(seg);
        else tl.Main.Insert(index, seg);
        return seg;
    }

    /// <summary>Adds a black (or coloured) generated clip, after the chosen insertion index or at the end.</summary>
    public static Segment AddBlankClip(Project p, int? length = null, int color = 0x000000, int index = -1, Timeline? timeline = null)
    {
        var tl = timeline ?? p.Timeline;
        var seg = new Segment
        {
            Id = p.NewId("s"), BlankColor = Math.Clamp(color, 0, 0xFFFFFF),
            Out = Math.Max(1, length ?? p.Settings.DefaultImageFrames) - 1,
        };
        if (index < 0 || index > tl.Main.Count) tl.Main.Add(seg);
        else tl.Main.Insert(index, seg);
        return seg;
    }

    /// <summary>Changes blank-clip duration; no source-media limit applies.</summary>
    public static bool SetBlankClipLength(Segment seg, int length)
    {
        if (!seg.IsBlank || length < 1 || length == seg.Length) return false;
        seg.In = 0;
        seg.Out = length - 1;
        seg.Speed = 1;
        seg.Loops = 1;
        return true;
    }

    /// <summary>Out for a requested timeline duration, preserving In, speed and loops.
    /// Rounds to whole source frames, then clamps to the available source and a nonzero duration.</summary>
    public static int SegmentOutForLength(Project p, Segment seg, int length)
    {
        if (length < 1) return seg.Out;
        var (num, den) = seg.SpeedRatio;
        long Duration(int end) => (((long)end - seg.In + 1) * den * 2 + num) / (2L * num) * Math.Max(1, seg.Loops);
        int min = ClampSegmentOut(p, seg, seg.In), max = ClampSegmentOut(p, seg, int.MaxValue);
        int lo = min, hi = max;
        // Find the closest realizable duration, not just an inverse-speed estimate:
        // ChangeFPS rounds each play before the loop count multiplies it.
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (Duration(mid) < length) lo = mid + 1;
            else hi = mid;
        }
        return lo > min && Math.Abs(Duration(lo - 1) - length) < Math.Abs(Duration(lo) - length) ? lo - 1 : lo;
    }

    /// <summary>Clamps an inclusive Out to the source and a positive, representable timeline duration.</summary>
    public static int ClampSegmentOut(Project p, Segment seg, int @out)
    {
        var (num, den) = seg.SpeedRatio;
        int loops = Math.Max(1, seg.Loops);
        // ChangeFPS rounds half up: at least ceil(speed / 2) source frames are needed.
        long minSource = Math.Max(1, (num + 2L * den - 1) / (2L * den));
        long maxSource = (2L * num * ((long)int.MaxValue / loops + 1) - num - 1) / (2L * den);
        long maxOut = seg.IsGroup ? GroupContentLength(p, seg) - 1L
            : p.FindMedia(seg.MediaId)?.FramesAt(p.Settings.Fps) is int total ? total - 1L : int.MaxValue;
        maxSource = Math.Min(maxSource, Math.Min(int.MaxValue, maxOut - seg.In + 1));
        // Empty/missing group content or an invalid source window cannot be repaired by moving Out.
        if (maxSource < minSource) return seg.Out;
        long source = Math.Clamp((long)@out - seg.In + 1, minSource, maxSource);
        return (int)Math.Min(int.MaxValue, seg.In + source - 1);
    }

    public static bool CanSplitAt(Project p, int frame, Timeline? timeline = null)
    {
        var tl = timeline ?? p.Timeline;
        int idx = HitTest(p, frame, tl);
        if (idx < 0) return false;
        var seg = tl.Main[idx];
        if (seg.IsGroup) return false;            // a group clip stands for one whole scene
        if (seg.Loops > 1) return false;          // a looped segment repeats its frames: no single split point
        int k = frame - tl.LayoutMain().Starts[idx];
        int ks = seg.SourceOffsetAt(k);
        return k > 0 && k < seg.Length && ks > 0 && ks < seg.SourceLength;
    }

    /// <summary>
    /// Splits the segment under a timeline frame so that frame starts the second half. Returns the
    /// new (second) segment or null. Looped segments can't be split. With a speed, the split is at
    /// the source frame shown at that timeline frame; the halves' rounded lengths may then add up
    /// to one frame more or less than before.
    /// </summary>
    public static Segment? SplitAt(Project p, int frame, Timeline? timeline = null)
    {
        var tl = timeline ?? p.Timeline;
        if (!CanSplitAt(p, frame, tl)) return null;
        int idx = HitTest(p, frame, tl);
        var (starts, _) = tl.LayoutMain();
        return SplitSegmentAtLocal(p, tl, idx, frame - starts[idx]);
    }

    /// <summary>Splits segment <paramref name="idx"/> before its local timeline frame <paramref name="k"/>.</summary>
    private static Segment? SplitSegmentAtLocal(Project p, Timeline tl, int idx, int k)
    {
        if (idx < 0 || idx >= tl.Main.Count) return null;
        var a = tl.Main[idx];
        if (a.IsGroup || a.Loops > 1 || k <= 0 || k >= a.Length) return null;
        int ks = a.SourceOffsetAt(k);
        if (ks <= 0 || ks >= a.SourceLength) return null;
        var b = new Segment
        {
            Id = p.NewId("s"), MediaId = a.MediaId, In = a.In + ks, Out = a.Out, Fit = a.Fit, Label = a.Label,
            TransitionOut = a.TransitionOut, Volume = a.Volume, Speed = a.Speed, Crop = a.Crop, BlankColor = a.BlankColor,
            CustomCode = a.CustomCode,
        };
        a.Out = a.In + ks - 1;
        a.TransitionOut = null;
        tl.Main.Insert(idx + 1, b);
        return b;
    }

    /// <summary>
    /// Splits one ordinary segment at the scene cuts in <paramref name="sourceFrames"/> (normalized
    /// source frame indices). Cuts outside the segment and frames not shown at its speed are
    /// ignored. Returns the number of new segments created (cuts performed).
    /// </summary>
    public static int SplitSegmentAtSourceFrames(Project p, Timeline? timeline, int index, IEnumerable<int> sourceFrames)
    {
        var tl = timeline ?? p.Timeline;
        if (index < 0 || index >= tl.Main.Count) return 0;
        var seg = tl.Main[index];
        if (seg.IsGroup || seg.IsBlank || seg.Loops > 1) return 0;
        var targets = sourceFrames.Where(f => f > seg.In && f <= seg.Out).Distinct().OrderBy(f => f).ToList();
        if (targets.Count == 0) return 0;

        int cuts = 0;
        int currentIndex = index;
        foreach (int target in targets)
        {
            var current = tl.Main[currentIndex];
            if (target <= current.In || target > current.Out) continue;
            int length = current.Length;
            if (length < 2) continue;
            int lastSource = current.In + current.SourceOffsetAt(length - 1);
            if (lastSource < target) continue;
            // First timeline offset in this segment showing target or a later source frame.
            int lo = 1, hi = length - 1, k = -1;
            while (lo <= hi)
            {
                int mid = lo + (hi - lo) / 2;
                if (current.In + current.SourceOffsetAt(mid) >= target) { k = mid; hi = mid - 1; }
                else lo = mid + 1;
            }
            if (k < 0) continue;
            if (SplitSegmentAtLocal(p, tl, currentIndex, k) is not { } second) continue;
            currentIndex = tl.Main.IndexOf(second);
            cuts++;
        }
        return cuts;
    }

    public static void Move(Project p, int from, int to, Timeline? timeline = null)
    {
        var main = (timeline ?? p.Timeline).Main;
        if (from < 0 || from >= main.Count) return;
        to = Math.Clamp(to, 0, main.Count - 1);
        if (from == to) return;
        var s = main[from];
        main.RemoveAt(from);
        main.Insert(to, s);
    }

    /// <summary>Removes a media item and every segment / audio clip using it (also inside groups).</summary>
    public static void RemoveMedia(Project p, MediaItem m)
    {
        foreach (var tl in p.AllTimelines().ToList())
        {
            tl.Main.RemoveAll(s => s.MediaId == m.Id);
            tl.Audio.RemoveAll(a => a.MediaId == m.Id);
            tl.Overlays.RemoveAll(o => o.Kind == OverlayKind.Media && o.MediaId == m.Id);
            foreach (var o in tl.Overlays)
                if (o.MaskMediaId == m.Id) { o.Mask = OverlayMask.None; o.MaskMediaId = null; }
        }
        foreach (var other in p.Media)
            if (other.AudioReplacementId == m.Id) other.AudioReplacementId = null;
        p.Media.Remove(m);
        // Keep groups whose video lane just became empty: the group clip stays where it was,
        // with its In/Out, and the generator reports the empty group as an error. The user can
        // open it and add a replacement video instead of losing the whole nested structure.
        PruneGroups(p);
    }

    /// <summary>
    /// Points a media item at another file (locating media that moved, or replacing a clip with a
    /// newer encode). Everything uses media ids, so clips, overlays, masks, audio clips and audio
    /// replacements follow automatically. <see cref="MediaItem.Info"/> and the file stamp describe
    /// the old file, so they are cleared; the caller stores the details of the new file and lets
    /// the normal measurement clamp ranges to the new length. <see cref="MediaItem.Kind"/> is kept,
    /// so only a file of the same kind may be passed in.
    /// </summary>
    public static void RelinkMedia(Project p, MediaItem m, string newPath)
    {
        if (string.IsNullOrWhiteSpace(newPath))
            throw new ArgumentException("A media file path is required.", nameof(newPath));
        if (!p.Media.Contains(m))
            throw new ArgumentException("The media item is not part of the project.", nameof(m));
        m.Path = newPath;
        m.Info = null;
        m.FileSize = null;
        m.FileWriteTimeUtc = null;
        m.FrameCount = null;
        m.FrameCountFps = null;
    }

    /// <summary>Removes group definitions no longer referenced by any group clip.</summary>
    public static void PruneGroups(Project p)
    {
        var reachable = new HashSet<string>();
        void Visit(Timeline tl)
        {
            foreach (var seg in tl.Main)
            {
                if (seg.GroupId is not { } id || !reachable.Add(id)) continue;
                if (p.FindGroup(id) is { } g) Visit(g.Content);
            }
        }
        Visit(p.Timeline);
        p.Groups.RemoveAll(g => !reachable.Contains(g.Id));
    }

    /// <summary>Removes a main-track segment, deleting the group definition when it is a group clip.</summary>
    public static void DeleteSegment(Project p, Timeline tl, int index)
    {
        if (index < 0 || index >= tl.Main.Count) return;
        tl.Main.RemoveAt(index);
        PruneGroups(p);
    }

    /// <summary>Adds a text item at a timeline frame, on the first lane where it doesn't overlap.</summary>
    public static TextItem AddText(Project p, int start, int length, string text, Timeline? timeline = null)
    {
        var tl = timeline ?? p.Timeline;
        var t = new TextItem { Id = p.NewId("t"), Start = Math.Max(0, start), Length = Math.Max(1, length), Text = text };
        t.Lane = FreeLane(tl.Texts.Select(x => (x.Lane, x.Start, x.End)), t.Start, t.End);
        tl.Texts.Add(t);
        return t;
    }

    /// <summary>
    /// Adds a media item's audio at a timeline frame (whole file, or <paramref name="length"/> frames)
    /// on the first lane from <paramref name="lane"/> (default 0) where it doesn't overlap another clip.
    /// </summary>
    public static AudioClip AddAudio(Project p, MediaItem m, int start, int? length = null, int? lane = null, Timeline? timeline = null)
    {
        var tl = timeline ?? p.Timeline;
        int total = m.FramesAt(p.Settings.Fps) ?? p.Settings.DefaultImageFrames;
        int n = Math.Clamp(length ?? total, 1, Math.Max(1, total));
        var a = new AudioClip { Id = p.NewId("a"), MediaId = m.Id, Start = Math.Max(0, start), In = 0, Out = n - 1 };
        a.Lane = FreeLane(tl.Audio.Select(x => (x.Lane, x.Start, x.End)), a.Start, a.End, Math.Max(0, lane ?? 0));
        tl.Audio.Add(a);
        return a;
    }

    /// <summary>
    /// Adds a media item as an overlay (picture over the main track) at a timeline frame, on the
    /// first lane from <paramref name="lane"/> where it doesn't overlap another overlay.
    /// Items with an alpha channel default to the alpha mask.
    /// </summary>
    public static OverlayItem AddOverlay(Project p, MediaItem m, int start, int? length = null, int? lane = null, Timeline? timeline = null)
    {
        var tl = timeline ?? p.Timeline;
        int total = m.FramesAt(p.Settings.Fps) ?? p.Settings.DefaultImageFrames;
        int n = Math.Clamp(length ?? total, 1, Math.Max(1, total));
        var o = new OverlayItem
        {
            Id = p.NewId("o"), Kind = OverlayKind.Media, MediaId = m.Id,
            Start = Math.Max(0, start), Length = n,
            Mask = m.Info?.HasAlpha == true ? OverlayMask.Alpha : OverlayMask.None,
        };
        o.Lane = FreeLane(tl.Overlays.Select(x => (x.Lane, x.Start, x.End)), o.Start, o.End, Math.Max(0, lane ?? 0));
        tl.Overlays.Add(o);
        return o;
    }

    /// <summary>Adds a solid colour box (text backing plate, dimmed region, …) over the main track.</summary>
    public static OverlayItem AddBox(Project p, int start, int? length = null, int width = 400, int height = 82,
        int color = 0x000000, int? lane = null, Timeline? timeline = null)
    {
        var tl = timeline ?? p.Timeline;
        var o = new OverlayItem
        {
            Id = p.NewId("o"), Kind = OverlayKind.Box,
            Start = Math.Max(0, start), Length = Math.Clamp(length ?? p.Settings.DefaultImageFrames, 1, int.MaxValue),
            Width = Math.Max(1, width), Height = Math.Max(1, height), BoxColor = color,
        };
        o.Lane = FreeLane(tl.Overlays.Select(x => (x.Lane, x.Start, x.End)), o.Start, o.End, Math.Max(0, lane ?? 0));
        tl.Overlays.Add(o);
        return o;
    }

    /// <summary>
    /// Adds a blur box (blurs a region of everything beneath it, but not the text). Placed in the
    /// middle of the frame unless a position is given.
    /// </summary>
    public static OverlayItem AddBlur(Project p, int start, int? length = null, int? width = null, int? height = null,
        int? x = null, int? y = null, int? lane = null, Timeline? timeline = null)
    {
        var tl = timeline ?? p.Timeline;
        int w = Math.Max(1, width ?? Math.Max(2, p.Settings.Width / 4 / 2 * 2));
        int h = Math.Max(1, height ?? Math.Max(2, p.Settings.Height / 4 / 2 * 2));
        var o = new OverlayItem
        {
            Id = p.NewId("o"), Kind = OverlayKind.Blur,
            Start = Math.Max(0, start), Length = Math.Clamp(length ?? p.Settings.DefaultImageFrames, 1, int.MaxValue),
            Width = w, Height = h,
            X = x ?? (p.Settings.Width - w) / 2, Y = y ?? (p.Settings.Height - h) / 2,
        };
        o.Lane = FreeLane(tl.Overlays.Select(it => (it.Lane, it.Start, it.End)), o.Start, o.End, Math.Max(0, lane ?? 0));
        tl.Overlays.Add(o);
        return o;
    }

    /// <summary>
    /// True when the overlay's in/out points refer to real source frames, i.e. it is a video
    /// clip. Still images, boxes and blurs always show the same picture, so they have no in point.
    /// </summary>
    public static bool OverlayHasSource(Project p, OverlayItem o) =>
        o.Kind == OverlayKind.Media && p.FindMedia(o.MediaId) is { Kind: not MediaKind.Image };

    /// <summary>
    /// Frames the overlay's source can still supply from its in point (so the longest sensible
    /// length). Unbounded (<see cref="int.MaxValue"/>) for stills, boxes and media whose frame
    /// count is unknown – the generator then holds the last frame.
    /// </summary>
    public static int OverlayMaxLength(Project p, OverlayItem o)
    {
        if (!OverlayHasSource(p, o)) return int.MaxValue;
        return p.FindMedia(o.MediaId)!.FramesAt(p.Settings.Fps) is int total
            ? Math.Max(1, total - o.In)
            : int.MaxValue;
    }

    /// <summary>
    /// Sets an overlay's in point. Only the inspector does this; dragging in the timeline never
    /// changes it. The value is clamped to the source's last frame (so "too far" reverts to the
    /// last frame, like a video-lane segment's in point), and the length is shortened only when
    /// <see cref="OverlayItem.In"/> + <see cref="OverlayItem.Length"/> would run past the end.
    /// Returns false when nothing changed or the overlay has no source frames (still or box).
    /// </summary>
    public static bool SetOverlayIn(Project p, OverlayItem o, int value)
    {
        if (!OverlayHasSource(p, o)) return false;
        int max = p.FindMedia(o.MediaId)!.FramesAt(p.Settings.Fps) is int total ? Math.Max(0, total - 1) : int.MaxValue;
        int newIn = Math.Clamp(value, 0, max);
        bool changed = newIn != o.In;
        o.In = newIn;
        if (max != int.MaxValue && (long)o.In + o.Length - 1 > max)
        {
            o.Length = Math.Max(1, max - o.In + 1);
            changed = true;
        }
        return changed;
    }

    /// <summary>Maximum audio length from its inspector-controlled in point.</summary>
    public static int AudioMaxLength(Project p, AudioClip a) =>
        p.FindMedia(a.MediaId)?.FramesAt(p.Settings.Fps) is int total
            ? Math.Max(1, total - a.In) : int.MaxValue;

    /// <summary>Set audio duration without moving its start or source In; Out follows.
    /// Reject empty ranges and limit the length to the source remaining after In.</summary>
    public static bool SetAudioLength(Project p, AudioClip a, int length)
    {
        if (length < 1) return false;
        int newOut = (int)Math.Min(int.MaxValue, (long)a.In + Math.Min(length, AudioMaxLength(p, a)) - 1);
        if (newOut == a.Out) return false;
        a.Out = newOut;
        return true;
    }

    /// <summary>Keep the length when changing In, unless the source runs out. Like a segment,
    /// In cannot pass the current Out; negative inspector input is rejected.</summary>
    public static bool SetAudioIn(Project p, AudioClip a, int value)
    {
        if (value < 0) return false;
        int last = p.FindMedia(a.MediaId)?.FramesAt(p.Settings.Fps) is int total
            ? Math.Max(0, total - 1) : int.MaxValue;
        int newIn = Math.Min(value, Math.Min(a.Out, last));
        int newOut = (int)Math.Min(last, (long)newIn + Math.Max(1, a.Length) - 1);
        if (newIn == a.In && newOut == a.Out) return false;
        (a.In, a.Out) = (newIn, newOut);
        return true;
    }

    /// <summary>
    /// Trim a timeline range without changing its source in point. Always enforce the available
    /// source length, including for previously overlong ranges. The end can't be dragged past
    /// <paramref name="maxEnd"/> (the last frame of the video); an end that is already past it
    /// (the inspector doesn't clamp) stays put instead of jumping in, and can only be dragged back.
    /// </summary>
    public static (int Start, int Length) TrimPinnedIn(int start, int length, int delta, bool startEdge, int available,
        int maxEnd = int.MaxValue)
    {
        int end = start + length - 1;
        if (startEdge)
        {
            int newStart = (int)Math.Clamp((long)start + delta, Math.Max(0, end - available + 1), end);
            return (newStart, end - newStart + 1);
        }

        long newEnd = (long)end + delta;
        if (delta >= 0)
        {
            // The source limit is always enforced (an overlong range snaps back in). The video's
            // last frame is a limit too, except for an end that is already past it: that one can
            // only be dragged back, never pushed further out.
            newEnd = Math.Min(newEnd, (long)start + available - 1);
            newEnd = Math.Min(newEnd, Math.Max(end, maxEnd));
        }
        return (start, (int)(Math.Max(newEnd, start) - start + 1));
    }

    private static int FreeLane(IEnumerable<(int Lane, int Start, int End)> items, int start, int end, int from = 0)
    {
        var list = items.ToList();
        for (int lane = from; ; lane++)
            if (!list.Any(x => x.Lane == lane && x.Start <= end && x.End >= start)) return lane;
    }

    /// <summary>
    /// Replaces the project settings. If the frame rate changes, every frame count in the
    /// project (segment ranges, transitions, fades) is rescaled to keep the same times; if the
    /// frame size changes, overlay/text placement and sizes are rescaled to keep the same layout.
    /// </summary>
    public static void ApplySettings(Project p, ProjectSettings s)
    {
        var old = p.Settings;
        if (old.SourceLoader != s.SourceLoader)
        {
            // A decoder's exact normalized count must not be reused for another decoder.
            foreach (var media in p.Media.Where(m => m.Kind == MediaKind.Video && !m.IsScript))
            {
                media.FrameCount = null;
                media.FrameCountFps = null;
            }
        }
        p.Settings = s;
        if (old.Width != s.Width || old.Height != s.Height)
            ScaleToFrameSize(p, old.Width, old.Height, s.Width, s.Height);

        var oldFps = old.Fps;
        if (oldFps == s.Fps || !oldFps.IsValid || !s.Fps.IsValid) return;

        double ratio = s.Fps.Value / oldFps.Value;
        int Scale(int f) => (int)Math.Round(f * ratio);
        var timelines = p.AllTimelines().ToList();

        // First scale everything that is not a group clip (group content lengths must be final
        // before the clips' output windows are clamped to them).
        foreach (var tl in timelines)
        {
            foreach (var seg in tl.Main)
            {
                if (seg.TransitionOut != null) seg.TransitionOut.Frames = Scale(seg.TransitionOut.Frames);
                if (seg.IsGroup) continue; // output window, scaled after every content length is final
                int len = Math.Max(1, Scale(seg.SourceLength));
                seg.In = Scale(seg.In);
                seg.Out = seg.In + len - 1;
                if (p.FindMedia(seg.MediaId) is { } m && m.FramesAt(s.Fps) is int total && m.IsMeasured(s.Fps))
                    seg.Out = Math.Min(seg.Out, Math.Max(seg.In, total - 1));
            }
            foreach (var t in tl.Texts)
            {
                t.Start = Scale(t.Start);
                t.Length = Math.Max(1, Scale(t.Length));
                t.FadeIn = Scale(t.FadeIn);
                t.FadeOut = Scale(t.FadeOut);
                foreach (var k in t.Keyframes) k.Frame = Scale(k.Frame);
                NormalizeKeyframes(t);
            }
            foreach (var a in tl.Audio)
            {
                int len = Math.Max(1, Scale(a.Length));
                a.Start = Scale(a.Start);
                a.In = Scale(a.In);
                if (p.FindMedia(a.MediaId)?.FramesAt(s.Fps) is int total)
                    a.In = Math.Min(a.In, Math.Max(0, total - 1));
                a.Out = a.In + Math.Min(len, AudioMaxLength(p, a)) - 1;
                a.FadeIn = Scale(a.FadeIn);
                a.FadeOut = Scale(a.FadeOut);
            }
            foreach (var o in tl.Overlays)
            {
                int len = Math.Max(1, Scale(o.Length));
                o.Start = Scale(o.Start);
                o.Length = len;
                o.In = Scale(o.In);
                o.FadeIn = Scale(o.FadeIn);
                o.FadeOut = Scale(o.FadeOut);
                foreach (var k in o.Keyframes) k.Frame = Scale(k.Frame);
                NormalizeKeyframes(o);
                // Rounding can push the in point past the rescaled source: fix it only if needed.
                if (OverlayHasSource(p, o) && p.FindMedia(o.MediaId) is { } om &&
                    om.FramesAt(s.Fps) is int total && om.IsMeasured(s.Fps))
                {
                    o.In = Math.Min(o.In, Math.Max(0, total - 1));
                    if ((long)o.In + o.Length - 1 > total - 1) o.Length = Math.Max(1, total - o.In);
                }
            }
            tl.FadeInFrames = Scale(tl.FadeInFrames);
            tl.FadeOutFrames = Scale(tl.FadeOutFrames);
        }

        // Group clips: In/Out are a window into the content, so scale and clamp them now.
        foreach (var tl in timelines)
            foreach (var seg in tl.Main.Where(s => s.IsGroup))
            {
                int content = p.FindGroup(seg.GroupId)?.Content.LayoutMain().Length ?? 0;
                if (content <= 0) continue;
                int len = Math.Max(1, Scale(seg.SourceLength));
                seg.In = Math.Clamp(Scale(seg.In), 0, content - 1);
                seg.Out = Math.Clamp(seg.In + len - 1, seg.In, content - 1);
            }
    }

    /// <summary>
    /// Keeps the layout when the project frame size changes: overlay X/Y and sizes and text X/Y are
    /// scaled by the width ratio horizontally and by the height ratio vertically (text font size
    /// follows the height, i.e. it scales linearly with the vertical resolution). Keyframes move
    /// with their item. A media overlay that used its native size gets explicit width/height – the
    /// size it rendered at before the change – so the picture keeps its share of the frame rather
    /// than staying at a fixed pixel size; a size within 5% of the native one turns back into the
    /// native size (null), so scaling down and up again ends up exactly as before. Other values are
    /// re-derived from the current ones, so they can drift by a pixel through rounding; custom code
    /// is the user's job.
    /// </summary>
    private static void ScaleToFrameSize(Project p, int oldWidth, int oldHeight, int newWidth, int newHeight)
    {
        if (oldWidth <= 0 || oldHeight <= 0 || newWidth <= 0 || newHeight <= 0) return;
        double rx = (double)newWidth / oldWidth, ry = (double)newHeight / oldHeight;
        if (rx == 1 && ry == 1) return;
        int Pos(int v, double r) => (int)Math.Round(v * r);
        int Size(int v, double r) => Math.Max(1, (int)Math.Round(v * r));
        static bool Near(int v, int native) => Math.Abs(v - native) <= native * 0.05;

        foreach (var tl in p.AllTimelines())
        {
            foreach (var o in tl.Overlays)
            {
                o.X = Pos(o.X, rx);
                o.Y = Pos(o.Y, ry);
                foreach (var k in o.Keyframes) (k.X, k.Y) = (Pos(k.X, rx), Pos(k.Y, ry));

                int? w = o.Width is int cw && cw > 0 ? cw : null;
                int? h = o.Height is int ch && ch > 0 ? ch : null;
                if (o.Kind == OverlayKind.Media && p.FindMedia(o.MediaId)?.Info is { Width: > 0, Height: > 0 } info)
                {
                    // Resolve what the generator renders today (native size, or the aspect-derived
                    // missing side) and write both sides back at the new scale.
                    w ??= h is int hh ? Math.Max(1, (int)Math.Round((double)info.Width * hh / info.Height)) : info.Width;
                    h ??= Math.Max(1, (int)Math.Round((double)info.Height * w.Value / info.Width));
                    int sw = Size(w.Value, rx), sh = Size(h.Value, ry);
                    if (Near(sw, info.Width) && Near(sh, info.Height)) (o.Width, o.Height) = (null, null);
                    else (o.Width, o.Height) = (sw, sh);
                }
                else
                {
                    if (w is int ww) o.Width = Size(ww, rx);
                    if (h is int hh2) o.Height = Size(hh2, ry);
                }
            }

            foreach (var t in tl.Texts)
            {
                // Subtitle's -1 is a centring sentinel, not a coordinate: leave it alone and never
                // round a real anchor onto it.
                double Anchor(double v, double r)
                {
                    double n = Math.Round(v * r, 2);
                    return n == -1 ? -1.001 : n;
                }
                if (t.X is double x && x != -1) t.X = Anchor(x, rx);
                if (t.Y is double y && y != -1) t.Y = Anchor(y, ry);
                foreach (var k in t.Keyframes) (k.X, k.Y) = (Pos(k.X, rx), Pos(k.Y, ry));
                t.Size = Math.Max(1, Math.Round(t.Size * ry, 2));
            }
        }
    }

    /// <summary>Settings matching a clip's size/rate (for "match first clip").</summary>
    public static ProjectSettings MatchMedia(ProjectSettings current, MediaInfo info)
    {
        var s = current.Clone();
        if (info.Width > 0 && info.Height > 0)
        {
            s.Width = info.Width / 2 * 2;
            s.Height = info.Height / 2 * 2;
        }
        if (info.Fps.IsValid && !info.IsVariableFrameRate) s.Fps = info.Fps;
        // Unlike the settings dialog, matching has no duration input to convert to the
        // new fps. Preserve the configured seconds rather than the old frame count.
        if (s.Fps != current.Fps && current.Fps.IsValid)
            s.DefaultImageFrames = Math.Max(1, s.Fps.FramesFor(current.Fps.SecondsFor(current.DefaultImageFrames)));
        if (info.HasAudio)
        {
            if (info.AudioRate is 44100 or 48000) s.AudioRate = info.AudioRate;
            if (info.AudioChannels is 1 or 2) s.AudioChannels = info.AudioChannels;
        }
        return s;
    }

    // ---- Groups ---------------------------------------------------------------------

    /// <summary>What grouping the current selection would do, or why it can't.</summary>
    public sealed class GroupPlan
    {
        public string? Error { get; set; }
        public List<string> Warnings { get; } = [];

        /// <summary>Selected item indices (sorted, distinct).</summary>
        public List<int> Segments { get; } = [];
        public List<int> Overlays { get; } = [];
        public List<int> Texts { get; } = [];
        public List<int> Audio { get; } = [];

        /// <summary>First/last selected main-track segment, in timeline frames.</summary>
        public int FirstMain { get; set; }
        public int Start { get; set; }
        public int Length { get; set; }

        public bool Ok => Error == null;
    }

    /// <summary>
    /// Works out what grouping the selection would do: checks the video clips are a contiguous
    /// run, finds items that lie outside it, and describes the head trims and tail cut-offs.
    /// Video clips are never split; text/overlay/audio items starting before the first video are
    /// trimmed by moving their start and (for sources) their in point.
    /// </summary>
    public static GroupPlan PlanGroup(Project p, Timeline tl, IEnumerable<int> segments,
        IEnumerable<int> overlays, IEnumerable<int> texts, IEnumerable<int> audio)
    {
        var plan = new GroupPlan();
        plan.Segments.AddRange(segments.Where(i => i >= 0 && i < tl.Main.Count).Distinct().OrderBy(i => i));
        plan.Overlays.AddRange(overlays.Where(i => i >= 0 && i < tl.Overlays.Count).Distinct().OrderBy(i => i));
        plan.Texts.AddRange(texts.Where(i => i >= 0 && i < tl.Texts.Count).Distinct().OrderBy(i => i));
        plan.Audio.AddRange(audio.Where(i => i >= 0 && i < tl.Audio.Count).Distinct().OrderBy(i => i));

        if (plan.Segments.Count == 0)
        {
            plan.Error = "Select at least one video clip to group.";
            return plan;
        }
        var segs = plan.Segments;
        for (int i = 1; i < segs.Count; i++)
            if (segs[i] != segs[i - 1] + 1)
            {
                plan.Error = "The selected video clips must be next to each other on the video track. " +
                             "Select the clips between them too, or move them together first.";
                return plan;
            }

        var (starts, _) = tl.LayoutMain();
        plan.FirstMain = segs[0];
        plan.Start = starts[segs[0]];
        plan.Length = starts[segs[^1]] + tl.Main[segs[^1]].Length - plan.Start;
        if (plan.Length <= 0)
        {
            plan.Error = "The selected video clips have no length.";
            return plan;
        }
        int start = plan.Start, end = plan.Start + plan.Length - 1;

        foreach (var i in plan.Overlays)
        {
            var o = tl.Overlays[i];
            if (o.End < start || o.Start > end)
            {
                plan.Error = $"Overlay {Label(p, o)} is outside the selected video range; deselect it or select the video it belongs to.";
                return plan;
            }
            if (o.Start < start)
                plan.Warnings.Add($"Overlay {Label(p, o)} starts {start - o.Start} frame(s) before the selected video and will be trimmed to the group start.");
            if (o.End > end)
                plan.Warnings.Add($"Overlay {Label(p, o)} runs {o.End - end} frame(s) past the selected video and will be trimmed to the group end.");
        }
        foreach (var i in plan.Texts)
        {
            var t = tl.Texts[i];
            if (t.End < start || t.Start > end)
            {
                plan.Error = $"Text {Label(t)} is outside the selected video range; deselect it or select the video it belongs to.";
                return plan;
            }
            if (t.Start < start)
                plan.Warnings.Add($"Text {Label(t)} starts {start - t.Start} frame(s) before the selected video and will be trimmed to the group start.");
            if (t.End > end)
                plan.Warnings.Add($"Text {Label(t)} runs {t.End - end} frame(s) past the selected video and will be trimmed to the group end.");
        }
        foreach (var i in plan.Audio)
        {
            var a = tl.Audio[i];
            if (a.End < start || a.Start > end)
            {
                plan.Error = $"Audio clip {Label(p, a)} is outside the selected video range; deselect it or select the video it belongs to.";
                return plan;
            }
            if (a.Start < start)
                plan.Warnings.Add($"Audio clip {Label(p, a)} starts {start - a.Start} frame(s) before the selected video and will be trimmed to the group start.");
            if (a.End > end)
                plan.Warnings.Add($"Audio clip {Label(p, a)} runs {a.End - end} frame(s) past the selected video and will be trimmed to the group end.");
        }
        return plan;
    }

    /// <summary>Adds an empty group clip with the project's default content length.</summary>
    public static Segment AddEmptyGroup(Project p, int index = -1, Timeline? timeline = null)
    {
        var tl = timeline ?? p.Timeline;
        var group = new Group { Id = p.NewId("g") };
        p.Groups.Add(group);
        var clip = new Segment
        {
            Id = p.NewId("s"), GroupId = group.Id,
            Out = Math.Max(1, p.Settings.DefaultImageFrames) - 1, Label = NextGroupLabel(p),
        };
        if (index < 0 || index > tl.Main.Count) tl.Main.Add(clip);
        else tl.Main.Insert(index, clip);
        return clip;
    }

    /// <summary>Applies a <see cref="PlanGroup"/>: moves the items into a new group and replaces them with one group clip.</summary>
    public static Segment? ApplyGroup(Project p, Timeline tl, GroupPlan plan)
    {
        if (!plan.Ok) return null;
        int start = plan.Start;
        var content = new Timeline();

        var segments = plan.Segments.Select(i => tl.Main[i]).ToList();
        var last = segments[^1];
        var transition = last.TransitionOut;
        last.TransitionOut = null;
        content.Main.AddRange(segments);

        // Move (and trim) the non-video items.
        foreach (var i in plan.Overlays)
        {
            var o = tl.Overlays[i];
            RebaseOverlay(p, o, start, plan.Length);
            content.Overlays.Add(o);
        }
        foreach (var i in plan.Texts)
        {
            var t = tl.Texts[i];
            RebaseText(t, start, plan.Length);
            content.Texts.Add(t);
        }
        foreach (var i in plan.Audio)
        {
            var a = tl.Audio[i];
            RebaseAudio(a, start, plan.Length);
            content.Audio.Add(a);
        }

        // Remove from the parent (descending so the indices stay valid).
        foreach (var i in plan.Overlays.OrderByDescending(i => i)) tl.Overlays.RemoveAt(i);
        foreach (var i in plan.Texts.OrderByDescending(i => i)) tl.Texts.RemoveAt(i);
        foreach (var i in plan.Audio.OrderByDescending(i => i)) tl.Audio.RemoveAt(i);
        tl.Main.RemoveRange(plan.FirstMain, plan.Segments.Count);

        var group = new Group { Id = p.NewId("g"), Content = content };
        p.Groups.Add(group);

        var clip = new Segment
        {
            Id = p.NewId("s"), GroupId = group.Id, In = 0, Out = Math.Max(0, plan.Length - 1),
            Label = NextGroupLabel(p), TransitionOut = transition,
        };
        tl.Main.Insert(plan.FirstMain, clip);
        return clip;
    }

    /// <summary>
    /// A fresh name for a new group clip ("Group 3"). Groups have no name of their own now, so
    /// the name is the clip's label; it skips numbers whose sanitized AviSynth function name is
    /// already taken by another group clip so a new group never starts out with a duplicate name.
    /// </summary>
    public static string NextGroupLabel(Project p, Segment? exclude = null)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tl in p.AllTimelines())
            foreach (var seg in tl.Main)
                if (seg.IsGroup && seg != exclude &&
                    Generation.AvsSyntax.SanitizeIdentifierPart(seg.Label) is { Length: > 0 } key)
                    used.Add(key);
        for (int n = 1; ; n++)
        {
            string candidate = $"Group {n}";
            if (!used.Contains(Generation.AvsSyntax.SanitizeIdentifierPart(candidate))) return candidate;
        }
    }

    /// <summary>
    /// Checks whether <paramref name="label"/> is a valid, unique name for a group clip.
    /// Uniqueness is tested on the sanitized AviSynth function name (case-insensitive) across all
    /// timelines so two groups can never emit the same <c>avssplice_group_*</c> function.
    /// </summary>
    public static bool ValidateGroupLabel(Project p, Segment groupClip, string? label, out string? error)
    {
        error = null;
        string trimmed = (label ?? "").Trim();
        if (trimmed.Length == 0)
        {
            error = "A group label cannot be empty.";
            return false;
        }
        string key = Generation.AvsSyntax.SanitizeIdentifierPart(trimmed);
        if (key.Length == 0)
        {
            error = "A group label must contain at least one letter or digit (A-Z, 0-9).";
            return false;
        }
        foreach (var tl in p.AllTimelines())
            foreach (var seg in tl.Main)
            {
                if (!seg.IsGroup || ReferenceEquals(seg, groupClip)) continue;
                if (seg.GroupId == groupClip.GroupId) continue;
                if (string.Equals(Generation.AvsSyntax.SanitizeIdentifierPart(seg.Label), key, StringComparison.OrdinalIgnoreCase))
                {
                    string existing = seg.Label ?? "";
                    error = string.Equals(existing, trimmed, StringComparison.OrdinalIgnoreCase)
                        ? $"Another group is already named \"{existing}\"."
                        : $"\"{trimmed}\" conflicts with group \"{existing}\" (both produce script function \"{Generation.AvsSyntax.Prefix}group_{key}\").";
                    return false;
                }
            }
        return true;
    }

    /// <summary>
    /// Ensures every group clip in <paramref name="p"/> has a non-empty label with a unique
    /// sanitized function name. Used on project load to repair hand-edited or legacy files.
    /// Existing valid unique labels are preserved first so a repaired earlier clip doesn't steal
    /// a name already used by a later clip.
    /// </summary>
    public static void EnsureUniqueGroupLabels(Project p)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var toRename = new List<Segment>();
        foreach (var tl in p.AllTimelines())
        {
            foreach (var seg in tl.Main)
            {
                if (!seg.IsGroup) continue;
                string key = Generation.AvsSyntax.SanitizeIdentifierPart(seg.Label);
                if (key.Length > 0 && used.Add(key)) continue;
                toRename.Add(seg);
            }
        }
        foreach (var seg in toRename)
        {
            for (int n = 1; ; n++)
            {
                string candidate = $"Group {n}";
                if (used.Add(Generation.AvsSyntax.SanitizeIdentifierPart(candidate)))
                {
                    seg.Label = candidate;
                    break;
                }
            }
        }
    }

    private static void RebaseOverlay(Project p, OverlayItem o, int start, int length)
    {
        int delta = Math.Max(0, start - o.Start);
        o.Start = Math.Max(0, o.Start - start);
        if (delta > 0)
        {
            if (OverlayHasSource(p, o)) o.In += delta;
            o.Length = Math.Max(1, o.Length - delta);
            ShiftKeyframes(o, -delta);   // the motion stays where it was on the timeline
        }
        // Trim the tail to the group's video range too, so content never runs past its last frame.
        o.Length = Math.Min(o.Length, Math.Max(1, length - o.Start));
        o.FadeIn = Math.Min(o.FadeIn, o.Length);
        o.FadeOut = Math.Min(o.FadeOut, o.Length);
    }

    private static void RebaseText(TextItem t, int start, int length)
    {
        int delta = Math.Max(0, start - t.Start);
        ShiftKeyframes(t, -delta);
        t.Start = Math.Max(0, t.Start - start);
        if (delta > 0) t.Length = Math.Max(1, t.Length - delta);
        t.Length = Math.Min(t.Length, Math.Max(1, length - t.Start));
        t.FadeIn = Math.Min(t.FadeIn, t.Length);
        t.FadeOut = Math.Min(t.FadeOut, t.Length);
    }

    private static void RebaseAudio(AudioClip a, int start, int length)
    {
        int delta = Math.Max(0, start - a.Start);
        int oldLength = a.Length; // computed from In/Out, so read it before moving In
        a.Start = Math.Max(0, a.Start - start);
        if (delta > 0)
        {
            a.In += delta;
            a.Out = a.In + Math.Max(1, oldLength - delta) - 1;
        }
        int maxLength = Math.Max(1, length - a.Start);
        if (a.Length > maxLength) a.Out = a.In + maxLength - 1;
        a.FadeIn = Math.Min(a.FadeIn, a.Length);
        a.FadeOut = Math.Min(a.FadeOut, a.Length);
    }

    /// <summary>Length of the group's content (its output before the clip's trim window).</summary>
    public static int GroupContentLength(Project p, Segment clip) =>
        p.FindGroup(clip.GroupId)?.Content.LayoutMain().Length ?? 0;

    /// <summary>True when the clip's window covers the whole content and it plays it once at normal speed.</summary>
    public static bool CanUngroup(Project p, Segment clip, out string? reason)
    {
        reason = null;
        if (!clip.IsGroup) { reason = "Select a group clip."; return false; }
        var g = p.FindGroup(clip.GroupId);
        if (g == null) { reason = "The group definition is missing."; return false; }
        int len = g.Content.LayoutMain().Length;
        if (clip.In != 0 || clip.Out != len - 1)
            reason = len > 0
                ? $"The group clip is trimmed. Set its In to 0 and its Out to {len - 1} (it is {len} frames long) first."
                : "The group clip is trimmed, but the group has no video clips to restore. Add one inside it first.";
        else if (Math.Abs(clip.Speed - 1) > 1e-9 || clip.Loops != 1)
            reason = "The group clip has a speed change or loop count. Reset those to 1 first.";
        else if (!string.IsNullOrWhiteSpace(clip.CustomCode))
            reason = "The group clip has custom code that would be lost. Clear its custom code (or keep the group) before ungrouping.";
        return reason == null;
    }

    /// <summary>
    /// Replaces a group clip with its contents at the clip's position (only when the whole
    /// content is shown once at normal speed). The clip's outgoing transition moves to the
    /// last restored segment. Group-level fades are discarded.
    /// </summary>
    public static bool Ungroup(Project p, Timeline tl, Segment clip)
    {
        if (!CanUngroup(p, clip, out _)) return false;
        int index = tl.Main.IndexOf(clip);
        if (index < 0) return false;
        var g = p.FindGroup(clip.GroupId)!;
        var content = g.Content;
        int offset = tl.LayoutMain().Starts[index];
        var transition = clip.TransitionOut;

        tl.Main.RemoveAt(index);
        tl.Main.InsertRange(index, content.Main);
        if (content.Main.Count > 0) content.Main[^1].TransitionOut = transition;

        foreach (var o in content.Overlays) { o.Start += offset; tl.Overlays.Add(o); }
        foreach (var t in content.Texts) { t.Start += offset; tl.Texts.Add(t); }
        foreach (var a in content.Audio) { a.Start += offset; tl.Audio.Add(a); }

        p.Groups.Remove(g);
        PruneGroups(p);
        return true;
    }

    // Names for warnings and refusals: what the timeline shows, never an internal id like "o5".
    private static string Label(Project p, OverlayItem o) => o.Label is { Length: > 0 } l ? $"\"{l}\""
        : o.Kind == OverlayKind.Media ? $"\"{p.FindMedia(o.MediaId)?.FileName ?? "(missing media)"}\""
        : o.Kind == OverlayKind.Box ? "colour box" : "blur box";
    private static string Label(TextItem t) => t.Text.Length > 0 ? $"\"{Shorten(t.Text)}\"" : "text";
    private static string Label(Project p, AudioClip a) => a.Label is { Length: > 0 } l ? $"\"{l}\""
        : $"\"{p.FindMedia(a.MediaId)?.FileName ?? "(missing media)"}\"";
    private static string Shorten(string s) => s.Length <= 24 ? s : s[..21] + "...";
}

/// <summary>The timeline view at the moment an edit was made (used to show where undo/redo happened).</summary>
public readonly record struct UndoView(int Playhead, double PixelsPerFrame, double Scroll);

/// <summary>One undo or redo result: the project snapshot plus the context the edit belongs to.</summary>
public sealed record UndoStep(Project Project, string Context, UndoView View, string Label);

/// <summary>Snapshot-based undo/redo (projects are small, so whole-project JSON snapshots are cheap and robust).</summary>
public sealed class UndoHistory
{
    private sealed record Entry(string Label, string Json, string Context, UndoView View);

    private readonly List<Entry> _undo = [];
    private readonly List<Entry> _redo = [];
    private string? _coalesceKey;
    private DateTime _coalesceTime;

    public int Limit { get; set; } = 200;
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public string? UndoLabel => _undo.Count > 0 ? _undo[^1].Label : null;
    public string? RedoLabel => _redo.Count > 0 ? _redo[^1].Label : null;

    /// <summary>
    /// Records the state *before* an edit. Repeated checkpoints with the same non-null
    /// <paramref name="coalesceKey"/> within 1.5 s merge into one undo step (e.g. typing in a box).
    /// <paramref name="context"/> is the timeline the edit belongs to (empty for the project timeline,
    /// otherwise the open group-id path) and <paramref name="view"/> is where the user was looking.
    /// </summary>
    public void Checkpoint(Project before, string label, string? coalesceKey = null,
        string context = "", int playhead = 0, double pixelsPerFrame = 0, double scroll = 0)
    {
        var now = DateTime.UtcNow;
        if (coalesceKey != null && coalesceKey == _coalesceKey && now - _coalesceTime < TimeSpan.FromSeconds(1.5) && _undo.Count > 0)
        {
            _coalesceTime = now;
            return;
        }
        _coalesceKey = coalesceKey;
        _coalesceTime = now;
        _undo.Add(new Entry(label, ProjectFile.Serialize(before), context, new UndoView(playhead, pixelsPerFrame, scroll)));
        if (_undo.Count > Limit) _undo.RemoveAt(0);
        _redo.Clear();
    }

    public Project? Undo(Project current) => UndoWithContext(current)?.Project;
    public Project? Redo(Project current) => RedoWithContext(current)?.Project;

    /// <summary>Undoes one step and reports which timeline it was made in.</summary>
    public UndoStep? UndoWithContext(Project current) => Swap(_undo, _redo, current);
    /// <summary>Redoes one step and reports which timeline it was made in.</summary>
    public UndoStep? RedoWithContext(Project current) => Swap(_redo, _undo, current);

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
        _coalesceKey = null;
    }

    /// <summary>Drops the most recent checkpoint (used when an atomic batch fails before changing the project).</summary>
    public bool DiscardLastCheckpoint()
    {
        if (_undo.Count == 0) return false;
        _undo.RemoveAt(_undo.Count - 1);
        _coalesceKey = null;
        return true;
    }

    private UndoStep? Swap(List<Entry> from, List<Entry> to, Project current)
    {
        if (from.Count == 0) return null;
        var entry = from[^1];
        from.RemoveAt(from.Count - 1);
        // The opposite stack remembers the same context/view: redoing this step should also
        // take the user back to where the edit happened.
        to.Add(entry with { Json = ProjectFile.Serialize(current) });
        _coalesceKey = null;
        return new UndoStep(ProjectFile.Deserialize(entry.Json), entry.Context, entry.View, entry.Label);
    }
}
