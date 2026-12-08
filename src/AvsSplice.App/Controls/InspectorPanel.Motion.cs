// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using AvsSplice.Core;
using AvsSplice.Core.Model;

namespace AvsSplice.App.Controls;

public partial class InspectorPanel
{
    private sealed record MotionControls(TextBox X, TextBox Y, ToggleButton Animate,
        StackPanel Panel, TextBlock Info, Button Previous, Button Next, Button Add,
        Button Delete, ComboBox Easing);

    private int MotionLocalFrame(IPositionMotion item) => Editor.Playhead - item.Start;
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

    private MotionControls OverlayMotionControls => new(OverlayX, OverlayY, OverlayAnimate,
        OverlayAnimPanel, OverlayAnimInfo, OverlayPrevKey, OverlayNextKey, OverlayAddKey,
        OverlayDeleteKey, OverlayEasingBox);

    private void RefreshOverlayMotion(OverlayItem item) => RefreshMotion(item, OverlayMotionControls);

    private void OnOverlayAnimateClick(object sender, RoutedEventArgs e) => ToggleMotion(SelectedOverlay, OverlayAnimate);
    private void OnOverlayAddKeyframe(object sender, RoutedEventArgs e) => AddMotionKeyframe(SelectedOverlay);
    private void OnOverlayDeleteKeyframe(object sender, RoutedEventArgs e) => DeleteMotionKeyframe(SelectedOverlay);
    private void OnOverlayPrevKeyframe(object sender, RoutedEventArgs e) => SeekMotionKeyframe(SelectedOverlay, next: false);
    private void OnOverlayNextKeyframe(object sender, RoutedEventArgs e) => SeekMotionKeyframe(SelectedOverlay, next: true);
    private void OnOverlayEasingChanged(object sender, SelectionChangedEventArgs e) => ChangeMotionEasing(SelectedOverlay, OverlayEasingBox);

    private MotionControls TextMotionControls => new(TextX, TextY, TextAnimate,
        TextAnimPanel, TextAnimInfo, TextPrevKey, TextNextKey, TextAddKey,
        TextDeleteKey, TextEasingBox);

    private void RefreshTextMotion(TextItem item) => RefreshMotion(item, TextMotionControls);

    private void OnTextAnimateClick(object sender, RoutedEventArgs e) => ToggleMotion(SelectedText, TextAnimate);
    private void OnTextAddKeyframe(object sender, RoutedEventArgs e) => AddMotionKeyframe(SelectedText);
    private void OnTextDeleteKeyframe(object sender, RoutedEventArgs e) => DeleteMotionKeyframe(SelectedText);
    private void OnTextPrevKeyframe(object sender, RoutedEventArgs e) => SeekMotionKeyframe(SelectedText, next: false);
    private void OnTextNextKeyframe(object sender, RoutedEventArgs e) => SeekMotionKeyframe(SelectedText, next: true);
    private void OnTextEasingChanged(object sender, SelectionChangedEventArgs e) => ChangeMotionEasing(SelectedText, TextEasingBox);

    internal void RefreshMotionAtPlayhead()
    {
        if (_editor == null) return;
        if (SelectedOverlay is { } overlay) RefreshOverlayMotion(overlay);
        if (SelectedText is { } text) RefreshTextMotion(text);
    }

    private bool MoveSelectedMotion(IPositionMotion item, int x, int y, string label) => Editor.MoveMotion(item, x, y, label);

    private void ToggleMotion(IPositionMotion? item, ToggleButton toggle, Func<bool>? confirmRemoval = null)
    {
        if (_editor == null || _refreshingInspector || SimpleMode || item == null) return;
        Editor.ToggleMotion(item, toggle.IsChecked == true, confirmRemoval);
    }

    private void AddMotionKeyframe(IPositionMotion? item) { if (item != null) Editor.AddKeyframe(item); }
    private void DeleteMotionKeyframe(IPositionMotion? item) { if (item != null) Editor.DeleteKeyframe(item); }
    private void SeekMotionKeyframe(IPositionMotion? item, bool next) { if (item != null) Editor.SeekKeyframe(item, next); }
    private void ChangeMotionEasing(IPositionMotion? item, ComboBox box)
    {
        if (_editor == null || _refreshingInspector || item == null || box.SelectedItem is not ComboBoxItem { Tag: string tag }) return;
        Editor.ChangeEasing(item, Enum.Parse<KeyframeEasing>(tag));
    }
}
