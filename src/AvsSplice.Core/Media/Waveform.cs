// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Buffers;
using System.Diagnostics;
using System.IO;

namespace AvsSplice.Core.Media;

/// <summary>
/// Downsampled audio envelope for drawing a clip's timeline waveform: one peak byte (0..255)
/// per time bucket, at a fixed <see cref="PeaksPerSecond"/> rate.
/// </summary>
public sealed class WaveformData
{
    public const int DefaultPeaksPerSecond = 100;
    public const int SampleRate = 8000;

    public WaveformData(byte[] peaks, int peaksPerSecond = DefaultPeaksPerSecond)
    {
        Peaks = peaks;
        PeaksPerSecond = peaksPerSecond > 0 ? peaksPerSecond : DefaultPeaksPerSecond;
        byte max = 0;
        for (int i = 0; i < peaks.Length; i++)
            if (peaks[i] > max) max = peaks[i];
        HasSignal = max > 0;
    }

    public byte[] Peaks { get; }
    public int PeaksPerSecond { get; }
    /// <summary>True when at least one bucket is non-zero (pure silence renders no waveform).</summary>
    public bool HasSignal { get; }
    public double DurationSeconds => (double)Peaks.Length / PeaksPerSecond;

    /// <summary>
    /// Returns the maximum peak value (0..1) over the half-open time interval [t0, t1) in seconds.
    /// When the interval is narrower than one bucket (zoomed far in), returns the bucket covering t0.
    /// </summary>
    public double PeakInRange(double t0, double t1)
    {
        if (Peaks.Length == 0 || !HasSignal) return 0;
        if (t1 < t0) (t0, t1) = (t1, t0);
        int i0 = (int)Math.Floor(t0 * PeaksPerSecond);
        int i1 = (int)Math.Ceiling(t1 * PeaksPerSecond);
        if (i1 <= i0) i1 = i0 + 1;
        if (i1 <= 0 || i0 >= Peaks.Length) return 0;
        i0 = Math.Max(0, i0);
        i1 = Math.Min(Peaks.Length, i1);
        byte max = 0;
        for (int i = i0; i < i1; i++)
            if (Peaks[i] > max) max = Peaks[i];
        return max / 255.0;
    }

    /// <summary>
    /// Computes peak buckets from mono signed 16-bit little-endian PCM at <paramref name="sampleRate"/>.
    /// Uses a mild square-root display curve so quiet speech remains legible without flattening dynamics.
    /// </summary>
    public static WaveformData FromPcmS16Le(Stream pcmStream, int sampleRate = SampleRate, int peaksPerSecond = DefaultPeaksPerSecond)
    {
        int samplesPerBucket = Math.Max(1, sampleRate / peaksPerSecond);
        var peaks = new List<byte>(4096);
        byte[] buf = ArrayPool<byte>.Shared.Rent(16384);
        int pendingCount = 0;
        int bucketMax = 0;
        byte leftover = 0;
        bool hasLeftover = false;

        try
        {
            while (true)
            {
                int read = pcmStream.Read(buf, 0, buf.Length);
                if (read <= 0) break;
                int offset = 0;
                if (hasLeftover)
                {
                    short sample = (short)(leftover | (buf[0] << 8));
                    int mag = sample == short.MinValue ? 32768 : Math.Abs(sample);
                    if (mag > bucketMax) bucketMax = mag;
                    if (++pendingCount >= samplesPerBucket)
                    {
                        peaks.Add(EncodePeak(bucketMax));
                        bucketMax = 0;
                        pendingCount = 0;
                    }
                    offset = 1;
                    hasLeftover = false;
                }
                int end = read - ((read - offset) & 1);
                for (int i = offset; i < end; i += 2)
                {
                    short sample = (short)(buf[i] | (buf[i + 1] << 8));
                    int mag = sample == short.MinValue ? 32768 : Math.Abs(sample);
                    if (mag > bucketMax) bucketMax = mag;
                    if (++pendingCount >= samplesPerBucket)
                    {
                        peaks.Add(EncodePeak(bucketMax));
                        bucketMax = 0;
                        pendingCount = 0;
                    }
                }
                if (end < read)
                {
                    leftover = buf[read - 1];
                    hasLeftover = true;
                }
            }
            if (pendingCount > 0)
                peaks.Add(EncodePeak(bucketMax));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buf);
        }

        return new WaveformData(peaks.ToArray(), peaksPerSecond);
    }

    /// <summary>Maps raw 16-bit amplitude (0..32768) to a display byte (0..255) with a gentle sqrt curve.</summary>
    internal static byte EncodePeak(int absSample)
    {
        if (absSample <= 0) return 0;
        double norm = Math.Min(1.0, absSample / 32768.0);
        double curved = Math.Pow(norm, 0.6);
        int v = (int)Math.Round(curved * 255.0);
        // Preserve any non-zero sample above a tiny noise floor so quiet speech still registers.
        return (byte)Math.Clamp(v, absSample >= 8 ? 1 : 0, 255);
    }
}

/// <summary>
/// Extracts downsampled audio peaks from a media file or AviSynth script via ffmpeg.
/// Always forces <c>-f avisynth</c> for <c>.avs</c> inputs so ffmpeg builds that don't
/// auto-detect AviSynth scripts decode them reliably.
/// </summary>
public static class WaveformExtractor
{
    public static IReadOnlyList<string> BuildFfmpegArgs(string inputPath, bool isAviSynthScript)
    {
        var args = new List<string> { "-hide_banner", "-nostdin", "-v", "error" };
        if (isAviSynthScript)
            args.AddRange(["-f", "avisynth"]);
        args.AddRange([
            "-i", inputPath,
            "-vn", "-sn", "-dn",
            "-ac", "1",
            "-ar", WaveformData.SampleRate.ToString(),
            "-f", "s16le",
            "-",
        ]);
        return args;
    }

    public static async Task<WaveformData?> ExtractAsync(string ffmpegPath, string inputPath, bool isAviSynthScript, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo(ffmpegPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = false,
        };
        foreach (var a in BuildFfmpegArgs(inputPath, isAviSynthScript))
            psi.ArgumentList.Add(a);

        using var process = new Process { StartInfo = psi };
        try
        {
            if (!process.Start()) return null;
        }
        catch
        {
            return null;
        }

        // Drain stderr so ffmpeg can never block on a full pipe buffer.
        var stderrTask = process.StandardError.ReadToEndAsync(ct);

        using var reg = ct.Register(() =>
        {
            try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
        });

        try
        {
            var data = await Task.Run(() => WaveformData.FromPcmS16Le(process.StandardOutput.BaseStream), ct);
            await process.WaitForExitAsync(ct);
            try { await stderrTask; } catch { /* ignore */ }
            if (ct.IsCancellationRequested || process.ExitCode != 0) return null;
            return data;
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
            throw;
        }
        catch
        {
            try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
            return null;
        }
    }
}
