using AvsSplice.Core.Model;

namespace AvsSplice.Core;

/// <summary>Editing operations on a project's main track. All frame values are project frames.</summary>
public static class Edits
{
    /// <summary>Index of the segment under a timeline frame (the later one inside a dissolve), or -1.</summary>
    public static int HitTest(Project p, int frame)
    {
        var (starts, _) = p.Timeline.LayoutMain();
        for (int i = starts.Length - 1; i >= 0; i--)
            if (frame >= starts[i] && frame < starts[i] + p.Timeline.Main[i].Length) return i;
        return -1;
    }

    /// <summary>
    /// Adds a segment using frames [in, out] of the media. Out is clamped to the media's length.
    /// Inserts at <paramref name="index"/> (or appends when -1). Returns the new segment.
    /// </summary>
    public static Segment AddSegment(Project p, MediaItem media, int @in = 0, int? @out = null, int index = -1)
    {
        int total = media.FramesAt(p.Settings.Fps) ?? p.Settings.DefaultImageFrames;
        int o = Math.Clamp(@out ?? total - 1, 0, media.Kind == MediaKind.Image ? int.MaxValue : Math.Max(0, total - 1));
        int i = Math.Clamp(@in, 0, o);
        var seg = new Segment { Id = p.NewId("s"), MediaId = media.Id, In = i, Out = o };
        if (index < 0 || index > p.Timeline.Main.Count) p.Timeline.Main.Add(seg);
        else p.Timeline.Main.Insert(index, seg);
        return seg;
    }

    /// <summary>Adds a black (or coloured) generated clip, after the chosen insertion index or at the end.</summary>
    public static Segment AddEmptyClip(Project p, int? length = null, int color = 0x000000, int index = -1)
    {
        var seg = new Segment
        {
            Id = p.NewId("s"), EmptyColor = Math.Clamp(color, 0, 0xFFFFFF),
            Out = Math.Max(1, length ?? p.Settings.DefaultImageFrames) - 1,
        };
        if (index < 0 || index > p.Timeline.Main.Count) p.Timeline.Main.Add(seg);
        else p.Timeline.Main.Insert(index, seg);
        return seg;
    }

    /// <summary>Changes empty-clip duration; no source-media limit applies.</summary>
    public static bool SetEmptyClipLength(Segment seg, int length)
    {
        if (!seg.IsEmpty || length < 1 || length == seg.Length) return false;
        seg.In = 0;
        seg.Out = length - 1;
        seg.Speed = 1;
        seg.Loops = 1;
        return true;
    }

    public static bool CanSplitAt(Project p, int frame)
    {
        int idx = HitTest(p, frame);
        if (idx < 0) return false;
        var seg = p.Timeline.Main[idx];
        if (seg.Loops > 1) return false;          // a looped segment repeats its frames: no single split point
        int k = frame - p.Timeline.LayoutMain().Starts[idx];
        int ks = seg.SourceOffsetAt(k);
        return k > 0 && k < seg.Length && ks > 0 && ks < seg.SourceLength;
    }

    /// <summary>
    /// Splits the segment under a timeline frame so that frame starts the second half. Returns the
    /// new (second) segment or null. Looped segments can't be split. With a speed, the split is at
    /// the source frame shown at that timeline frame; the halves' rounded lengths may then add up
    /// to one frame more or less than before.
    /// </summary>
    public static Segment? SplitAt(Project p, int frame)
    {
        if (!CanSplitAt(p, frame)) return null;
        int idx = HitTest(p, frame);
        var (starts, _) = p.Timeline.LayoutMain();
        var a = p.Timeline.Main[idx];
        int ks = a.SourceOffsetAt(frame - starts[idx]);
        var b = new Segment
        {
            Id = p.NewId("s"), MediaId = a.MediaId, In = a.In + ks, Out = a.Out, Fit = a.Fit, Label = a.Label,
            TransitionOut = a.TransitionOut, Volume = a.Volume, Speed = a.Speed, Crop = a.Crop, EmptyColor = a.EmptyColor,
        };
        a.Out = a.In + ks - 1;
        a.TransitionOut = null;
        p.Timeline.Main.Insert(idx + 1, b);
        return b;
    }

    public static void Move(Project p, int from, int to)
    {
        var main = p.Timeline.Main;
        if (from < 0 || from >= main.Count) return;
        to = Math.Clamp(to, 0, main.Count - 1);
        if (from == to) return;
        var s = main[from];
        main.RemoveAt(from);
        main.Insert(to, s);
    }

    /// <summary>Removes a media item and every segment / audio clip using it.</summary>
    public static void RemoveMedia(Project p, MediaItem m)
    {
        p.Timeline.Main.RemoveAll(s => s.MediaId == m.Id);
        p.Timeline.Audio.RemoveAll(a => a.MediaId == m.Id);
        p.Timeline.Overlays.RemoveAll(o => o.Kind == OverlayKind.Media && o.MediaId == m.Id);
        foreach (var o in p.Timeline.Overlays)
            if (o.MaskMediaId == m.Id) { o.Mask = OverlayMask.None; o.MaskMediaId = null; }
        foreach (var other in p.Media)
            if (other.AudioReplacementId == m.Id) other.AudioReplacementId = null;
        p.Media.Remove(m);
    }

    /// <summary>Adds a text item at a timeline frame, on the first lane where it doesn't overlap.</summary>
    public static TextItem AddText(Project p, int start, int length, string text)
    {
        var t = new TextItem { Id = p.NewId("t"), Start = Math.Max(0, start), Length = Math.Max(1, length), Text = text };
        t.Lane = FreeLane(p.Timeline.Texts.Select(x => (x.Lane, x.Start, x.End)), t.Start, t.End);
        p.Timeline.Texts.Add(t);
        return t;
    }

    /// <summary>
    /// Adds a media item's audio at a timeline frame (whole file, or <paramref name="length"/> frames)
    /// on the first lane from <paramref name="lane"/> (default 0) where it doesn't overlap another clip.
    /// </summary>
    public static AudioClip AddAudio(Project p, MediaItem m, int start, int? length = null, int? lane = null)
    {
        int total = m.FramesAt(p.Settings.Fps) ?? p.Settings.DefaultImageFrames;
        int n = Math.Clamp(length ?? total, 1, Math.Max(1, total));
        var a = new AudioClip { Id = p.NewId("a"), MediaId = m.Id, Start = Math.Max(0, start), In = 0, Out = n - 1 };
        a.Lane = FreeLane(p.Timeline.Audio.Select(x => (x.Lane, x.Start, x.End)), a.Start, a.End, Math.Max(0, lane ?? 0));
        p.Timeline.Audio.Add(a);
        return a;
    }

    /// <summary>
    /// Adds a media item as an overlay (picture over the main track) at a timeline frame, on the
    /// first lane from <paramref name="lane"/> where it doesn't overlap another overlay.
    /// Items with an alpha channel default to the alpha mask.
    /// </summary>
    public static OverlayItem AddOverlay(Project p, MediaItem m, int start, int? length = null, int? lane = null)
    {
        int total = m.FramesAt(p.Settings.Fps) ?? p.Settings.DefaultImageFrames;
        int n = Math.Clamp(length ?? total, 1, Math.Max(1, total));
        var o = new OverlayItem
        {
            Id = p.NewId("o"), Kind = OverlayKind.Media, MediaId = m.Id,
            Start = Math.Max(0, start), Length = n,
            Mask = m.Info?.HasAlpha == true ? OverlayMask.Alpha : OverlayMask.None,
        };
        o.Lane = FreeLane(p.Timeline.Overlays.Select(x => (x.Lane, x.Start, x.End)), o.Start, o.End, Math.Max(0, lane ?? 0));
        p.Timeline.Overlays.Add(o);
        return o;
    }

    /// <summary>Adds a solid colour box (text backing plate, dimmed region, …) over the main track.</summary>
    public static OverlayItem AddBox(Project p, int start, int? length = null, int width = 400, int height = 82,
        int color = 0x000000, int? lane = null)
    {
        var o = new OverlayItem
        {
            Id = p.NewId("o"), Kind = OverlayKind.Box,
            Start = Math.Max(0, start), Length = Math.Clamp(length ?? 90, 1, int.MaxValue),
            Width = Math.Max(1, width), Height = Math.Max(1, height), BoxColor = color,
        };
        o.Lane = FreeLane(p.Timeline.Overlays.Select(x => (x.Lane, x.Start, x.End)), o.Start, o.End, Math.Max(0, lane ?? 0));
        p.Timeline.Overlays.Add(o);
        return o;
    }

    /// <summary>
    /// Adds a blur box (blurs a region of everything beneath it, but not the text). Placed in the
    /// middle of the frame unless a position is given.
    /// </summary>
    public static OverlayItem AddBlur(Project p, int start, int? length = null, int? width = null, int? height = null,
        int? x = null, int? y = null, int? lane = null)
    {
        int w = Math.Max(1, width ?? Math.Max(2, p.Settings.Width / 4 / 2 * 2));
        int h = Math.Max(1, height ?? Math.Max(2, p.Settings.Height / 4 / 2 * 2));
        var o = new OverlayItem
        {
            Id = p.NewId("o"), Kind = OverlayKind.Blur,
            Start = Math.Max(0, start), Length = Math.Clamp(length ?? 90, 1, int.MaxValue),
            Width = w, Height = h,
            X = x ?? (p.Settings.Width - w) / 2, Y = y ?? (p.Settings.Height - h) / 2,
        };
        o.Lane = FreeLane(p.Timeline.Overlays.Select(it => (it.Lane, it.Start, it.End)), o.Start, o.End, Math.Max(0, lane ?? 0));
        p.Timeline.Overlays.Add(o);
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
    /// project (segment ranges, transitions, fades) is rescaled to keep the same times.
    /// </summary>
    public static void ApplySettings(Project p, ProjectSettings s)
    {
        var old = p.Settings.Fps;
        if (p.Settings.SourceLoader != s.SourceLoader)
        {
            // A decoder's exact normalized count must not be reused for another decoder.
            foreach (var media in p.Media.Where(m => m.Kind == MediaKind.Video && !m.IsScript))
            {
                media.FrameCount = null;
                media.FrameCountFps = null;
            }
        }
        p.Settings = s;
        if (old == s.Fps || !old.IsValid || !s.Fps.IsValid) return;

        double ratio = s.Fps.Value / old.Value;
        int Scale(int f) => (int)Math.Round(f * ratio);
        foreach (var seg in p.Timeline.Main)
        {
            int len = Math.Max(1, Scale(seg.SourceLength));
            seg.In = Scale(seg.In);
            seg.Out = seg.In + len - 1;
            if (seg.TransitionOut != null) seg.TransitionOut.Frames = Scale(seg.TransitionOut.Frames);
            if (p.FindMedia(seg.MediaId) is { } m && m.FramesAt(s.Fps) is int total && m.IsMeasured(s.Fps))
                seg.Out = Math.Min(seg.Out, Math.Max(seg.In, total - 1));
        }
        foreach (var t in p.Timeline.Texts)
        {
            t.Start = Scale(t.Start);
            t.Length = Math.Max(1, Scale(t.Length));
            t.FadeIn = Scale(t.FadeIn);
            t.FadeOut = Scale(t.FadeOut);
        }
        foreach (var a in p.Timeline.Audio)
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
        foreach (var o in p.Timeline.Overlays)
        {
            int len = Math.Max(1, Scale(o.Length));
            o.Start = Scale(o.Start);
            o.Length = len;
            o.In = Scale(o.In);
            o.FadeIn = Scale(o.FadeIn);
            o.FadeOut = Scale(o.FadeOut);
            // Rounding can push the in point past the rescaled source: fix it only if needed.
            if (OverlayHasSource(p, o) && p.FindMedia(o.MediaId) is { } om &&
                om.FramesAt(s.Fps) is int total && om.IsMeasured(s.Fps))
            {
                o.In = Math.Min(o.In, Math.Max(0, total - 1));
                if ((long)o.In + o.Length - 1 > total - 1) o.Length = Math.Max(1, total - o.In);
            }
        }
        p.Timeline.FadeInFrames = Scale(p.Timeline.FadeInFrames);
        p.Timeline.FadeOutFrames = Scale(p.Timeline.FadeOutFrames);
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
        if (info.HasAudio)
        {
            if (info.AudioRate is 44100 or 48000) s.AudioRate = info.AudioRate;
            if (info.AudioChannels is 1 or 2) s.AudioChannels = info.AudioChannels;
        }
        return s;
    }
}

/// <summary>Snapshot-based undo/redo (projects are small, so whole-project JSON snapshots are cheap and robust).</summary>
public sealed class UndoHistory
{
    private readonly List<(string Label, string Json)> _undo = [];
    private readonly List<(string Label, string Json)> _redo = [];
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
    /// </summary>
    public void Checkpoint(Project before, string label, string? coalesceKey = null)
    {
        var now = DateTime.UtcNow;
        if (coalesceKey != null && coalesceKey == _coalesceKey && now - _coalesceTime < TimeSpan.FromSeconds(1.5) && _undo.Count > 0)
        {
            _coalesceTime = now;
            return;
        }
        _coalesceKey = coalesceKey;
        _coalesceTime = now;
        _undo.Add((label, ProjectFile.Serialize(before)));
        if (_undo.Count > Limit) _undo.RemoveAt(0);
        _redo.Clear();
    }

    public Project? Undo(Project current) => Swap(_undo, _redo, current);
    public Project? Redo(Project current) => Swap(_redo, _undo, current);

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
        _coalesceKey = null;
    }

    private Project? Swap(List<(string Label, string Json)> from, List<(string Label, string Json)> to, Project current)
    {
        if (from.Count == 0) return null;
        var (label, json) = from[^1];
        from.RemoveAt(from.Count - 1);
        to.Add((label, ProjectFile.Serialize(current)));
        _coalesceKey = null;
        return ProjectFile.Deserialize(json);
    }
}
