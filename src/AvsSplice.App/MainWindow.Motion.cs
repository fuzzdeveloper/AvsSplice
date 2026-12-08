// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Windows;
using AvsSplice.Core;
using AvsSplice.Core.Model;

namespace AvsSplice.App;

/// <summary>Shared inspector, editing and navigation for overlay positions and text anchors.</summary>
public partial class MainWindow
{
    private int MotionLocalFrame(IPositionMotion item) => Timeline.Playhead - item.Start;
    private int MotionShownFrame(IPositionMotion item) =>
        Math.Clamp(MotionLocalFrame(item), 0, Math.Max(0, item.Length - 1));
    private static string MotionKind(IPositionMotion item) => item is TextItem ? "text" : "overlay";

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

    private void ToggleMotion(IPositionMotion? item, bool on, Func<bool>? confirmRemoval = null)
    {
        if (SimpleMode || item == null) return;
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
                RefreshInspector();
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

    private void ChangeMotionEasing(IPositionMotion? item, KeyframeEasing easing)
    {
        if (item is not { IsAnimated: true }) return;
        int local = MotionLocalFrame(item);
        if (Edits.SegmentKeyframe(item, local) is not { } key || key.Easing == easing) return;
        Checkpoint("Change easing");
        Edits.SetKeyframeEasing(item, local, easing);
        ProjectChanged();
    }
}
