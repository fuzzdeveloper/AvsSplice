// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Buffers;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using AvsSplice.Core.Model;

namespace AvsSplice.Core.Media;

/// <summary>
/// Compact per-hop spectral and loudness features extracted from an audio stream via ffmpeg.
/// Cached and reused across beat, onset, section and envelope queries without re-running ffmpeg.
/// </summary>
public sealed class AudioFeatures
{
    public const int DefaultSampleRate = 22050;
    public const int DefaultFftSize = 1024;
    public const int DefaultHopSize = 256;

    // Frequency bin boundaries for 22050 Hz / 1024 FFT (df ≈ 21.533 Hz/bin):
    // Low (kick/bass): ~22–151 Hz (bins 1..7)
    // Mid (snare body/vocals/melody): ~172–2498 Hz (bins 8..116)
    // High (hi-hats/snap/cymbals): ~2519–9991 Hz (bins 117..464)
    private const int LowStartBin = 1;
    private const int LowEndBin = 7;
    private const int MidStartBin = 8;
    private const int MidEndBin = 116;
    private const int HighStartBin = 117;
    private const int HighEndBin = 464;
    private const double LogCompression = 100.0;

    private static readonly double[] HannWindow = BuildHannWindow(DefaultFftSize);
    private static readonly int[] BitReverse = BuildBitReverse(DefaultFftSize);
    private static readonly double[] TwiddleCos = BuildTwiddleCos(DefaultFftSize);
    private static readonly double[] TwiddleSin = BuildTwiddleSin(DefaultFftSize);

    public AudioFeatures(
        int sampleRate,
        int hopSize,
        int fftSize,
        long totalSamples,
        float[] peak,
        float[] rms,
        float[] fluxAll,
        float[] fluxLow,
        float[] fluxMid,
        float[] fluxHigh,
        float[] energyLow,
        float[] energyMid,
        float[] energyHigh)
    {
        SampleRate = sampleRate;
        HopSize = hopSize;
        FftSize = fftSize;
        TotalSamples = totalSamples;
        Peak = peak;
        Rms = rms;
        FluxAll = fluxAll;
        FluxLow = fluxLow;
        FluxMid = fluxMid;
        FluxHigh = fluxHigh;
        EnergyLow = energyLow;
        EnergyMid = energyMid;
        EnergyHigh = energyHigh;

        float maxPeak = 0;
        for (int i = 0; i < peak.Length; i++)
            if (peak[i] > maxPeak) maxPeak = peak[i];
        MaxPeak = maxPeak;
        HasSignal = maxPeak > 1e-5f;
    }

    public int SampleRate { get; }
    public int HopSize { get; }
    public int FftSize { get; }
    public long TotalSamples { get; }
    public int HopCount => Peak.Length;
    public double HopDurationSeconds => (double)HopSize / SampleRate;
    public double DurationSeconds => TotalSamples > 0 ? (double)TotalSamples / SampleRate : 0;
    public float MaxPeak { get; }
    public bool HasSignal { get; }

    public float[] Peak { get; }
    public float[] Rms { get; }
    public float[] FluxAll { get; }
    public float[] FluxLow { get; }
    public float[] FluxMid { get; }
    public float[] FluxHigh { get; }
    public float[] EnergyLow { get; }
    public float[] EnergyMid { get; }
    public float[] EnergyHigh { get; }

    /// <summary>Center timestamp (seconds) of hop <paramref name="hopIndex"/>.</summary>
    public double HopTimeSeconds(int hopIndex) => (hopIndex + 0.5) * HopSize / SampleRate;

    /// <summary>Hop index containing <paramref name="seconds"/>.</summary>
    public int HopIndexForSeconds(double seconds) =>
        Math.Clamp((int)Math.Floor(seconds * SampleRate / HopSize), 0, Math.Max(0, HopCount - 1));

    /// <summary>Extracts features from mono IEEE 754 32-bit little-endian float PCM.</summary>
    public static AudioFeatures FromPcmF32Le(Stream pcmStream, int sampleRate = DefaultSampleRate)
    {
        const int fftSize = DefaultFftSize;
        const int hopSize = DefaultHopSize;

        var peakList = new List<float>(2048);
        var rmsList = new List<float>(2048);
        var fluxAllList = new List<float>(2048);
        var fluxLowList = new List<float>(2048);
        var fluxMidList = new List<float>(2048);
        var fluxHighList = new List<float>(2048);
        var energyLowList = new List<float>(2048);
        var energyMidList = new List<float>(2048);
        var energyHighList = new List<float>(2048);

        var windowBuf = new float[fftSize];
        var hopSamples = new float[hopSize];
        var re = new double[fftSize];
        var im = new double[fftSize];
        var prevLogMag = new double[HighEndBin + 1];

        byte[] readBuf = ArrayPool<byte>.Shared.Rent(16384);
        int byteRemainder = 0;
        byte[] remBytes = new byte[4];
        int hopFill = 0;
        long totalSamples = 0;

        void ProcessHop(int validCount)
        {
            float hopPeak = 0;
            double sumSq = 0;
            for (int i = 0; i < validCount; i++)
            {
                float s = hopSamples[i];
                if (!float.IsFinite(s)) s = 0;
                float a = MathF.Abs(s);
                if (a > hopPeak) hopPeak = a;
                sumSq += (double)s * s;
            }
            for (int i = validCount; i < hopSize; i++)
                hopSamples[i] = 0;

            float hopRms = validCount > 0 ? (float)Math.Sqrt(sumSq / validCount) : 0f;
            peakList.Add(Math.Min(1f, hopPeak));
            rmsList.Add(Math.Min(1f, hopRms));

            // Causal framing: window ends at the newest hop so spectral flux peaks right when an attack enters.
            Array.Copy(windowBuf, hopSize, windowBuf, 0, fftSize - hopSize);
            Array.Copy(hopSamples, 0, windowBuf, fftSize - hopSize, hopSize);

            for (int i = 0; i < fftSize; i++)
            {
                re[i] = windowBuf[i] * HannWindow[i];
                im[i] = 0;
            }
            FftInPlace(re, im);

            double invScale = 2.0 / fftSize;
            double fLow = 0, fMid = 0, fHigh = 0;
            double eLow = 0, eMid = 0, eHigh = 0;

            for (int k = LowStartBin; k <= HighEndBin; k++)
            {
                double mag = Math.Sqrt(re[k] * re[k] + im[k] * im[k]) * invScale;
                double logMag = Math.Log(1.0 + LogCompression * mag);
                double diff = logMag - prevLogMag[k];
                prevLogMag[k] = logMag;

                if (k <= LowEndBin)
                {
                    if (diff > 0) fLow += diff;
                    eLow += logMag;
                }
                else if (k <= MidEndBin)
                {
                    if (diff > 0) fMid += diff;
                    eMid += logMag;
                }
                else
                {
                    if (diff > 0) fHigh += diff;
                    eHigh += logMag;
                }
            }

            const int lowBins = LowEndBin - LowStartBin + 1;
            const int midBins = MidEndBin - MidStartBin + 1;
            const int highBins = HighEndBin - HighStartBin + 1;
            const int totalBins = HighEndBin - LowStartBin + 1;

            fluxLowList.Add((float)(fLow / lowBins));
            fluxMidList.Add((float)(fMid / midBins));
            fluxHighList.Add((float)(fHigh / highBins));
            fluxAllList.Add((float)((fLow + fMid + fHigh) / totalBins));
            energyLowList.Add((float)(eLow / lowBins));
            energyMidList.Add((float)(eMid / midBins));
            energyHighList.Add((float)(eHigh / highBins));
        }

        try
        {
            while (true)
            {
                int read = pcmStream.Read(readBuf, 0, readBuf.Length);
                if (read <= 0) break;

                int offset = 0;
                if (byteRemainder > 0)
                {
                    int needed = 4 - byteRemainder;
                    int take = Math.Min(needed, read);
                    Array.Copy(readBuf, 0, remBytes, byteRemainder, take);
                    byteRemainder += take;
                    offset += take;
                    if (byteRemainder == 4)
                    {
                        hopSamples[hopFill++] = BitConverter.ToSingle(remBytes, 0);
                        totalSamples++;
                        byteRemainder = 0;
                        if (hopFill == hopSize)
                        {
                            ProcessHop(hopSize);
                            hopFill = 0;
                        }
                    }
                }

                int available = read - offset;
                int fullFloats = available / 4;
                if (fullFloats > 0)
                {
                    var floatSpan = MemoryMarshal.Cast<byte, float>(readBuf.AsSpan(offset, fullFloats * 4));
                    int idx = 0;
                    while (idx < floatSpan.Length)
                    {
                        int copy = Math.Min(hopSize - hopFill, floatSpan.Length - idx);
                        floatSpan.Slice(idx, copy).CopyTo(hopSamples.AsSpan(hopFill, copy));
                        hopFill += copy;
                        idx += copy;
                        totalSamples += copy;
                        if (hopFill == hopSize)
                        {
                            ProcessHop(hopSize);
                            hopFill = 0;
                        }
                    }
                    offset += fullFloats * 4;
                }

                int trailing = read - offset;
                if (trailing > 0)
                {
                    Array.Copy(readBuf, offset, remBytes, 0, trailing);
                    byteRemainder = trailing;
                }
            }

            if (hopFill > 0)
                ProcessHop(hopFill);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(readBuf);
        }

        return new AudioFeatures(
            sampleRate,
            hopSize,
            fftSize,
            totalSamples,
            peakList.ToArray(),
            rmsList.ToArray(),
            fluxAllList.ToArray(),
            fluxLowList.ToArray(),
            fluxMidList.ToArray(),
            fluxHighList.ToArray(),
            energyLowList.ToArray(),
            energyMidList.ToArray(),
            energyHighList.ToArray());
    }

    /// <summary>Convenience helper for tests and synthetic PCM buffers.</summary>
    public static AudioFeatures FromSamples(ReadOnlySpan<float> samples, int sampleRate = DefaultSampleRate)
    {
        byte[] bytes = new byte[samples.Length * 4];
        MemoryMarshal.AsBytes(samples).CopyTo(bytes);
        using var ms = new MemoryStream(bytes, writable: false);
        return FromPcmF32Le(ms, sampleRate);
    }

    private static double[] BuildHannWindow(int size)
    {
        var w = new double[size];
        for (int i = 0; i < size; i++)
            w[i] = 0.5 * (1.0 - Math.Cos(2.0 * Math.PI * i / size));
        return w;
    }

    private static int[] BuildBitReverse(int size)
    {
        int bits = (int)Math.Log2(size);
        var rev = new int[size];
        for (int i = 0; i < size; i++)
        {
            int r = 0;
            int x = i;
            for (int b = 0; b < bits; b++)
            {
                r = (r << 1) | (x & 1);
                x >>= 1;
            }
            rev[i] = r;
        }
        return rev;
    }

    private static double[] BuildTwiddleCos(int size)
    {
        var c = new double[size / 2];
        for (int i = 0; i < c.Length; i++)
            c[i] = Math.Cos(-2.0 * Math.PI * i / size);
        return c;
    }

    private static double[] BuildTwiddleSin(int size)
    {
        var s = new double[size / 2];
        for (int i = 0; i < s.Length; i++)
            s[i] = Math.Sin(-2.0 * Math.PI * i / size);
        return s;
    }

    private static void FftInPlace(double[] re, double[] im)
    {
        int n = re.Length;
        for (int i = 0; i < n; i++)
        {
            int j = BitReverse[i];
            if (j > i)
            {
                (re[i], re[j]) = (re[j], re[i]);
                (im[i], im[j]) = (im[j], im[i]);
            }
        }

        for (int len = 2; len <= n; len <<= 1)
        {
            int half = len >> 1;
            int step = n / len;
            for (int i = 0; i < n; i += len)
            {
                int twiddleIdx = 0;
                for (int j = 0; j < half; j++)
                {
                    double wr = TwiddleCos[twiddleIdx];
                    double wi = TwiddleSin[twiddleIdx];
                    twiddleIdx += step;

                    int u = i + j;
                    int v = u + half;
                    double tr = wr * re[v] - wi * im[v];
                    double ti = wr * im[v] + wi * re[v];

                    re[v] = re[u] - tr;
                    im[v] = im[u] - ti;
                    re[u] += tr;
                    im[u] += ti;
                }
            }
        }
    }
}

/// <summary>Extracts <see cref="AudioFeatures"/> from a media file or AviSynth script using ffmpeg.</summary>
public static class AudioAnalysisExtractor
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
            "-ar", AudioFeatures.DefaultSampleRate.ToString(),
            "-f", "f32le",
            "-",
        ]);
        return args;
    }

    public static async Task<(AudioFeatures? Features, string? Error)> ExtractAsync(
        string ffmpegPath, string inputPath, bool isAviSynthScript, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo(ffmpegPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = false,
        };
        foreach (string a in BuildFfmpegArgs(inputPath, isAviSynthScript))
            psi.ArgumentList.Add(a);

        using var process = new Process { StartInfo = psi };
        try
        {
            if (!process.Start())
                return (null, "Could not start ffmpeg.");
        }
        catch (Exception ex)
        {
            return (null, $"Could not start ffmpeg: {ex.Message}");
        }

        var stderrTask = process.StandardError.ReadToEndAsync(ct);

        using var reg = ct.Register(() =>
        {
            try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
        });

        try
        {
            var features = await Task.Run(() => AudioFeatures.FromPcmF32Le(process.StandardOutput.BaseStream), ct)
                .ConfigureAwait(false);
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            string stderr = "";
            try { stderr = (await stderrTask.ConfigureAwait(false)).Trim(); } catch { /* ignore */ }
            if (ct.IsCancellationRequested)
                throw new OperationCanceledException(ct);
            if (process.ExitCode != 0)
            {
                string msg = string.IsNullOrWhiteSpace(stderr)
                    ? $"ffmpeg exited with code {process.ExitCode}."
                    : stderr;
                return (null, msg);
            }
            return (features, null);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
            throw;
        }
        catch (Exception ex)
        {
            try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
            return (null, ex.Message);
        }
    }
}

public enum OnsetBand
{
    All,
    Low,
    Mid,
    High,
}

public sealed record BeatAnalysisOptions
{
    public double MinBpm { get; init; } = 60.0;
    public double MaxBpm { get; init; } = 180.0;
    public double? BpmHint { get; init; }
    public int BeatsPerBar { get; init; } = 4;
    public int? DownbeatOffset { get; init; }
    public bool IncludeOnsets { get; init; }
    public OnsetBand OnsetBand { get; init; } = OnsetBand.All;
    public double MinOnsetStrength { get; init; } = 0.30;
    public bool IncludeSections { get; init; }
}

public sealed record BeatEvent(
    int Index,
    int Bar,
    int BeatInBar,
    int Frame,
    double Time,
    double Strength,
    bool IsDownbeat);

public sealed record OnsetEvent(
    int Frame,
    double Time,
    double Strength,
    string Band);

public sealed record AudioSection(
    int StartFrame,
    int EndFrame,
    double StartTime,
    double EndTime,
    double AvgEnergy,
    double PeakEnergy,
    double AvgRmsDb,
    double ChangeScore);

public sealed record BeatAnalysisResult(
    bool HasSignal,
    double Bpm,
    double BpmConfidence,
    IReadOnlyList<double> AlternateBpms,
    int BeatsPerBar,
    IReadOnlyList<BeatEvent> Beats,
    IReadOnlyList<OnsetEvent>? Onsets,
    IReadOnlyList<AudioSection>? Sections);

public sealed record EnvelopeOptions
{
    public int? BucketFrames { get; init; }
    public int MaxBuckets { get; init; } = 200;
    public double SilenceThresholdDb { get; init; } = -45.0;
    public double MinSilenceSeconds { get; init; } = 0.25;
}

public sealed record EnvelopeBucket(
    int StartFrame,
    int EndFrame,
    double StartTime,
    double Peak,
    double Rms,
    double RmsDb);

public sealed record SilenceInterval(
    int StartFrame,
    int EndFrame,
    double StartTime,
    double EndTime,
    double DurationSeconds);

public sealed record AudioEnvelopeResult(
    bool HasSignal,
    int BucketFrames,
    double OverallPeak,
    double OverallRmsDb,
    IReadOnlyList<EnvelopeBucket> Buckets,
    IReadOnlyList<SilenceInterval> Silences);

/// <summary>
/// Pure DSP beat, tempo, onset, section and loudness envelope analysis operating on <see cref="AudioFeatures"/>.
/// </summary>
public static class AudioAnalyzer
{
    private const double MinDb = -96.0;

    /// <summary>
    /// Analyzes beats, tempo, optional band-filtered onsets and optional energy sections in source coordinates,
    /// converting timestamps to project frames at <paramref name="fps"/>.
    /// </summary>
    public static BeatAnalysisResult AnalyzeBeats(AudioFeatures features, Rational fps, BeatAnalysisOptions? options = null)
    {
        options ??= new BeatAnalysisOptions();
        int beatsPerBar = Math.Clamp(options.BeatsPerBar, 1, 16);

        if (!features.HasSignal || features.HopCount < 8)
        {
            return new BeatAnalysisResult(
                HasSignal: features.HasSignal,
                Bpm: 0,
                BpmConfidence: 0,
                AlternateBpms: [],
                BeatsPerBar: beatsPerBar,
                Beats: [],
                Onsets: options.IncludeOnsets ? [] : null,
                Sections: options.IncludeSections ? [] : null);
        }

        int n = features.HopCount;
        double hopSec = features.HopDurationSeconds;

        // 1. Build composite onset strength envelope (spectral flux weighted toward broadband + low end).
        double[] env = BuildBeatEnvelope(features);

        // 2. Estimate tempo via autocorrelation with harmonic reinforcement and tempo prior.
        double minBpm = Math.Clamp(options.MinBpm, 30.0, 290.0);
        double maxBpm = Math.Clamp(options.MaxBpm, minBpm + 1.0, 300.0);
        if (options.BpmHint is double hint && hint > 0)
        {
            minBpm = Math.Min(minBpm, Math.Max(30.0, hint * 0.8));
            maxBpm = Math.Max(maxBpm, Math.Min(300.0, hint * 1.25));
        }

        var (bpm, exactLag, confidence, alternates) = EstimateTempo(env, hopSec, minBpm, maxBpm, options.BpmHint);

        // 3. Track globally consistent beat hops using Ellis dynamic programming.
        var beatHops = exactLag > 0
            ? TrackBeatsDp(env, features.Peak, features.MaxPeak, exactLag)
            : new List<int>();

        // 4. Score strengths & estimate bar downbeat phase.
        var beats = BuildBeatEvents(beatHops, env, features, fps, beatsPerBar, options.DownbeatOffset);

        // 5. Optional band-filtered onsets.
        IReadOnlyList<OnsetEvent>? onsets = options.IncludeOnsets
            ? DetectOnsets(features, fps, options.OnsetBand, options.MinOnsetStrength)
            : null;

        // 6. Optional energy / structural sections.
        IReadOnlyList<AudioSection>? sections = options.IncludeSections
            ? DetectSections(features, fps, beats)
            : null;

        return new BeatAnalysisResult(
            HasSignal: true,
            Bpm: Math.Round(bpm, 2),
            BpmConfidence: Math.Round(confidence, 3),
            AlternateBpms: alternates,
            BeatsPerBar: beatsPerBar,
            Beats: beats,
            Onsets: onsets,
            Sections: sections);
    }

    /// <summary>
    /// Computes bounded peak/RMS loudness buckets and silence intervals over <paramref name="startFrame"/>..<paramref name="endFrame"/>
    /// (inclusive, in source-relative project frames at <paramref name="fps"/>).
    /// </summary>
    public static AudioEnvelopeResult AnalyzeEnvelope(
        AudioFeatures features,
        Rational fps,
        int startFrame,
        int endFrame,
        EnvelopeOptions? options = null)
    {
        options ??= new EnvelopeOptions();
        int totalFrames = Math.Max(0, endFrame - startFrame + 1);
        if (totalFrames <= 0 || features.HopCount == 0)
        {
            return new AudioEnvelopeResult(false, 1, 0, MinDb, [], []);
        }

        int maxBuckets = Math.Clamp(options.MaxBuckets, 1, 1000);
        int bucketFrames = options.BucketFrames is int bf && bf >= 1
            ? Math.Max(bf, (int)Math.Ceiling((double)totalFrames / maxBuckets))
            : Math.Max(1, (int)Math.Ceiling((double)totalFrames / maxBuckets));

        double hopSec = features.HopDurationSeconds;
        var buckets = new List<EnvelopeBucket>(Math.Min(maxBuckets, (totalFrames + bucketFrames - 1) / bucketFrames));

        double overallPeak = 0;
        double overallSumSq = 0;
        int overallHopCount = 0;

        for (int f = startFrame; f <= endFrame; f += bucketFrames)
        {
            int fEnd = Math.Min(endFrame, f + bucketFrames - 1);
            double t0 = fps.SecondsFor(f);
            double t1 = fps.SecondsFor(fEnd + 1);
            int h0 = Math.Clamp((int)Math.Floor(t0 / hopSec), 0, features.HopCount - 1);
            int h1 = Math.Clamp((int)Math.Ceiling(t1 / hopSec), h0 + 1, features.HopCount);

            double bPeak = 0;
            double bSumSq = 0;
            int count = 0;
            for (int h = h0; h < h1; h++)
            {
                float p = features.Peak[h];
                float r = features.Rms[h];
                if (p > bPeak) bPeak = p;
                bSumSq += (double)r * r;
                count++;
            }
            double bRms = count > 0 ? Math.Sqrt(bSumSq / count) : 0;
            if (bPeak > overallPeak) overallPeak = bPeak;
            overallSumSq += bSumSq;
            overallHopCount += count;

            buckets.Add(new EnvelopeBucket(
                StartFrame: f,
                EndFrame: fEnd,
                StartTime: Math.Round(t0, 4),
                Peak: Math.Round(bPeak, 4),
                Rms: Math.Round(bRms, 4),
                RmsDb: Math.Round(LinearToDb(bRms), 2)));
        }

        double overallRms = overallHopCount > 0 ? Math.Sqrt(overallSumSq / overallHopCount) : 0;
        var silences = DetectSilences(features, fps, startFrame, endFrame, options.SilenceThresholdDb, options.MinSilenceSeconds);

        return new AudioEnvelopeResult(
            HasSignal: overallPeak > 1e-5,
            BucketFrames: bucketFrames,
            OverallPeak: Math.Round(overallPeak, 4),
            OverallRmsDb: Math.Round(LinearToDb(overallRms), 2),
            Buckets: buckets,
            Silences: silences);
    }

    public static double LinearToDb(double amplitude) =>
        amplitude <= 1e-5 ? MinDb : Math.Max(MinDb, 20.0 * Math.Log10(amplitude));

    // ---- Onset envelope construction ----------------------------------------------------

    private static double[] BuildBeatEnvelope(AudioFeatures f)
    {
        int n = f.HopCount;
        double[] nAll = NormalizeBand(f.FluxAll);
        double[] nLow = NormalizeBand(f.FluxLow);
        double[] nMid = NormalizeBand(f.FluxMid);
        double[] nHigh = NormalizeBand(f.FluxHigh);

        var combined = new double[n];
        for (int i = 0; i < n; i++)
            combined[i] = 0.45 * nAll[i] + 0.35 * nLow[i] + 0.15 * nMid[i] + 0.05 * nHigh[i];

        // Subtract local sliding mean (~±0.23 s) and half-wave rectify so sharp attacks pop out
        // even on heavily compressed/limited audio.
        SubtractLocalMeanAndRectify(combined, radius: 20);
        return combined;
    }

    private static double[] NormalizeBand(float[] values)
    {
        int n = values.Length;
        var result = new double[n];
        if (n == 0) return result;

        float max = 0;
        for (int i = 0; i < n; i++)
            if (values[i] > max) max = values[i];
        if (max < 1e-4f) return result;

        double scale = Percentile(values, 0.98);
        if (scale < max * 0.15) scale = max;
        if (scale <= 1e-6) return result;

        double inv = 1.0 / scale;
        for (int i = 0; i < n; i++)
            result[i] = Math.Min(2.0, values[i] * inv);
        return result;
    }

    private static void SubtractLocalMeanAndRectify(double[] data, int radius)
    {
        int n = data.Length;
        if (n == 0) return;

        var prefix = new double[n + 1];
        for (int i = 0; i < n; i++)
            prefix[i + 1] = prefix[i] + data[i];

        for (int i = 0; i < n; i++)
        {
            int a = Math.Max(0, i - radius);
            int b = Math.Min(n, i + radius + 1);
            double mean = (prefix[b] - prefix[a]) / (b - a);
            double v = data[i] - mean * 0.85;
            data[i] = v > 0 ? v : 0;
        }
    }

    // ---- Tempo estimation ---------------------------------------------------------------

    private static (double Bpm, double ExactLag, double Confidence, List<double> Alternates) EstimateTempo(
        double[] env, double hopSec, double minBpm, double maxBpm, double? bpmHint)
    {
        int n = env.Length;
        int minLag = Math.Max(2, (int)Math.Floor(60.0 / (maxBpm * hopSec)));
        int maxLag = Math.Min(n / 2, (int)Math.Ceiling(60.0 / (minBpm * hopSec)));
        if (minLag >= maxLag || maxLag < 3)
            return (0, 0, 0, []);

        int acLen = Math.Min(n - 1, Math.Max(maxLag * 3 + 2, maxLag + 2));
        var ac = new double[acLen];

        double energy0 = 0;
        for (int i = 0; i < n; i++) energy0 += env[i] * env[i];
        if (energy0 <= 1e-12)
            return (0, 0, 0, []);
        ac[0] = energy0 / n;

        for (int lag = 1; lag < acLen; lag++)
        {
            double sum = 0;
            int count = n - lag;
            for (int i = 0; i < count; i++)
                sum += env[i] * env[i + lag];
            ac[lag] = sum / count;
        }

        double bestScore = -1;
        int bestLag = minLag;
        for (int lag = minLag; lag <= maxLag; lag++)
        {
            double bpm = 60.0 / (lag * hopSec);
            double s = ac[lag];
            if (lag * 2 < acLen) s += 0.35 * ac[lag * 2];
            if (lag * 3 < acLen) s += 0.15 * ac[lag * 3];
            if (lag / 2 >= 2) s += 0.15 * ac[lag / 2];

            double prior;
            if (bpmHint is double hint && hint > 0)
            {
                double oct = Math.Log2(bpm / hint);
                prior = Math.Exp(-0.5 * (oct / 0.12) * (oct / 0.12));
            }
            else
            {
                // Gentle Ellis log-normal prior centred at 120 BPM.
                double oct = Math.Log2(bpm / 120.0);
                prior = Math.Exp(-0.5 * (oct / 1.0) * (oct / 1.0));
            }

            double score = s * prior;
            if (score > bestScore)
            {
                bestScore = score;
                bestLag = lag;
            }
        }

        // Parabolic peak interpolation around bestLag on raw autocorrelation for sub-hop BPM accuracy.
        double exactLag = bestLag;
        if (bestLag > 1 && bestLag + 1 < acLen)
        {
            double y0 = ac[bestLag - 1];
            double y1 = ac[bestLag];
            double y2 = ac[bestLag + 1];
            if (y1 >= y0 && y1 >= y2)
            {
                double denom = y0 - 2.0 * y1 + y2;
                if (Math.Abs(denom) > 1e-12)
                {
                    double delta = Math.Clamp(0.5 * (y0 - y2) / denom, -0.5, 0.5);
                    exactLag = bestLag + delta;
                }
            }
        }

        double estBpm = 60.0 / (exactLag * hopSec);
        double confidence = Math.Clamp(ac[bestLag] / Math.Max(1e-9, ac[0]), 0.0, 1.0);

        var alternates = new List<double>(2);
        double half = Math.Round(estBpm * 0.5, 2);
        double dbl = Math.Round(estBpm * 2.0, 2);
        if (half >= 40.0) alternates.Add(half);
        if (dbl <= 240.0) alternates.Add(dbl);

        return (estBpm, exactLag, confidence, alternates);
    }

    // ---- Ellis dynamic programming beat tracker -----------------------------------------

    private static List<int> TrackBeatsDp(double[] env, float[] peaks, float maxPeak, double exactLag)
    {
        int n = env.Length;
        int lagInt = Math.Max(2, (int)Math.Round(exactLag));

        // Smooth onset envelope slightly with a narrow Gaussian kernel.
        double sigma = Math.Max(1.0, exactLag / 32.0);
        int kRadius = Math.Max(1, (int)Math.Ceiling(3.0 * sigma));
        var kernel = new double[kRadius * 2 + 1];
        double kSum = 0;
        for (int i = -kRadius; i <= kRadius; i++)
        {
            double v = Math.Exp(-0.5 * (i / sigma) * (i / sigma));
            kernel[i + kRadius] = v;
            kSum += v;
        }
        for (int i = 0; i < kernel.Length; i++) kernel[i] /= kSum;

        var localScore = new double[n];
        for (int i = 0; i < n; i++)
        {
            double sum = 0;
            for (int k = -kRadius; k <= kRadius; k++)
            {
                int idx = i + k;
                if (idx >= 0 && idx < n)
                    sum += env[idx] * kernel[k + kRadius];
            }
            localScore[i] = sum;
        }

        // Normalize localScore by RMS over active hops so the DP tightness penalty is scale-invariant.
        double sumSq = 0;
        int activeCount = 0;
        for (int i = 0; i < n; i++)
        {
            if (localScore[i] > 1e-6)
            {
                sumSq += localScore[i] * localScore[i];
                activeCount++;
            }
        }
        if (activeCount == 0) return [];
        double rms = Math.Sqrt(sumSq / activeCount);
        if (rms > 1e-9)
        {
            for (int i = 0; i < n; i++) localScore[i] /= rms;
        }

        // DP recurrence: C[t] = localScore[t] + max_p (C[p] - alpha * (ln((t - p) / exactLag))^2).
        const double alpha = 100.0;
        int minStep = Math.Max(1, (int)Math.Round(0.5 * exactLag));
        int maxStep = Math.Max(minStep + 1, (int)Math.Round(2.0 * exactLag));

        var penalty = new double[maxStep + 1];
        for (int d = minStep; d <= maxStep; d++)
        {
            double r = Math.Log(d / exactLag);
            penalty[d] = alpha * r * r;
        }

        var cumScore = new double[n];
        var backlink = new int[n];
        Array.Fill(backlink, -1);

        int firstActive = 0;
        int lastActive = n - 1;
        float activeThresh = maxPeak * 0.01f;
        while (firstActive < n && peaks[firstActive] <= activeThresh) firstActive++;
        while (lastActive > firstActive && peaks[lastActive] <= activeThresh) lastActive--;

        for (int t = 0; t < n; t++)
        {
            double bestPrev = double.NegativeInfinity;
            int bestP = -1;
            int pStart = Math.Max(0, t - maxStep);
            int pEnd = t - minStep;
            for (int p = pStart; p <= pEnd; p++)
            {
                double candidate = cumScore[p] - penalty[t - p];
                if (candidate > bestPrev)
                {
                    bestPrev = candidate;
                    bestP = p;
                }
            }

            if (bestP >= 0 && bestPrev > 0)
            {
                cumScore[t] = localScore[t] + bestPrev;
                backlink[t] = bestP;
            }
            else
            {
                cumScore[t] = localScore[t];
                backlink[t] = -1;
            }
        }

        // Backtrack from the highest-scoring beat near the end of the active audio.
        int endSearchStart = Math.Max(firstActive, lastActive - (int)Math.Round(1.5 * exactLag));
        int bestEnd = lastActive;
        double bestEndScore = double.NegativeInfinity;
        for (int t = endSearchStart; t <= lastActive; t++)
        {
            if (cumScore[t] > bestEndScore)
            {
                bestEndScore = cumScore[t];
                bestEnd = t;
            }
        }

        var beats = new List<int>();
        for (int cur = bestEnd; cur >= 0; cur = backlink[cur])
        {
            if (cur >= firstActive - 2)
                beats.Add(cur);
            if (backlink[cur] < 0) break;
        }
        beats.Reverse();

        // Fine-snap each beat to an immediately adjacent sharp onset peak (±2 hops ≈ ±23 ms)
        // when one exists, keeping beats strictly increasing.
        for (int i = 0; i < beats.Count; i++)
        {
            int h = beats[i];
            int lo = Math.Max(0, h - 2);
            int hi = Math.Min(n - 1, h + 2);
            if (i > 0) lo = Math.Max(lo, beats[i - 1] + 1);
            if (i + 1 < beats.Count) hi = Math.Min(hi, beats[i + 1] - 1);
            int best = h;
            double bestVal = env[h];
            for (int k = lo; k <= hi; k++)
            {
                if (env[k] > bestVal * 1.15)
                {
                    bestVal = env[k];
                    best = k;
                }
            }
            beats[i] = best;
        }

        // Also check if there's an obvious beat right near firstActive that wasn't reached
        // because backlink stopped one period late.
        if (beats.Count > 0 && beats[0] - lagInt >= firstActive - 1)
        {
            int candidate = beats[0] - lagInt;
            if (candidate >= 0 && env[candidate] > 0.25 * rms)
                beats.Insert(0, candidate);
        }

        return beats;
    }

    private static List<BeatEvent> BuildBeatEvents(
        List<int> beatHops,
        double[] env,
        AudioFeatures features,
        Rational fps,
        int beatsPerBar,
        int? downbeatOffset)
    {
        if (beatHops.Count == 0) return [];

        // Normalize beat strengths relative to 95th percentile of beat onset values.
        var rawStrengths = new float[beatHops.Count];
        for (int i = 0; i < beatHops.Count; i++)
            rawStrengths[i] = (float)env[beatHops[i]];
        double p95 = Math.Max(1e-6, Percentile(rawStrengths, 0.95));

        var normStrengths = new double[beatHops.Count];
        for (int i = 0; i < beatHops.Count; i++)
            normStrengths[i] = Math.Clamp(rawStrengths[i] / p95, 0.0, 1.0);

        // Estimate downbeat phase if not explicitly specified.
        int phase;
        if (downbeatOffset is int explicitOffset)
        {
            phase = ((explicitOffset % beatsPerBar) + beatsPerBar) % beatsPerBar;
        }
        else if (beatsPerBar == 1 || beatHops.Count < beatsPerBar)
        {
            phase = 0;
        }
        else
        {
            double[] lowNorm = NormalizeBand(features.FluxLow);
            double bestPhaseScore = double.NegativeInfinity;
            phase = 0;
            for (int p = 0; p < beatsPerBar; p++)
            {
                double sum = 0;
                int count = 0;
                for (int i = p; i < beatHops.Count; i += beatsPerBar)
                {
                    int h = beatHops[i];
                    double localLow = lowNorm[h];
                    if (h > 0 && lowNorm[h - 1] > localLow) localLow = lowNorm[h - 1];
                    if (h + 1 < lowNorm.Length && lowNorm[h + 1] > localLow) localLow = lowNorm[h + 1];

                    double barLift = 0;
                    if (h >= 2)
                    {
                        double prevE = 0.5 * (features.EnergyLow[h - 1] + features.EnergyLow[h - 2]);
                        barLift = Math.Max(0, features.EnergyLow[h] - prevE);
                    }
                    sum += 0.55 * normStrengths[i] + 0.35 * localLow + 0.10 * barLift;
                    count++;
                }
                double avg = count > 0 ? sum / count : 0;
                if (avg > bestPhaseScore + 1e-6)
                {
                    bestPhaseScore = avg;
                    phase = p;
                }
            }
        }

        var events = new List<BeatEvent>(beatHops.Count);
        for (int i = 0; i < beatHops.Count; i++)
        {
            int h = beatHops[i];
            double time = features.HopTimeSeconds(h);
            int frame = fps.FramesFor(time);
            int shifted = i - phase;
            int beatInBar = (((shifted % beatsPerBar) + beatsPerBar) % beatsPerBar) + 1;
            int bar = shifted < 0 ? 0 : (shifted / beatsPerBar) + 1;
            events.Add(new BeatEvent(
                Index: i,
                Bar: bar,
                BeatInBar: beatInBar,
                Frame: frame,
                Time: Math.Round(time, 4),
                Strength: Math.Round(normStrengths[i], 3),
                IsDownbeat: beatInBar == 1));
        }
        return events;
    }

    // ---- Multi-band onset picking -------------------------------------------------------

    private static List<OnsetEvent> DetectOnsets(AudioFeatures features, Rational fps, OnsetBand band, double minStrength)
    {
        float[] rawBand = band switch
        {
            OnsetBand.Low => features.FluxLow,
            OnsetBand.Mid => features.FluxMid,
            OnsetBand.High => features.FluxHigh,
            _ => features.FluxAll,
        };
        string bandName = band switch
        {
            OnsetBand.Low => "low",
            OnsetBand.Mid => "mid",
            OnsetBand.High => "high",
            _ => "all",
        };

        double[] curve = NormalizeBand(rawBand);
        SubtractLocalMeanAndRectify(curve, radius: 16);

        double max = 0;
        for (int i = 0; i < curve.Length; i++)
            if (curve[i] > max) max = curve[i];
        if (max <= 1e-6) return [];

        var floatCurve = new float[curve.Length];
        for (int i = 0; i < curve.Length; i++) floatCurve[i] = (float)curve[i];
        double scale = Math.Max(1e-6, Percentile(floatCurve, 0.99));
        if (scale < max * 0.2) scale = max;

        double thresh = Math.Clamp(minStrength, 0.01, 1.0);
        int minSpacingHops = Math.Max(2, (int)Math.Round(0.055 / features.HopDurationSeconds));

        var onsets = new List<OnsetEvent>();
        int lastHop = -minSpacingHops;
        for (int i = 1; i < curve.Length - 1; i++)
        {
            if (curve[i] < curve[i - 1] || curve[i] < curve[i + 1]) continue;
            double strength = Math.Clamp(curve[i] / scale, 0.0, 1.0);
            if (strength < thresh) continue;
            if (i - lastHop < minSpacingHops)
            {
                // Replace previous peak if this one is stronger and very close.
                if (onsets.Count > 0 && strength > onsets[^1].Strength)
                {
                    double t = features.HopTimeSeconds(i);
                    onsets[^1] = new OnsetEvent(fps.FramesFor(t), Math.Round(t, 4), Math.Round(strength, 3), bandName);
                    lastHop = i;
                }
                continue;
            }
            double time = features.HopTimeSeconds(i);
            onsets.Add(new OnsetEvent(fps.FramesFor(time), Math.Round(time, 4), Math.Round(strength, 3), bandName));
            lastHop = i;
        }
        return onsets;
    }

    // ---- Coarse energy & novelty section detection --------------------------------------

    private static List<AudioSection> DetectSections(AudioFeatures features, Rational fps, List<BeatEvent> beats)
    {
        int n = features.HopCount;
        double hopSec = features.HopDurationSeconds;
        int totalFrames = Math.Max(1, fps.FramesFor(features.DurationSeconds));

        // Aggregate into ~0.5 s blocks for structural novelty.
        int blockHops = Math.Max(4, (int)Math.Round(0.5 / hopSec));
        int blockCount = Math.Max(1, (n + blockHops - 1) / blockHops);
        var bLow = new double[blockCount];
        var bMid = new double[blockCount];
        var bHigh = new double[blockCount];
        var bRms = new double[blockCount];

        for (int b = 0; b < blockCount; b++)
        {
            int h0 = b * blockHops;
            int h1 = Math.Min(n, h0 + blockHops);
            int c = h1 - h0;
            double sl = 0, sm = 0, sh = 0, sr = 0;
            for (int h = h0; h < h1; h++)
            {
                sl += features.EnergyLow[h];
                sm += features.EnergyMid[h];
                sh += features.EnergyHigh[h];
                sr += (double)features.Rms[h] * features.Rms[h];
            }
            bLow[b] = sl / c;
            bMid[b] = sm / c;
            bHigh[b] = sh / c;
            bRms[b] = Math.Sqrt(sr / c);
        }

        // Compute boundary novelty (L2 difference between preceding and following windows).
        int win = Math.Clamp(blockCount / 6, 2, 8); // 1 s .. 4 s each side
        var novelty = new double[blockCount];
        double maxNovelty = 0;
        for (int b = win; b <= blockCount - win; b++)
        {
            double lPrev = 0, mPrev = 0, hPrev = 0, rPrev = 0;
            double lNext = 0, mNext = 0, hNext = 0, rNext = 0;
            for (int k = 1; k <= win; k++)
            {
                lPrev += bLow[b - k]; mPrev += bMid[b - k]; hPrev += bHigh[b - k]; rPrev += bRms[b - k];
                lNext += bLow[b + k - 1]; mNext += bMid[b + k - 1]; hNext += bHigh[b + k - 1]; rNext += bRms[b + k - 1];
            }
            double inv = 1.0 / win;
            double dl = (lNext - lPrev) * inv;
            double dm = (mNext - mPrev) * inv;
            double dh = (hNext - hPrev) * inv;
            double dr = ((rNext - rPrev) * inv) * 4.0;
            double dist = Math.Sqrt(dl * dl + dm * dm + dh * dh + dr * dr);
            novelty[b] = dist;
            if (dist > maxNovelty) maxNovelty = dist;
        }

        var boundaries = new List<(int Frame, double ChangeScore)> { (0, 0.0) };
        if (maxNovelty > 0.15 && blockCount >= win * 2 + 1)
        {
            int minSectionBlocks = Math.Max(win, 4); // >= 2 s minimum section length
            int lastB = 0;
            for (int b = win; b <= blockCount - win; b++)
            {
                if (novelty[b] < novelty[b - 1] || (b + 1 < blockCount && novelty[b] < novelty[b + 1])) continue;
                double norm = novelty[b] / maxNovelty;
                if (norm < 0.35 || novelty[b] < 0.18) continue;
                if (b - lastB < minSectionBlocks)
                {
                    if (boundaries.Count > 1 && norm > boundaries[^1].ChangeScore)
                    {
                        int frame = SnapToNearestBeat(fps.FramesFor(b * blockHops * hopSec), beats, fps);
                        if (frame > boundaries[^2].Frame)
                        {
                            boundaries[^1] = (frame, Math.Round(norm, 3));
                            lastB = b;
                        }
                    }
                    continue;
                }
                int snapped = SnapToNearestBeat(fps.FramesFor(b * blockHops * hopSec), beats, fps);
                if (snapped > boundaries[^1].Frame && snapped < totalFrames - 1)
                {
                    boundaries.Add((snapped, Math.Round(norm, 3)));
                    lastB = b;
                }
            }
        }

        double trackMaxRms = 1e-6;
        for (int h = 0; h < n; h++)
            if (features.Rms[h] > trackMaxRms) trackMaxRms = features.Rms[h];

        var sections = new List<AudioSection>(boundaries.Count);
        for (int i = 0; i < boundaries.Count; i++)
        {
            int startF = boundaries[i].Frame;
            int endF = i + 1 < boundaries.Count ? boundaries[i + 1].Frame - 1 : Math.Max(startF, totalFrames - 1);
            double t0 = fps.SecondsFor(startF);
            double t1 = fps.SecondsFor(endF + 1);
            int h0 = Math.Clamp((int)Math.Floor(t0 / hopSec), 0, n - 1);
            int h1 = Math.Clamp((int)Math.Ceiling(t1 / hopSec), h0 + 1, n);

            double sumSq = 0;
            double peakRms = 0;
            for (int h = h0; h < h1; h++)
            {
                double r = features.Rms[h];
                sumSq += r * r;
                if (r > peakRms) peakRms = r;
            }
            double avgRms = Math.Sqrt(sumSq / (h1 - h0));
            sections.Add(new AudioSection(
                StartFrame: startF,
                EndFrame: endF,
                StartTime: Math.Round(t0, 4),
                EndTime: Math.Round(t1, 4),
                AvgEnergy: Math.Round(Math.Clamp(avgRms / trackMaxRms, 0, 1), 3),
                PeakEnergy: Math.Round(Math.Clamp(peakRms / trackMaxRms, 0, 1), 3),
                AvgRmsDb: Math.Round(LinearToDb(avgRms), 2),
                ChangeScore: boundaries[i].ChangeScore));
        }
        return sections;
    }

    private static int SnapToNearestBeat(int frame, List<BeatEvent> beats, Rational fps)
    {
        if (beats.Count == 0) return frame;
        int maxSnapFrames = Math.Max(1, fps.FramesFor(0.45));
        int best = frame;
        int bestDist = maxSnapFrames + 1;
        for (int i = 0; i < beats.Count; i++)
        {
            int d = Math.Abs(beats[i].Frame - frame);
            if (d < bestDist)
            {
                bestDist = d;
                best = beats[i].Frame;
            }
        }
        return best;
    }

    // ---- Silence interval detection -----------------------------------------------------

    private static List<SilenceInterval> DetectSilences(
        AudioFeatures features,
        Rational fps,
        int startFrame,
        int endFrame,
        double thresholdDb,
        double minSilenceSeconds)
    {
        double hopSec = features.HopDurationSeconds;
        double threshLin = Math.Pow(10.0, thresholdDb / 20.0);
        int hStart = Math.Clamp((int)Math.Floor(fps.SecondsFor(startFrame) / hopSec), 0, features.HopCount - 1);
        int hEnd = Math.Clamp((int)Math.Ceiling(fps.SecondsFor(endFrame + 1) / hopSec), hStart + 1, features.HopCount);

        var silences = new List<SilenceInterval>();
        int runStart = -1;

        void Flush(int runEndExclusive)
        {
            if (runStart < 0) return;
            double t0 = Math.Max(fps.SecondsFor(startFrame), runStart * hopSec);
            double t1 = Math.Min(fps.SecondsFor(endFrame + 1), runEndExclusive * hopSec);
            double dur = t1 - t0;
            if (dur >= minSilenceSeconds)
            {
                int sf = Math.Clamp(fps.FramesFor(t0), startFrame, endFrame);
                int ef = Math.Clamp(Math.Max(sf, fps.FramesFor(t1) - 1), sf, endFrame);
                silences.Add(new SilenceInterval(
                    StartFrame: sf,
                    EndFrame: ef,
                    StartTime: Math.Round(t0, 4),
                    EndTime: Math.Round(t1, 4),
                    DurationSeconds: Math.Round(dur, 4)));
            }
            runStart = -1;
        }

        for (int h = hStart; h < hEnd; h++)
        {
            if (features.Rms[h] <= threshLin)
            {
                if (runStart < 0) runStart = h;
            }
            else
            {
                Flush(h);
            }
        }
        Flush(hEnd);
        return silences;
    }

    private static double Percentile(float[] values, double p)
    {
        if (values.Length == 0) return 0;
        var copy = new float[values.Length];
        Array.Copy(values, copy, values.Length);
        Array.Sort(copy);
        int idx = Math.Clamp((int)Math.Floor(p * (copy.Length - 1)), 0, copy.Length - 1);
        return copy[idx];
    }

    /// <summary>
    /// Filters and maps a source-space <see cref="BeatAnalysisResult"/> through <paramref name="map"/>
    /// into timeline frames restricted to [<paramref name="rangeStart"/>, <paramref name="rangeEnd"/>].
    /// </summary>
    public static BeatAnalysisResult MapBeatsToTimeline(
        BeatAnalysisResult source,
        AudioTimeMap map,
        Rational fps,
        int rangeStart,
        int rangeEnd)
    {
        if (map.IsIdentity)
        {
            var filteredBeats = source.Beats
                .Where(b => b.Frame >= rangeStart && b.Frame <= rangeEnd)
                .ToList();
            List<OnsetEvent>? filteredOnsets = source.Onsets?
                .Where(o => o.Frame >= rangeStart && o.Frame <= rangeEnd)
                .ToList();
            List<AudioSection>? filteredSections = source.Sections == null ? null : ClipSections(source.Sections, rangeStart, rangeEnd, fps);
            return source with
            {
                Beats = filteredBeats,
                Onsets = filteredOnsets,
                Sections = filteredSections,
            };
        }

        double srcStartSec = fps.SecondsFor(map.SourceIn);
        double srcEndSec = fps.SecondsFor(map.SourceIn + map.SourceLength);
        int clipMinFrame = Math.Max(rangeStart, map.TimelineStart);
        int clipMaxFrame = Math.Min(rangeEnd, map.TimelineEnd);

        var mappedBeats = new List<BeatEvent>();
        int beatIdx = 0;
        for (int lp = 0; lp < map.Loops; lp++)
        {
            double loopTlStartSec = fps.SecondsFor(map.TimelineStart + lp * map.OneLoopLength);
            foreach (var b in source.Beats)
            {
                if (b.Time < srcStartSec - 1e-6 || b.Time >= srcEndSec) continue;
                double tlTime = loopTlStartSec + (b.Time - srcStartSec) / map.Speed;
                int tlFrame = fps.FramesFor(tlTime);
                if (tlFrame < clipMinFrame || tlFrame > clipMaxFrame) continue;
                mappedBeats.Add(b with
                {
                    Index = beatIdx++,
                    Frame = tlFrame,
                    Time = Math.Round(tlTime, 4),
                });
            }
        }

        List<OnsetEvent>? mappedOnsets = null;
        if (source.Onsets != null)
        {
            mappedOnsets = new List<OnsetEvent>();
            for (int lp = 0; lp < map.Loops; lp++)
            {
                double loopTlStartSec = fps.SecondsFor(map.TimelineStart + lp * map.OneLoopLength);
                foreach (var o in source.Onsets)
                {
                    if (o.Time < srcStartSec - 1e-6 || o.Time >= srcEndSec) continue;
                    double tlTime = loopTlStartSec + (o.Time - srcStartSec) / map.Speed;
                    int tlFrame = fps.FramesFor(tlTime);
                    if (tlFrame < clipMinFrame || tlFrame > clipMaxFrame) continue;
                    mappedOnsets.Add(o with
                    {
                        Frame = tlFrame,
                        Time = Math.Round(tlTime, 4),
                    });
                }
            }
        }

        List<AudioSection>? mappedSections = null;
        if (source.Sections != null)
        {
            mappedSections = new List<AudioSection>();
            for (int lp = 0; lp < map.Loops; lp++)
            {
                double loopTlStartSec = fps.SecondsFor(map.TimelineStart + lp * map.OneLoopLength);
                foreach (var s in source.Sections)
                {
                    double ovStart = Math.Max(s.StartTime, srcStartSec);
                    double ovEnd = Math.Min(s.EndTime, srcEndSec);
                    if (ovEnd <= ovStart) continue;
                    double tlStart = loopTlStartSec + (ovStart - srcStartSec) / map.Speed;
                    double tlEnd = loopTlStartSec + (ovEnd - srcStartSec) / map.Speed;
                    int sf = Math.Max(clipMinFrame, fps.FramesFor(tlStart));
                    int ef = Math.Min(clipMaxFrame, Math.Max(sf, fps.FramesFor(tlEnd) - 1));
                    if (sf > clipMaxFrame || ef < clipMinFrame) continue;
                    mappedSections.Add(s with
                    {
                        StartFrame = sf,
                        EndFrame = ef,
                        StartTime = Math.Round(fps.SecondsFor(sf), 4),
                        EndTime = Math.Round(fps.SecondsFor(ef + 1), 4),
                    });
                }
            }
        }

        double scaledBpm = Math.Round(source.Bpm * map.Speed, 2);
        var scaledAlternates = source.AlternateBpms
            .Select(a => Math.Round(a * map.Speed, 2))
            .Where(a => a >= 30.0 && a <= 300.0)
            .ToList();

        return source with
        {
            HasSignal = source.HasSignal && (mappedBeats.Count > 0 || (mappedOnsets?.Count ?? 0) > 0 || clipMaxFrame >= clipMinFrame),
            Bpm = scaledBpm,
            AlternateBpms = scaledAlternates,
            Beats = mappedBeats,
            Onsets = mappedOnsets,
            Sections = mappedSections,
        };
    }

    /// <summary>
    /// Computes an envelope over timeline frames [<paramref name="rangeStart"/>, <paramref name="rangeEnd"/>]
    /// mapped through <paramref name="map"/> (handling clip start offset, source In/Out trim, speed and loops).
    /// </summary>
    public static AudioEnvelopeResult AnalyzeMappedEnvelope(
        AudioFeatures features,
        AudioTimeMap map,
        Rational fps,
        int rangeStart,
        int rangeEnd,
        EnvelopeOptions? options = null)
    {
        if (map.IsIdentity)
            return AnalyzeEnvelope(features, fps, rangeStart, rangeEnd, options);

        options ??= new EnvelopeOptions();
        int totalFrames = Math.Max(0, rangeEnd - rangeStart + 1);
        if (totalFrames <= 0 || features.HopCount == 0)
            return new AudioEnvelopeResult(false, 1, 0, MinDb, [], []);

        int maxBuckets = Math.Clamp(options.MaxBuckets, 1, 1000);
        int bucketFrames = options.BucketFrames is int bf && bf >= 1
            ? Math.Max(bf, (int)Math.Ceiling((double)totalFrames / maxBuckets))
            : Math.Max(1, (int)Math.Ceiling((double)totalFrames / maxBuckets));

        double hopSec = features.HopDurationSeconds;
        double srcInSec = fps.SecondsFor(map.SourceIn);
        double threshLin = Math.Pow(10.0, options.SilenceThresholdDb / 20.0);

        (double Peak, double Rms) SampleFrame(int tlFrame)
        {
            if (tlFrame < map.TimelineStart || tlFrame > map.TimelineEnd) return (0, 0);
            int rel = tlFrame - map.TimelineStart;
            int loopOffset = map.OneLoopLength > 0 ? rel % map.OneLoopLength : rel;
            double t0 = srcInSec + fps.SecondsFor(loopOffset) * map.Speed;
            double t1 = srcInSec + fps.SecondsFor(loopOffset + 1) * map.Speed;
            int h0 = (int)Math.Floor(t0 / hopSec);
            int h1 = (int)Math.Ceiling(t1 / hopSec);
            if (h1 <= 0 || h0 >= features.HopCount) return (0, 0);
            h0 = Math.Clamp(h0, 0, features.HopCount - 1);
            h1 = Math.Clamp(h1, h0 + 1, features.HopCount);
            double p = 0, sumSq = 0;
            for (int h = h0; h < h1; h++)
            {
                if (features.Peak[h] > p) p = features.Peak[h];
                double r = features.Rms[h];
                sumSq += r * r;
            }
            return (p, Math.Sqrt(sumSq / (h1 - h0)));
        }

        var buckets = new List<EnvelopeBucket>(Math.Min(maxBuckets, (totalFrames + bucketFrames - 1) / bucketFrames));
        double overallPeak = 0;
        double overallSumSq = 0;
        int overallCount = 0;

        for (int f = rangeStart; f <= rangeEnd; f += bucketFrames)
        {
            int fEnd = Math.Min(rangeEnd, f + bucketFrames - 1);
            double bPeak = 0, bSumSq = 0;
            int bCount = 0;
            for (int tf = f; tf <= fEnd; tf++)
            {
                var (p, r) = SampleFrame(tf);
                if (p > bPeak) bPeak = p;
                bSumSq += r * r;
                bCount++;
            }
            double bRms = bCount > 0 ? Math.Sqrt(bSumSq / bCount) : 0;
            if (bPeak > overallPeak) overallPeak = bPeak;
            overallSumSq += bSumSq;
            overallCount += bCount;

            buckets.Add(new EnvelopeBucket(
                StartFrame: f,
                EndFrame: fEnd,
                StartTime: Math.Round(fps.SecondsFor(f), 4),
                Peak: Math.Round(bPeak, 4),
                Rms: Math.Round(bRms, 4),
                RmsDb: Math.Round(LinearToDb(bRms), 2)));
        }

        // Frame-level silence detection in timeline coordinates.
        var silences = new List<SilenceInterval>();
        int runStart = -1;
        void FlushSilence(int runEndInclusive)
        {
            if (runStart < 0) return;
            double t0 = fps.SecondsFor(runStart);
            double t1 = fps.SecondsFor(runEndInclusive + 1);
            double dur = t1 - t0;
            if (dur >= options.MinSilenceSeconds)
            {
                silences.Add(new SilenceInterval(
                    StartFrame: runStart,
                    EndFrame: runEndInclusive,
                    StartTime: Math.Round(t0, 4),
                    EndTime: Math.Round(t1, 4),
                    DurationSeconds: Math.Round(dur, 4)));
            }
            runStart = -1;
        }
        for (int tf = rangeStart; tf <= rangeEnd; tf++)
        {
            var (_, r) = SampleFrame(tf);
            if (r <= threshLin)
            {
                if (runStart < 0) runStart = tf;
            }
            else
            {
                FlushSilence(tf - 1);
            }
        }
        FlushSilence(rangeEnd);

        double overallRms = overallCount > 0 ? Math.Sqrt(overallSumSq / overallCount) : 0;
        return new AudioEnvelopeResult(
            HasSignal: overallPeak > 1e-5,
            BucketFrames: bucketFrames,
            OverallPeak: Math.Round(overallPeak, 4),
            OverallRmsDb: Math.Round(LinearToDb(overallRms), 2),
            Buckets: buckets,
            Silences: silences);
    }

    private static List<AudioSection> ClipSections(IReadOnlyList<AudioSection> sections, int rangeStart, int rangeEnd, Rational fps)
    {
        var list = new List<AudioSection>();
        foreach (var s in sections)
        {
            int sf = Math.Max(rangeStart, s.StartFrame);
            int ef = Math.Min(rangeEnd, s.EndFrame);
            if (sf > ef) continue;
            list.Add(s with
            {
                StartFrame = sf,
                EndFrame = ef,
                StartTime = Math.Round(fps.SecondsFor(sf), 4),
                EndTime = Math.Round(fps.SecondsFor(ef + 1), 4),
            });
        }
        return list;
    }
}

/// <summary>Maps source audio frames/seconds onto timeline placement (trim, start offset, speed, loops).</summary>
public sealed record AudioTimeMap(
    int TimelineStart,
    int TimelineLength,
    int SourceIn,
    int SourceLength,
    double Speed,
    int Loops,
    int OneLoopLength,
    bool IsWholeSource = false)
{
    public int TimelineEnd => TimelineStart + Math.Max(0, TimelineLength) - 1;
    public bool IsIdentity =>
        IsWholeSource && TimelineStart == 0 && SourceIn == 0 && Loops == 1 && Math.Abs(Speed - 1.0) < 1e-9;

    public static AudioTimeMap Identity(int totalFrames) =>
        new(0, totalFrames, 0, totalFrames, 1.0, 1, totalFrames, IsWholeSource: true);
}
