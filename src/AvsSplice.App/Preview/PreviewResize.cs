// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Windows;

namespace AvsSplice.App.Preview;

/// <summary>The eight resize grips drawn around a resizable selection box.</summary>
public enum PreviewResizeHandle { None, NorthWest, North, NorthEast, East, SouthEast, South, SouthWest, West }

/// <summary>
/// Pure geometry behind the preview's resize grips. The start box and the pointer are in project
/// pixels; the result is a whole-pixel box with the edge/corner opposite the grip held still, so
/// it can be written straight to the model (and matches what the generator draws).
/// </summary>
public static class PreviewResize
{
    /// <summary>Smallest model size: overlays of 1 px still generate (blurs warn below 2 px).</summary>
    public const int MinimumSize = 1;

    public static readonly PreviewResizeHandle[] Handles =
    {
        PreviewResizeHandle.NorthWest, PreviewResizeHandle.North, PreviewResizeHandle.NorthEast,
        PreviewResizeHandle.East, PreviewResizeHandle.SouthEast, PreviewResizeHandle.South,
        PreviewResizeHandle.SouthWest, PreviewResizeHandle.West,
    };

    public static Point HandlePoint(Rect bounds, PreviewResizeHandle handle) => handle switch
    {
        PreviewResizeHandle.NorthWest => new Point(bounds.Left, bounds.Top),
        PreviewResizeHandle.North => new Point(bounds.Left + bounds.Width / 2, bounds.Top),
        PreviewResizeHandle.NorthEast => new Point(bounds.Right, bounds.Top),
        PreviewResizeHandle.East => new Point(bounds.Right, bounds.Top + bounds.Height / 2),
        PreviewResizeHandle.SouthEast => new Point(bounds.Right, bounds.Bottom),
        PreviewResizeHandle.South => new Point(bounds.Left + bounds.Width / 2, bounds.Bottom),
        PreviewResizeHandle.SouthWest => new Point(bounds.Left, bounds.Bottom),
        _ => new Point(bounds.Left, bounds.Top + bounds.Height / 2),
    };

    /// <summary>
    /// Resizes <paramref name="start"/> by dragging <paramref name="handle"/> to
    /// <paramref name="pointer"/>. <paramref name="keepAspect"/> keeps the starting aspect ratio
    /// and only applies to corner grips; the UI passes true by default and Shift turns it off.
    /// </summary>
    public static Rect Resize(Rect start, PreviewResizeHandle handle, Point pointer, bool keepAspect)
    {
        double left = start.Left, top = start.Top, right = start.Right, bottom = start.Bottom;
        bool west = handle is PreviewResizeHandle.NorthWest or PreviewResizeHandle.West or PreviewResizeHandle.SouthWest;
        bool east = handle is PreviewResizeHandle.NorthEast or PreviewResizeHandle.East or PreviewResizeHandle.SouthEast;
        bool north = handle is PreviewResizeHandle.NorthWest or PreviewResizeHandle.North or PreviewResizeHandle.NorthEast;
        bool south = handle is PreviewResizeHandle.SouthWest or PreviewResizeHandle.South or PreviewResizeHandle.SouthEast;
        if (!west && !east && !north && !south) return start;

        if (west) left = pointer.X; else if (east) right = pointer.X;
        if (north) top = pointer.Y; else if (south) bottom = pointer.Y;

        if (keepAspect && start.Width > 0 && start.Height > 0 && (west || east) && (north || south))
        {
            double aspect = start.Width / start.Height;
            double w = right - left, h = bottom - top;
            if (w > 0 && h > 0)
            {
                // The dimension that grew proportionally more leads; the other follows.
                if (w / h > aspect) w = h * aspect;
                else h = w / aspect;
                if (east) right = left + w; else left = right - w;
                if (south) bottom = top + h; else top = bottom - h;
            }
        }

        // Only the dragged edges can collapse the box; dragging past the opposite edge stops there.
        if (west && right - left < MinimumSize) left = right - MinimumSize;
        if (east && right - left < MinimumSize) right = left + MinimumSize;
        if (north && bottom - top < MinimumSize) top = bottom - MinimumSize;
        if (south && bottom - top < MinimumSize) bottom = top + MinimumSize;

        double x = Math.Round(left), y = Math.Round(top);
        double w2 = Math.Max(MinimumSize, Math.Round(right) - x);
        double h2 = Math.Max(MinimumSize, Math.Round(bottom) - y);
        return new Rect(x, y, w2, h2);
    }
}
