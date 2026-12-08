// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Globalization;
using AvsSplice.Core.Generation;

namespace AvsSplice.Core.Export;

/// <summary>A validated, nonempty frame range; UI end is inclusive. Not a saved preference.</summary>
public readonly record struct ExportRange
{
    public int StartFrame { get; }
    public int FrameCount { get; }
    public int EndFrame => StartFrame + FrameCount - 1;

    private ExportRange(int start, int count) { StartFrame = start; FrameCount = count; }

    public static ExportRange Parse(string start, string end, int totalFrames)
    {
        if (!int.TryParse(start, NumberStyles.Integer, CultureInfo.InvariantCulture, out int first))
            throw new InvalidOperationException("Start frame must be a whole number.");
        if (!int.TryParse(end, NumberStyles.Integer, CultureInfo.InvariantCulture, out int last))
            throw new InvalidOperationException("End frame must be a whole number.");
        return FromInclusive(first, last, totalFrames);
    }

    public static ExportRange FromInclusive(int start, int end, int totalFrames)
    {
        if (totalFrames <= 0) throw new InvalidOperationException("The timeline is empty.");
        if (start < 0 || end < start || end >= totalFrames)
            throw new InvalidOperationException($"Range must satisfy 0 <= start <= end <= {totalFrames - 1} (end is inclusive).");
        return new ExportRange(start, end - start + 1);
    }

    public double DurationSeconds(int totalFrames, double totalSeconds)
    {
        if (FrameCount <= 0 || totalFrames <= EndFrame || !double.IsFinite(totalSeconds) || totalSeconds <= 0)
            throw new InvalidOperationException("Invalid export range or timeline duration.");
        return totalSeconds / totalFrames * FrameCount;
    }

    /// <summary>Import the complete composition, then trim once. Write beside the imported script.</summary>
    public string Script(string sourcePath)
    {
        if (FrameCount <= 0) throw new InvalidOperationException("The export range is empty.");
        if (string.IsNullOrWhiteSpace(sourcePath) || sourcePath.IndexOfAny(['\r', '\n']) >= 0)
            throw new ArgumentException("Invalid export script path.", nameof(sourcePath));
        return string.Create(CultureInfo.InvariantCulture,
            $"# Export frames {StartFrame}..{EndFrame} (inclusive)\r\navssplice_export_clip = Import({AvsSyntax.QuoteAny(sourcePath)}, utf8=true)\r\nAssert(avssplice_export_clip.FrameCount > {EndFrame}, \"Export range exceeds the final script's frame count.\")\r\nreturn avssplice_export_clip.Trim({StartFrame}, length={FrameCount})\r\n");
    }
}
