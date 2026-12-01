using System.Windows;
using System.Windows.Controls;
using AvsSplice.Core;
using AvsSplice.Core.Model;

namespace AvsSplice.App;

/// <summary>
/// Overlay motion keyframes in the inspector: the Animate toggle (off = remove the animation),
/// keyframe navigation and easing. X/Y edits and preview drags go through <see cref="Edits.SetOverlayPosition"/>,
/// so on an animated overlay they record a keyframe at the playhead.
/// </summary>
public partial class MainWindow
{
    /// <summary>The playhead as a frame within the overlay (may be outside 0..Length-1).</summary>
    private int OverlayLocalFrame(OverlayItem o) => Timeline.Playhead - o.Start;

    /// <summary>The frame whose position the inspector shows: the playhead, clamped into the overlay.</summary>
    private int OverlayShownFrame(OverlayItem o) => Math.Clamp(OverlayLocalFrame(o), 0, Math.Max(0, o.Length - 1));

    /// <summary>Updates X/Y and the motion controls; also called on every playhead move.</summary>
    private void RefreshOverlayMotion(OverlayItem o)
    {
        bool wasRefreshing = _refreshingInspector;
        _refreshingInspector = true;
        try
        {
            var (x, y) = o.PositionAt(OverlayShownFrame(o));
            SetBox(OverlayX, Int(x));
            SetBox(OverlayY, Int(y));
            OverlayX.ToolTip = o.IsAnimated
                ? "X at the playhead; a change records a keyframe there (may be negative)"
                : "X position in project pixels (may be negative); also draggable in the preview";
            OverlayY.ToolTip = o.IsAnimated ? "Y at the playhead; a change records a keyframe there" : null;

            OverlayAnimate.IsChecked = o.IsAnimated;
            OverlayAnimPanel.Visibility = o.IsAnimated ? Visibility.Visible : Visibility.Collapsed;
            if (!o.IsAnimated) return;

            int local = OverlayLocalFrame(o);
            bool inside = local >= 0 && local < o.Length;
            var visible = Edits.VisibleKeyframes(o).ToList();
            var at = inside ? Edits.KeyframeAt(o, local) : null;
            int? prev = Edits.PreviousKeyframe(o, local), next = Edits.NextKeyframe(o, local);
            string count = visible.Count == 1 ? "1 keyframe" : $"{visible.Count} keyframes";
            OverlayAnimInfo.Text = !inside
                ? $"{count}. The playhead is outside this overlay: move it inside to edit the motion."
                : at != null
                    ? $"{count}. Keyframe {visible.IndexOf(at) + 1} at frame {local} of the overlay ({o.Start + local} in the timeline)."
                    : $"{count}. Frame {local} of the overlay: moving the box adds a keyframe here.";
            OverlayPrevKey.IsEnabled = prev != null;
            OverlayNextKey.IsEnabled = next != null;
            OverlayAddKey.IsEnabled = inside && at == null;
            OverlayDeleteKey.IsEnabled = at != null;

            // The easing belongs to the move under way: from the keyframe at/before the playhead
            // to the next one. There is none before the first keyframe or after the last.
            var segment = inside ? Edits.SegmentKeyframe(o, local) : null;
            bool hasMove = segment != null && o.Keyframes.IndexOf(segment) < o.Keyframes.Count - 1;
            OverlayEasingBox.IsEnabled = hasMove;
            if (hasMove) SelectTag(OverlayEasingBox, segment!.Easing.ToString());
            else OverlayEasingBox.SelectedItem = null;
        }
        finally { _refreshingInspector = wasRefreshing; }
    }

    /// <summary>Moves the selected overlay (a keyframe at the playhead when animated).</summary>
    private bool MoveSelectedOverlay(OverlayItem o, int x, int y, string label)
    {
        int local = OverlayLocalFrame(o);
        if (!Edits.CanSetOverlayPositionAt(o, local))
        {
            SetStatus("The playhead is outside this overlay: move it inside to set a keyframe.");
            RefreshInspector();
            return false;
        }
        var (cx, cy) = o.PositionAt(o.IsAnimated ? local : 0);
        bool keyed = o.IsAnimated;
        if (cx == x && cy == y && (!keyed || Edits.KeyframeAt(o, local) != null)) return false;
        Checkpoint(keyed ? "Set keyframe" : label);
        if (!Edits.SetOverlayPosition(o, local, x, y)) return false;
        SetStatus(keyed ? $"Keyframe at frame {local} of the overlay: ({x}, {y})." : $"Overlay at ({x}, {y}).");
        ProjectChanged();
        return true;
    }

    /// <summary>
    /// On: anchors the current position as the first keyframe. Off: removes the animation (every
    /// keyframe), keeping the overlay where it is at the playhead.
    /// </summary>
    private void OnOverlayAnimateClick(object sender, RoutedEventArgs e)
    {
        if (_refreshingInspector || SelectedOverlay is not { } o) return;
        bool on = OverlayAnimate.IsChecked == true;
        if (on == o.IsAnimated) return;
        if (on)
        {
            Checkpoint("Animate overlay");
            Edits.EnableAnimation(o);
            SetStatus("Animation on: move the playhead, then change X/Y or drag the box to add keyframes.");
        }
        else
        {
            Checkpoint("Remove animation");
            Edits.RemoveAnimation(o, OverlayShownFrame(o));
            SetStatus($"Animation removed; the overlay stays at ({o.X}, {o.Y}).");
        }
        ProjectChanged();
    }

    private void OnOverlayAddKeyframe(object sender, RoutedEventArgs e)
    {
        if (SelectedOverlay is not { IsAnimated: true } o) return;
        int local = OverlayLocalFrame(o);
        if (local < 0 || local >= o.Length || Edits.KeyframeAt(o, local) != null) return;
        Checkpoint("Add keyframe");
        Edits.AddKeyframe(o, local);
        SetStatus($"Keyframe added at frame {local} of the overlay.");
        ProjectChanged();
    }

    private void OnOverlayDeleteKeyframe(object sender, RoutedEventArgs e)
    {
        if (SelectedOverlay is { IsAnimated: true } o) DeleteOverlayKeyframe(o, OverlayLocalFrame(o));
    }

    /// <summary>Deletes a keyframe (inspector button or a right-click on its dot in the preview).</summary>
    private void DeleteOverlayKeyframe(OverlayItem o, int local)
    {
        if (Edits.KeyframeAt(o, local) == null) return;
        Checkpoint("Delete keyframe");
        Edits.DeleteKeyframe(o, local);
        SetStatus(o.IsAnimated ? $"Keyframe at frame {local} of the overlay deleted." : "Last keyframe deleted: the overlay no longer moves.");
        ProjectChanged();
    }

    private void OnOverlayPrevKeyframe(object sender, RoutedEventArgs e)
    {
        if (SelectedOverlay is { IsAnimated: true } o && Edits.PreviousKeyframe(o, OverlayLocalFrame(o)) is int f)
            OnTimelineSeek(o.Start + f);
    }

    private void OnOverlayNextKeyframe(object sender, RoutedEventArgs e)
    {
        if (SelectedOverlay is { IsAnimated: true } o && Edits.NextKeyframe(o, OverlayLocalFrame(o)) is int f)
            OnTimelineSeek(o.Start + f);
    }

    private void OnOverlayEasingChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshingInspector || SelectedOverlay is not { IsAnimated: true } o ||
            OverlayEasingBox.SelectedItem is not ComboBoxItem { Tag: string tag }) return;
        var easing = Enum.Parse<KeyframeEasing>(tag);
        int local = OverlayLocalFrame(o);
        if (Edits.SegmentKeyframe(o, local) is not { } k || k.Easing == easing) return;
        Checkpoint("Change easing");
        Edits.SetKeyframeEasing(o, local, easing);
        ProjectChanged();
    }
}
