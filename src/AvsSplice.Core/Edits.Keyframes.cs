using AvsSplice.Core.Model;

namespace AvsSplice.Core;

/// <summary>
/// Overlay motion keyframes. Frames are relative to the overlay's Start; only keyframes inside
/// 0..Length-1 are shown and editable, the others are kept so the motion stays fixed on the
/// timeline when the overlay's start edge is trimmed and extended again.
/// </summary>
public static partial class Edits
{
    /// <summary>
    /// Turns animation on, starting clean: the current static position becomes the only keyframe,
    /// at the overlay's first frame, so a later edit at the playhead produces a move from there.
    /// (Turning it off is <see cref="RemoveAnimation"/>.)
    /// </summary>
    public static bool EnableAnimation(OverlayItem o)
    {
        if (o.IsAnimated) return false;
        o.Keyframes = [new OverlayKeyframe { Frame = 0, X = o.X, Y = o.Y }];
        return true;
    }

    /// <summary>
    /// Deletes every keyframe (the overlay is static again). When <paramref name="localFrame"/> is inside
    /// the overlay, the static position becomes the position shown there, so the overlay stays put.
    /// </summary>
    public static bool RemoveAnimation(OverlayItem o, int? localFrame = null)
    {
        if (!o.IsAnimated) return false;
        if (localFrame is int f && f >= 0 && f < o.Length) (o.X, o.Y) = o.PositionAt(f);
        o.Keyframes.Clear();
        return true;
    }

    /// <summary>
    /// Whether the position can be edited at a local frame: always for a static overlay, and only
    /// inside the overlay's range when animated (that is where a keyframe would be recorded).
    /// </summary>
    public static bool CanSetOverlayPositionAt(OverlayItem o, int localFrame) =>
        !o.IsAnimated || (localFrame >= 0 && localFrame < o.Length);

    /// <summary>
    /// Moves an overlay. Static: sets X/Y. Animated: creates or updates the keyframe at the local
    /// frame (a new keyframe inherits the easing of the move it splits). Returns false when nothing
    /// changed or the frame is outside an animated overlay.
    /// </summary>
    public static bool SetOverlayPosition(OverlayItem o, int localFrame, int x, int y)
    {
        if (!o.IsAnimated)
        {
            if (o.X == x && o.Y == y) return false;
            (o.X, o.Y) = (x, y);
            return true;
        }
        if (!CanSetOverlayPositionAt(o, localFrame)) return false;
        if (KeyframeAt(o, localFrame) is { } k)
        {
            if (k.X == x && k.Y == y) return false;
            (k.X, k.Y) = (x, y);
            return true;
        }
        Insert(o, new OverlayKeyframe { Frame = localFrame, X = x, Y = y, Easing = SegmentKeyframe(o, localFrame)?.Easing ?? KeyframeEasing.Linear });
        return true;
    }

    /// <summary>Adds a keyframe at the current (interpolated) position, e.g. to hold still from there.</summary>
    public static bool AddKeyframe(OverlayItem o, int localFrame)
    {
        if (!o.IsAnimated || localFrame < 0 || localFrame >= o.Length || KeyframeAt(o, localFrame) != null) return false;
        var (x, y) = o.PositionAt(localFrame);
        Insert(o, new OverlayKeyframe { Frame = localFrame, X = x, Y = y, Easing = SegmentKeyframe(o, localFrame)?.Easing ?? KeyframeEasing.Linear });
        return true;
    }

    /// <summary>
    /// Deletes the keyframe at a local frame. Deleting the last one makes the overlay static at
    /// that keyframe's position.
    /// </summary>
    public static bool DeleteKeyframe(OverlayItem o, int localFrame)
    {
        if (KeyframeAt(o, localFrame) is not { } k) return false;
        o.Keyframes.Remove(k);
        if (o.Keyframes.Count == 0) (o.X, o.Y) = (k.X, k.Y);
        return true;
    }

    /// <summary>Sets the easing of the move that is under way at a local frame (from the keyframe at or before it).</summary>
    public static bool SetKeyframeEasing(OverlayItem o, int localFrame, KeyframeEasing easing)
    {
        if (SegmentKeyframe(o, localFrame) is not { } k || k.Easing == easing) return false;
        k.Easing = easing;
        return true;
    }

    public static OverlayKeyframe? KeyframeAt(OverlayItem o, int localFrame) =>
        o.Keyframes.FirstOrDefault(k => k.Frame == localFrame);

    /// <summary>The keyframe whose move is under way at a local frame (the last one at or before it).</summary>
    public static OverlayKeyframe? SegmentKeyframe(OverlayItem o, int localFrame) =>
        o.Keyframes.LastOrDefault(k => k.Frame <= localFrame);

    /// <summary>Keyframes inside the overlay's range (the ones shown and navigable).</summary>
    public static IEnumerable<OverlayKeyframe> VisibleKeyframes(OverlayItem o) =>
        o.Keyframes.Where(k => k.Frame >= 0 && k.Frame < o.Length);

    /// <summary>The nearest visible keyframe before a local frame, or null.</summary>
    public static int? PreviousKeyframe(OverlayItem o, int localFrame) =>
        VisibleKeyframes(o).Where(k => k.Frame < localFrame).Select(k => (int?)k.Frame).LastOrDefault();

    /// <summary>The nearest visible keyframe after a local frame, or null.</summary>
    public static int? NextKeyframe(OverlayItem o, int localFrame) =>
        VisibleKeyframes(o).Where(k => k.Frame > localFrame).Select(k => (int?)k.Frame).FirstOrDefault();

    /// <summary>
    /// Trims (or extends) an overlay's start edge without moving its motion on the timeline: the
    /// keyframes shift by the opposite amount. Moving the whole overlay changes Start alone.
    /// </summary>
    public static void TrimOverlayStart(OverlayItem o, int newStart, int newLength)
    {
        ShiftKeyframes(o, o.Start - newStart);
        o.Start = newStart;
        o.Length = newLength;
    }

    public static void ShiftKeyframes(OverlayItem o, int delta)
    {
        if (delta == 0) return;
        foreach (var k in o.Keyframes) k.Frame += delta;
    }

    /// <summary>Sorts keyframes by frame; for duplicate frames the later entry wins.</summary>
    public static void NormalizeKeyframes(OverlayItem o)
    {
        if (o.Keyframes.Count == 0) return;
        var byFrame = new SortedDictionary<int, OverlayKeyframe>();
        foreach (var k in o.Keyframes) byFrame[k.Frame] = k;
        if (byFrame.Count == o.Keyframes.Count && o.Keyframes.Select(k => k.Frame).SequenceEqual(byFrame.Keys)) return;
        o.Keyframes = byFrame.Values.ToList();
    }

    private static void Insert(OverlayItem o, OverlayKeyframe k)
    {
        int i = o.Keyframes.FindIndex(x => x.Frame > k.Frame);
        if (i < 0) o.Keyframes.Add(k);
        else o.Keyframes.Insert(i, k);
    }
}
