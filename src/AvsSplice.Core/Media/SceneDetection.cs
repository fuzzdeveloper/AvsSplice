// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Diagnostics;
using System.Globalization;
using AvsSplice.Core.Model;

namespace AvsSplice.Core.Media;

/// <summary>Scene-change timestamps detected in a video by ffmpeg.</summary>
public sealed record SceneDetectionResult(IReadOnlyList<double> Timestamps, string? Error)
{
    public bool Success => Error == null;
}

/// <summary>
/// Finds scene changes with ffmpeg's <c>scene</c> select expression and prints each selected
/// frame's timestamp. A second, pass-through output keeps ffmpeg's progress advancing over the
/// whole scanned range instead of only over the sparse selected frames.
/// </summary>
public static class SceneDetection
{
    public const double DefaultThreshold = 0.3;

    /// <summary>
    /// Builds the ffmpeg command line. Nonzero <paramref name="startSeconds"/> seeks before the
    /// input and <paramref name="durationSeconds"/> limits the scanned range; timestamps in the
    /// output are relative to <paramref name="startSeconds"/>.
    /// </summary>
    public static IReadOnlyList<string> BuildFfmpegArgs(string inputPath, bool isAviSynthScript,
        double threshold, double startSeconds = 0, double durationSeconds = 0)
    {
        string t = threshold.ToString("0.######", CultureInfo.InvariantCulture);
        string detect = $"select='gt(scene,{t})',metadata=print,nullsink";
        string graph = $"[0:v]split=2[det][prog];[det]{detect};[prog]null[out]";
        var args = new List<string>
        {
            "-hide_banner", "-nostdin", "-loglevel", "info", "-nostats", "-progress", "pipe:1",
        };
        if (startSeconds > 0)
            args.AddRange(["-ss", startSeconds.ToString("0.######", CultureInfo.InvariantCulture)]);
        if (durationSeconds > 0)
            args.AddRange(["-t", durationSeconds.ToString("0.######", CultureInfo.InvariantCulture)]);
        if (isAviSynthScript) args.AddRange(["-f", "avisynth"]);
        args.AddRange([
            "-i", inputPath,
            "-filter_complex", graph,
            "-map", "[out]", "-an", "-sn", "-dn", "-f", "null", "-",
        ]);
        return args;
    }

    /// <summary>
    /// Source time range scanned for a clip's trimmed [In, Out] range: one frame before In (so a
    /// cut just after In still has its preceding frame) through Out inclusive.
    /// </summary>
    public static (double StartSeconds, double DurationSeconds) TrimmedScanRange(
        Rational fps, int inFrame, int outFrame)
    {
        double start = fps.SecondsFor(Math.Max(0, inFrame - 1));
        double end = fps.SecondsFor(outFrame + 1);
        return (start, Math.Max(0, end - start));
    }

    /// <summary>
    /// Project-frame index showing the source frame at <paramref name="seconds"/>: the first
    /// output frame at or after the source timestamp.
    /// </summary>
    public static int FrameForTime(double seconds, Rational fps)
    {
        if (!double.IsFinite(seconds) || seconds <= 0 || !fps.IsValid) return 0;
        return (int)Math.Ceiling(seconds * fps.Value - 1e-6);
    }

    public static double? ParseMetadataTime(string line)
    {
        // [Parsed_metadata_1 @ ...] frame:0    pts:5320    pts_time:5.32
        const string frameMarker = "] frame:";
        const string timeMarker = "pts_time:";
        int frame = line.IndexOf(frameMarker, StringComparison.Ordinal);
        if (frame < 0) return null;
        int start = line.IndexOf(timeMarker, frame + frameMarker.Length, StringComparison.Ordinal);
        if (start < 0) return null;
        start += timeMarker.Length;
        int end = start;
        while (end < line.Length)
        {
            char c = line[end];
            if (!(char.IsDigit(c) || c is '.' or '-' or '+' or 'e' or 'E')) break;
            end++;
        }
        if (end == start) return null;
        return double.TryParse(line.AsSpan(start, end - start), NumberStyles.Float, CultureInfo.InvariantCulture, out double t)
            ? t : null;
    }

    public static async Task<SceneDetectionResult> DetectAsync(
        string ffmpegPath, string inputPath, bool isAviSynthScript, double threshold,
        double startSeconds, double durationSeconds, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo(ffmpegPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = false,
        };
        foreach (string a in BuildFfmpegArgs(inputPath, isAviSynthScript, threshold, startSeconds, durationSeconds))
            psi.ArgumentList.Add(a);

        using var process = new Process { StartInfo = psi };
        try
        {
            if (!process.Start())
                return new SceneDetectionResult([], "Could not start ffmpeg.");
        }
        catch (Exception ex)
        {
            return new SceneDetectionResult([], $"Could not start ffmpeg: {ex.Message}");
        }

        var timestamps = new List<double>();
        var tail = new Queue<string>();
        var stderrTask = Task.Run(async () =>
        {
            try
            {
                while (await process.StandardError.ReadLineAsync().ConfigureAwait(false) is { } line)
                {
                    if (ParseMetadataTime(line) is double t)
                    {
                        lock (timestamps) timestamps.Add(startSeconds + t);
                    }
                    else if (!string.IsNullOrWhiteSpace(line))
                    {
                        lock (tail)
                        {
                            if (tail.Count >= 30) tail.Dequeue();
                            tail.Enqueue(line.TrimEnd());
                        }
                    }
                }
            }
            catch { /* pipe closed while cancelling or exiting */ }
        });
        var stdoutTask = Task.Run(async () =>
        {
            try
            {
                while (await process.StandardOutput.ReadLineAsync().ConfigureAwait(false) is { } line)
                {
                    if (!line.StartsWith("out_time_us=", StringComparison.Ordinal)) continue;
                    if (durationSeconds <= 0 || !long.TryParse(line["out_time_us=".Length..], NumberStyles.Integer,
                            CultureInfo.InvariantCulture, out long us)) continue;
                    double fraction = us / 1_000_000.0 / durationSeconds;
                    progress?.Report(Math.Clamp(fraction, 0, 0.99));
                }
            }
            catch { /* pipe closed while cancelling or exiting */ }
        });

        using var reg = ct.Register(() =>
        {
            try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
        });

        try
        {
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            await Task.WhenAll(stderrTask, stdoutTask).ConfigureAwait(false);
            if (ct.IsCancellationRequested)
                throw new OperationCanceledException(ct);
            if (process.ExitCode != 0)
            {
                string detail;
                lock (tail) detail = string.Join("\n", tail);
                string message = string.IsNullOrWhiteSpace(detail)
                    ? $"ffmpeg exited with code {process.ExitCode}."
                    : detail;
                return new SceneDetectionResult([], message);
            }
            progress?.Report(1);
            double[] times;
            lock (timestamps) times = timestamps.Distinct().OrderBy(t => t).ToArray();
            return new SceneDetectionResult(times, null);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
            throw;
        }
        catch (Exception ex)
        {
            try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
            return new SceneDetectionResult([], ex.Message);
        }
    }
}
