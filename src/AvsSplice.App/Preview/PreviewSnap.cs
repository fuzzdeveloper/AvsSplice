// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Windows;

namespace AvsSplice.App.Preview;

/// <summary>
/// Frame snapping for preview overlay and text moves. Per axis, in priority order: the box's
/// edges to the frame's edges, its centre to the frame's centre, then its start position while
/// the pointer is still close (a magnetic axis lock). Bounds and adjustments are in project
/// pixels; the UI converts the screen-pixel threshold for the current zoom.
/// </summary>
public static class PreviewSnap
{
    /// <summary>Frame edge/centre snap distance in device-independent pixels, regardless of zoom.</summary>
    public const double Pixels = 4;

    /// <summary>
    /// Snaps a proposed move. <paramref name="bounds"/> and <paramref name="x"/>/<paramref name="y"/>
    /// are where the drag would put the item; <paramref name="startX"/>/<paramref name="startY"/>
    /// are its model position when the drag began. Returns the offset to apply to both the model
    /// position and the bounds, plus the frame/start lines that were hit.
    /// </summary>
    public static PreviewSnapResult SnapMove(Rect bounds, double x, double y,
        double startX, double startY, double frameWidth, double frameHeight, double threshold)
    {
        double dx = SnapAxis(bounds.Left, bounds.Right, x, startX, frameWidth, threshold,
            out double? guideX);
        double dy = SnapAxis(bounds.Top, bounds.Bottom, y, startY, frameHeight, threshold,
            out double? guideY);
        return new PreviewSnapResult(dx, dy, guideX, guideY);
    }

    private static double SnapAxis(double startEdge, double endEdge, double position,
        double startPosition, double frameSize, double threshold, out double? guide)
    {
        guide = null;
        if (!(threshold >= 0) || !(frameSize > 0)) return 0;

        // 1. Edges to the matching frame edges, nearest first (a tie keeps the start edge).
        double leftDelta = -startEdge;
        double rightDelta = frameSize - endEdge;
        if (Math.Abs(leftDelta) <= threshold && Math.Abs(leftDelta) <= Math.Abs(rightDelta))
        {
            guide = 0;
            return leftDelta;
        }
        if (Math.Abs(rightDelta) <= threshold)
        {
            guide = frameSize;
            return rightDelta;
        }

        // 2. The box centre to the frame centre.
        double centreDelta = frameSize / 2 - (startEdge + endEdge) / 2;
        if (Math.Abs(centreDelta) <= threshold)
        {
            guide = frameSize / 2;
            return centreDelta;
        }

        // 3. Hold the start position while the pointer is still close. This is deliberately
        // more forgiving than the frame guides, and its guide is the held model coordinate.
        double lockDelta = startPosition - position;
        if (Math.Abs(lockDelta) <= threshold * 2)
        {
            guide = startPosition;
            return lockDelta;
        }
        return 0;
    }
}

/// <summary>How far a move must shift to reach the frame/start guides, and which guides were hit.</summary>
public readonly record struct PreviewSnapResult(double Dx, double Dy, double? GuideX, double? GuideY);
