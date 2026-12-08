// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

namespace AvsSplice.Core.Model;

/// <summary>How a position moves from one keyframe to the next.</summary>
public enum KeyframeEasing
{
    Linear,
    /// <summary>Starts slowly and speeds up (p²).</summary>
    EaseIn,
    /// <summary>Starts fast and slows down (p·(2−p)).</summary>
    EaseOut,
    /// <summary>Slow at both ends (smoothstep p²·(3−2p)).</summary>
    Smooth,
}

/// <summary>
/// An overlay position at one frame. <see cref="Frame"/> is relative to the overlay's
/// <see cref="OverlayItem.Start"/> and may lie outside 0..Length-1 after a trim: those keyframes
/// are kept (hidden) so the motion stays fixed on the timeline when the overlay is trimmed and
/// extended again.
/// </summary>
public sealed class OverlayKeyframe
{
    public int Frame { get; set; }
    public int X { get; set; }
    public int Y { get; set; }
    /// <summary>Easing of the move from this keyframe to the next one.</summary>
    public KeyframeEasing Easing { get; set; }
}

/// <summary>
/// Keyframe interpolation. The generated AviSynth helper (<c>avssplice_ease</c>) evaluates the
/// same expressions in the same order in 64-bit floating point, so the preview's selection box and
/// the rendered picture agree to the pixel. Keep the two textually parallel.
/// </summary>
public static class OverlayMotion
{
    /// <summary>AviSynth's easing code for <c>avssplice_ease</c>.</summary>
    public static int Code(KeyframeEasing e) => e switch
    {
        KeyframeEasing.EaseIn => 1,
        KeyframeEasing.EaseOut => 2,
        KeyframeEasing.Smooth => 3,
        _ => 0,
    };

    /// <summary>Value at frame <paramref name="f"/> between (f0, v0) and (f1, v1), f0 &lt; f1.</summary>
    public static int Ease(int f, int f0, int f1, int v0, int v1, KeyframeEasing easing)
    {
        double p = (double)(f - f0) / (double)(f1 - f0);
        double e = easing switch
        {
            KeyframeEasing.EaseIn => p * p,
            KeyframeEasing.EaseOut => p * (2.0 - p),
            KeyframeEasing.Smooth => p * p * (3.0 - 2.0 * p),
            _ => p,
        };
        return v0 + (int)Math.Floor((double)(v1 - v0) * e + 0.5);
    }

    /// <summary>
    /// Position at a local frame from sorted keyframes: the first keyframe's value before it, the
    /// last one's after it, eased in between.
    /// </summary>
    public static (int X, int Y) At(IReadOnlyList<OverlayKeyframe> keys, int frame)
    {
        if (frame <= keys[0].Frame) return (keys[0].X, keys[0].Y);
        for (int i = 0; i + 1 < keys.Count; i++)
        {
            var a = keys[i];
            var b = keys[i + 1];
            if (frame < b.Frame)
                return (Ease(frame, a.Frame, b.Frame, a.X, b.X, a.Easing), Ease(frame, a.Frame, b.Frame, a.Y, b.Y, a.Easing));
        }
        return (keys[^1].X, keys[^1].Y);
    }
}
