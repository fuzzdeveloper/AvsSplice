using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using AvsSplice.Core;
using AvsSplice.Core.Model;

namespace AvsSplice.App;

/// <summary>Shared inspector, editing and navigation for overlay positions and text anchors.</summary>
public partial class MainWindow
{
    private sealed record MotionControls(TextBox X, TextBox Y, ToggleButton Animate,
        StackPanel Panel, TextBlock Info, Button Previous, Button Next, Button Add,
        Button Delete, ComboBox Easing);

    private int MotionLocalFrame(IPositionMotion item) => Timeline.Playhead - item.Start;
    private int MotionShownFrame(IPositionMotion item) =>
        Math.Clamp(MotionLocalFrame(item), 0, Math.Max(0, item.Length - 1));
    private static string MotionKind(IPositionMotion item) => item is TextItem ? "text" : "overlay";

    private void RefreshMotion(IPositionMotion item, MotionControls controls)
    {
        bool wasRefreshing = _refreshingInspector;
        _refreshingInspector = true;
        try
        {
            bool text = item is TextItem;
            // Static text X/Y may be empty or fractional; RefreshTextPanel owns those fields.
            if (item.IsAnimated || !text)
            {
                var (x, y) = item.PositionAt(MotionShownFrame(item));
                SetBox(controls.X, Int(x));
                SetBox(controls.Y, Int(y));
            }
            controls.X.ToolTip = item.IsAnimated
                ? "X at the playhead; a change records a keyframe there (may be negative)"
                : text ? "Anchor X in pixels; empty = default for the alignment. Also draggable in the preview"
                : "X position in project pixels (may be negative); also draggable in the preview";
            controls.Y.ToolTip = item.IsAnimated
                ? "Y at the playhead; a change records a keyframe there"
                : text ? "Anchor Y in pixels; empty = default for the alignment" : null;
            controls.Animate.IsChecked = item.IsAnimated;
            controls.Animate.Visibility = SimpleMode ? Visibility.Collapsed : Visibility.Visible;
            controls.Panel.Visibility = item.IsAnimated && !SimpleMode ? Visibility.Visible : Visibility.Collapsed;
            if (!item.IsAnimated) return;

            int local = MotionLocalFrame(item);
            bool inside = local >= 0 && local < item.Length;
            string kind = MotionKind(item);
            var visible = Edits.VisibleKeyframes(item).ToList();
            var at = inside ? Edits.KeyframeAt(item, local) : null;
            string count = visible.Count == 1 ? "1 keyframe" : $"{visible.Count} keyframes";
            controls.Info.Text = !inside
                ? $"{count}. The playhead is outside this {kind}: move it inside to edit the motion."
                : at != null
                    ? $"{count}. Keyframe {visible.IndexOf(at) + 1} at frame {local} of the {kind} ({item.Start + local} in the timeline)."
                    : $"{count}. Frame {local} of the {kind}: moving the box adds a keyframe here.";
            controls.Previous.IsEnabled = Edits.PreviousKeyframe(item, local) != null;
            controls.Next.IsEnabled = Edits.NextKeyframe(item, local) != null;
            controls.Add.IsEnabled = inside && at == null;
            controls.Delete.IsEnabled = at != null;

            // Easing belongs to the move under way, not to the next keyframe.
            var segment = inside ? Edits.SegmentKeyframe(item, local) : null;
            bool hasMove = segment != null && item.Keyframes.IndexOf(segment) < item.Keyframes.Count - 1;
            controls.Easing.IsEnabled = hasMove;
            if (hasMove) SelectTag(controls.Easing, segment!.Easing.ToString());
            else controls.Easing.SelectedItem = null;
        }
        finally { _refreshingInspector = wasRefreshing; }
    }

    private bool MoveSelectedMotion(IPositionMotion item, int x, int y, string label)
    {
        int local = MotionLocalFrame(item);
        string kind = MotionKind(item);
        if (!Edits.CanSetOverlayPositionAt(item, local))
        {
            SetStatus($"The playhead is outside this {kind}: move it inside to set a keyframe.");
            RefreshInspector();
            return false;
        }
        var current = item.PositionAt(item.IsAnimated ? local : 0);
        bool keyed = item.IsAnimated;
        if (current == (x, y) && (!keyed || Edits.KeyframeAt(item, local) != null)) return false;
        Checkpoint(keyed ? "Set keyframe" : label);
        if (!Edits.SetOverlayPosition(item, local, x, y)) return false;
        SetStatus(keyed ? $"Keyframe at frame {local} of the {kind}: ({x}, {y})."
            : $"{(item is TextItem ? "Text" : "Overlay")} at ({x}, {y}).");
        ProjectChanged();
        return true;
    }

    /// <summary>An untouched automatic first keyframe needs no destructive-change warning.</summary>
    private static bool MotionRemovalNeedsConfirmation(IPositionMotion item)
    {
        if (item.Keyframes.Count == 0) return false;
        if (item.Keyframes.Count != 1) return true;
        var key = item.Keyframes[0];
        var initial = item switch
        {
            TextItem text => (text.X, text.Y),
            OverlayItem overlay => ((double?)overlay.X, (double?)overlay.Y),
            _ => ((double?)null, (double?)null),
        };
        return key.Frame != 0 || key.Easing != KeyframeEasing.Linear ||
               key.X != initial.Item1 || key.Y != initial.Item2;
    }

    private bool ConfirmMotionRemoval(IPositionMotion item) => MessageBox.Show(this,
        $"Remove the animation from this {MotionKind(item)}?\n\n" +
        "All position keyframes will be deleted. The item will stay at the position shown at the playhead.",
        "Remove animation", MessageBoxButton.OKCancel, MessageBoxImage.Warning,
        MessageBoxResult.Cancel) == MessageBoxResult.OK;

    private void ToggleMotion(IPositionMotion? item, ToggleButton toggle, Func<bool>? confirmRemoval = null)
    {
        if (_refreshingInspector || SimpleMode || item == null) return;
        bool on = toggle.IsChecked == true;
        if (on == item.IsAnimated) return;
        string kind = MotionKind(item);
        if (on)
        {
            Checkpoint($"Animate {kind}");
            if (item is TextItem text)
                Edits.EnableAnimation(text, _project.Settings.Width, _project.Settings.Height);
            else Edits.EnableAnimation(item);
            SetStatus("Animation on: move the playhead, then change X/Y or drag the box to add keyframes.");
        }
        else
        {
            if (MotionRemovalNeedsConfirmation(item) && !(confirmRemoval?.Invoke() ?? ConfirmMotionRemoval(item)))
            {
                toggle.IsChecked = true;
                return;
            }
            Checkpoint("Remove animation");
            Edits.RemoveAnimation(item, MotionShownFrame(item));
            var (x, y) = item.PositionAt(0);
            SetStatus($"Animation removed; the {kind} stays at ({x}, {y}).");
        }
        ProjectChanged();
    }

    private void AddMotionKeyframe(IPositionMotion? item)
    {
        if (item is not { IsAnimated: true }) return;
        int local = MotionLocalFrame(item);
        if (local < 0 || local >= item.Length || Edits.KeyframeAt(item, local) != null) return;
        Checkpoint("Add keyframe");
        Edits.AddKeyframe(item, local);
        SetStatus($"Keyframe added at frame {local} of the {MotionKind(item)}.");
        ProjectChanged();
    }

    private void DeleteMotionKeyframe(IPositionMotion? item, int? localFrame = null)
    {
        if (item is not { IsAnimated: true }) return;
        int local = localFrame ?? MotionLocalFrame(item);
        if (Edits.KeyframeAt(item, local) == null) return;
        Checkpoint("Delete keyframe");
        Edits.DeleteKeyframe(item, local);
        string kind = MotionKind(item);
        SetStatus(item.IsAnimated ? $"Keyframe at frame {local} of the {kind} deleted."
            : $"Last keyframe deleted: the {kind} no longer moves.");
        ProjectChanged();
    }

    private void SeekMotionKeyframe(IPositionMotion? item, bool next)
    {
        if (item is not { IsAnimated: true }) return;
        int local = MotionLocalFrame(item);
        int? frame = next ? Edits.NextKeyframe(item, local) : Edits.PreviousKeyframe(item, local);
        if (frame is int f) OnTimelineSeek(item.Start + f);
    }

    private void ChangeMotionEasing(IPositionMotion? item, ComboBox easingBox)
    {
        if (_refreshingInspector || item is not { IsAnimated: true } ||
            easingBox.SelectedItem is not ComboBoxItem { Tag: string tag }) return;
        var easing = Enum.Parse<KeyframeEasing>(tag);
        int local = MotionLocalFrame(item);
        if (Edits.SegmentKeyframe(item, local) is not { } key || key.Easing == easing) return;
        Checkpoint("Change easing");
        Edits.SetKeyframeEasing(item, local, easing);
        ProjectChanged();
    }
}
