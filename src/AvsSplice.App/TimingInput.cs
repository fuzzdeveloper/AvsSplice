// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Globalization;
using AvsSplice.Core.Model;

namespace AvsSplice.App;

/// <summary>UI-only timing conversion. Projects always store frames, including inclusive Out points.</summary>
internal static class TimingInput
{
    public static string Format(int frames, Rational fps, bool simpleMode) => simpleMode
        ? fps.SecondsFor(frames).ToString("0.00", CultureInfo.InvariantCulture)
        : frames.ToString(CultureInfo.InvariantCulture);

    public static bool TryParse(string text, Rational fps, bool simpleMode, int? displayedFrames, out int frames)
    {
        frames = 0;
        // At high frame rates two decimals cannot identify every frame. Merely focusing/leaving
        // a field must never change its value (also avoids precision loss on mode switches).
        if (displayedFrames is int original && text == Format(original, fps, simpleMode))
        {
            frames = original;
            return true;
        }
        if (!simpleMode)
            return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out frames) && frames >= 0;
        if (!fps.IsValid || !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds)
            || !double.IsFinite(seconds) || seconds < 0) return false;
        double rounded = Math.Round(seconds * fps.Num / fps.Den);
        if (!double.IsFinite(rounded) || rounded > int.MaxValue) return false;
        frames = (int)rounded;
        return true;
    }
}
