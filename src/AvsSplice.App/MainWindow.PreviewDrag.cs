// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Windows;
using AvsSplice.App.Controls;
using AvsSplice.Core;
using AvsSplice.Core.Model;
using TextBounds = AvsSplice.App.Preview.TextBoundsMeasurer;

namespace AvsSplice.App;

public partial class MainWindow
{
    private readonly TextBounds _textBounds = new();

    /// <summary>
    /// Supplies the preview with the selected overlay/text's movable box. It is hidden unless
    /// the item is active at the current frame and the timeline preview is showing.
    /// </summary>
    private void RefreshPreviewDragTarget()
    {
        PreviewDragTarget? target = null;
        int frame = Preview.CurrentFrame;

        if (_mode == PreviewMode.Timeline && Preview.Info is { HasVideo: true })
        {
            if (SelectedOverlay is { } overlay && frame >= overlay.Start && frame <= overlay.End)
            {
                var (w, h) = OverlayDisplaySize(overlay);
                var (x, y) = overlay.PositionAt(frame - overlay.Start);
                var (path, nodes) = MotionPath(overlay, frame, w, h);
                target = new PreviewDragTarget(PreviewDragTargetKind.Overlay,
                    new Rect(x, y, w, h), new Point(x, y),
                    ShowAnchor: false, x, y, Resizable: true, path, nodes);
            }
            else if (SelectedText is { Text.Length: > 0 } text && frame >= text.Start && frame <= text.End)
            {
                var shown = text.AtFrame(frame - text.Start);
                var anchor = TextBounds.DefaultAnchor(shown, _project.Settings.Width, _project.Settings.Height);
                var (path, nodes) = SimpleMode ? (null, null) : MotionPath(text, frame, 0, 0);
                var bounds = _textBounds.Measure(shown, _project.Settings.Width, _project.Settings.Height)
                             ?? new Rect(anchor.X, anchor.Y, 0, 0);
                target = new PreviewDragTarget(PreviewDragTargetKind.Text,
                    bounds, anchor, ShowAnchor: true, anchor.X, anchor.Y, Resizable: false, path, nodes);
            }
        }

        Preview.SetDragTarget(target);
    }

    /// <summary>
    /// Motion through the item's frames (overlay centres or text anchors, repeats dropped).
    /// A node at the current position remains visible/deletable but cannot steal a move click.
    /// </summary>
    private static (List<Point>? Path, List<PreviewKeyframeNode>? Nodes) MotionPath(IPositionMotion o, int frame, int w, int h)
    {
        if (!o.IsAnimated) return (null, null);
        var path = new List<Point>();
        (int X, int Y) last = (int.MinValue, int.MinValue);
        for (int f = 0; f < o.Length; f++)
        {
            var p = o.PositionAt(f);
            if (p == last) continue;
            path.Add(new Point(p.X + w / 2.0, p.Y + h / 2.0));
            last = p;
        }
        var current = o.PositionAt(frame - o.Start);
        var nodes = Edits.VisibleKeyframes(o)
            .Select(k => new PreviewKeyframeNode(o.Start + k.Frame, new Point(k.X + w / 2.0, k.Y + h / 2.0),
                o.Start + k.Frame == frame, CanSeek: (k.X, k.Y) != current))
            .ToList();
        return (path.Count > 1 ? path : null, nodes);
    }

    private void OnPreviewKeyframeNodeClicked(int frame) => OnTimelineSeek(frame);

    private void OnPreviewKeyframeNodeDelete(int frame)
    {
        if (SelectedOverlay is { IsAnimated: true } o) DeleteMotionKeyframe(o, frame - o.Start);
        else if (SelectedText is { IsAnimated: true } t) DeleteMotionKeyframe(t, frame - t.Start);
    }

    /// <summary>The overlay picture's displayed size, matching the generator (native size unless stretched).</summary>
    private (int Width, int Height) OverlayDisplaySize(OverlayItem overlay)
    {
        if (overlay.Kind is OverlayKind.Box or OverlayKind.Blur)
            return (Math.Max(0, overlay.Width ?? 0), Math.Max(0, overlay.Height ?? 0));

        var media = _project.FindMedia(overlay.MediaId);
        int ow = media?.Info?.Width ?? 0, oh = media?.Info?.Height ?? 0;
        int w = overlay.Width is int rw && rw > 0 ? rw : 0;
        int h = overlay.Height is int rh && rh > 0 ? rh : 0;
        if (w == 0 && h == 0) { w = ow; h = oh; }
        else if (w == 0 && ow > 0 && oh > 0) w = Math.Max(1, (int)Math.Round((double)ow * h / oh));
        else if (h == 0 && ow > 0 && oh > 0) h = Math.Max(1, (int)Math.Round((double)oh * w / ow));
        return (Math.Max(0, w), Math.Max(0, h));
    }

    private void OnPreviewDragCompleted(double x, double y)
    {
        if (SelectedOverlay is { } overlay)
        {
            MoveSelectedMotion(overlay, (int)Math.Round(x), (int)Math.Round(y), "Move overlay");
            return;
        }

        if (SelectedText is { } text)
        {
            if (text.IsAnimated)
            {
                MoveSelectedMotion(text, (int)Math.Round(x), (int)Math.Round(y), "Move text");
                return;
            }
            double nx = Math.Round(x), ny = Math.Round(y);
            if (text.X is double tx && text.Y is double ty &&
                Math.Abs(tx - nx) < 0.001 && Math.Abs(ty - ny) < 0.001)
                return;
            Checkpoint("Move text");
            text.X = nx;
            text.Y = ny;
            SetStatus($"Text at ({nx}, {ny}).");
            ProjectChanged();
        }
    }

    /// <summary>
    /// Handles a resize drag from the preview's grips. Only overlays are resizable (text scales
    /// through its style). The size is written as explicit pixels, even for a media overlay that
    /// was using its native size; resizing back to that size changes nothing. The size is one for
    /// the whole overlay; on an animated overlay a moved corner records a keyframe at the playhead.
    /// </summary>
    private void OnPreviewResizeCompleted(double x, double y, double width, double height)
    {
        if (SelectedOverlay is not { } overlay) return;
        int nx = (int)Math.Round(x), ny = (int)Math.Round(y);
        int nw = Math.Max(1, (int)Math.Round(width)), nh = Math.Max(1, (int)Math.Round(height));
        var (cw, ch) = OverlayDisplaySize(overlay);
        int local = MotionLocalFrame(overlay);
        var (cx, cy) = overlay.PositionAt(local);
        if (cx == nx && cy == ny && cw == nw && ch == nh) return;
        bool moved = cx != nx || cy != ny;
        if (moved && !Edits.CanSetOverlayPositionAt(overlay, local))
        {
            SetStatus("The playhead is outside this overlay: move it inside to resize it.");
            RefreshPreviewDragTarget();
            return;
        }
        Checkpoint("Resize overlay");
        overlay.Width = nw;
        overlay.Height = nh;
        if (moved) Edits.SetOverlayPosition(overlay, local, nx, ny);
        SetStatus(overlay.IsAnimated && moved
            ? $"Overlay {nw}×{nh} (all frames); keyframe at frame {local} of the overlay: ({nx}, {ny})."
            : $"Overlay {nw}×{nh} at ({nx}, {ny}).");
        ProjectChanged();
    }
}
