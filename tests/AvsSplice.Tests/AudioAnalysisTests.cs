// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using AvsSplice.App;
using AvsSplice.Core.Media;
using AvsSplice.Core.Model;

namespace AvsSplice.Tests;

public sealed class AudioAnalysisTests
{
    private const int Sr = AudioFeatures.DefaultSampleRate;

    /// <summary>Synthesizes a percussive beat track with optional accented bar-1 kicks.</summary>
    private static float[] SynthesizeBeatTrack(double bpm, double durationSeconds, int beatsPerBar = 4, bool accentDownbeats = true)
    {
        int totalSamples = (int)Math.Round(durationSeconds * Sr);
        var samples = new float[totalSamples];
        double beatPeriod = 60.0 / bpm;

        int beatIdx = 0;
        for (double t = 0.0; t < durationSeconds - 0.05; t += beatPeriod, beatIdx++)
        {
            int startSample = (int)Math.Round(t * Sr);
            bool isDownbeat = accentDownbeats && (beatIdx % beatsPerBar == 0);
            double amp = isDownbeat ? 0.95 : 0.60;
            int burstLen = Math.Min((int)(0.09 * Sr), totalSamples - startSample);
            for (int i = 0; i < burstLen; i++)
            {
                double dt = (double)i / Sr;
                double env = Math.Exp(-dt * (isDownbeat ? 28.0 : 40.0));
                // Swept kick (140 Hz -> 55 Hz) plus click transient so both low and broadband flux fire.
                double freq = 55.0 + 85.0 * Math.Exp(-dt * 35.0);
                double kick = Math.Sin(2.0 * Math.PI * freq * dt);
                double click = i < 120 ? Math.Sin(2.0 * Math.PI * 1800.0 * dt) * 0.45 * (1.0 - i / 120.0) : 0.0;
                samples[startSample + i] = Math.Clamp(samples[startSample + i] + (float)(amp * env * (kick + click)), -1f, 1f);
            }
        }
        return samples;
    }

    [Fact]
    public void Detects120BpmBeatsAndDownbeatsWithinOneFrame()
    {
        float[] pcm = SynthesizeBeatTrack(bpm: 120.0, durationSeconds: 8.0, beatsPerBar: 4, accentDownbeats: true);
        var features = AudioFeatures.FromSamples(pcm, Sr);
        var fps = new Rational(30, 1);

        var result = AudioAnalyzer.AnalyzeBeats(features, fps, new BeatAnalysisOptions
        {
            BeatsPerBar = 4,
            IncludeOnsets = true,
        });

        Assert.True(result.HasSignal);
        Assert.InRange(result.Bpm, 118.5, 121.5);
        Assert.True(result.BpmConfidence > 0.3, $"Expected clear confidence, got {result.BpmConfidence}");
        Assert.InRange(result.Beats.Count, 14, 17);

        // Expected beats every 0.5 s = every 15 frames at 30 fps.
        foreach (var beat in result.Beats)
        {
            double nearestHalfSec = Math.Round(beat.Time * 2.0) / 2.0;
            double errorSec = Math.Abs(beat.Time - nearestHalfSec);
            Assert.True(errorSec <= 0.035, $"Beat {beat.Index} at {beat.Time:F3}s missed grid {nearestHalfSec:F3}s by {errorSec:F3}s");

            int expectedFrame = fps.FramesFor(nearestHalfSec);
            Assert.InRange(Math.Abs(beat.Frame - expectedFrame), 0, 1);
        }

        // Accented downbeats land on even integer seconds (0, 2, 4, 6 s).
        var downbeats = result.Beats.Where(b => b.IsDownbeat).ToList();
        Assert.NotEmpty(downbeats);
        foreach (var db in downbeats)
        {
            double nearestBar = Math.Round(db.Time / 2.0) * 2.0;
            Assert.True(Math.Abs(db.Time - nearestBar) <= 0.04,
                $"Downbeat at {db.Time:F3}s did not align with bar start {nearestBar:F3}s");
        }
    }

    [Fact]
    public void DetectsBeatsThroughBrickwalledCompression()
    {
        // Constant loud mid-range pad + 128 BPM sub-kick, hard-limited so broadband peak amplitude is completely flat!
        const double bpm = 128.0;
        const double dur = 8.0;
        int totalSamples = (int)Math.Round(dur * Sr);
        var pcm = new float[totalSamples];
        double period = 60.0 / bpm;

        for (int i = 0; i < totalSamples; i++)
        {
            double t = (double)i / Sr;
            // Loud sustained chord/pad (always near full scale).
            double pad = 0.85 * Math.Sin(2.0 * Math.PI * 440.0 * t)
                       + 0.65 * Math.Sin(2.0 * Math.PI * 660.0 * t)
                       + 0.45 * Math.Sin(2.0 * Math.PI * 880.0 * t);
            double beatPos = t % period;
            double kick = beatPos < 0.08
                ? 1.8 * Math.Exp(-beatPos * 35.0) * Math.Sin(2.0 * Math.PI * (65.0 + 70.0 * Math.Exp(-beatPos * 40.0)) * beatPos)
                : 0.0;
            // Brick-wall hard limiter: every hop peak is pegged near ~0.95.
            double mixed = Math.Tanh((pad + kick) * 2.5) * 0.95;
            pcm[i] = (float)mixed;
        }

        var features = AudioFeatures.FromSamples(pcm, Sr);
        // Verify raw peaks are indeed brick-walled (minimum hop peak > 0.85 across the track).
        Assert.True(features.Peak.Skip(4).Take(features.HopCount - 8).Min() > 0.85f);

        var result = AudioAnalyzer.AnalyzeBeats(features, Rational.Fps30);
        Assert.True(result.HasSignal);
        Assert.InRange(result.Bpm, 125.0, 131.0);
        Assert.InRange(result.Beats.Count, 15, 19);
    }

    [Fact]
    public void BpmHintDisambiguatesHalfTimeAndDoubleTime()
    {
        float[] pcm = SynthesizeBeatTrack(bpm: 140.0, durationSeconds: 8.0, beatsPerBar: 4, accentDownbeats: true);
        var features = AudioFeatures.FromSamples(pcm, Sr);

        var fast = AudioAnalyzer.AnalyzeBeats(features, Rational.Fps30, new BeatAnalysisOptions { BpmHint = 140.0 });
        var half = AudioAnalyzer.AnalyzeBeats(features, Rational.Fps30, new BeatAnalysisOptions { BpmHint = 70.0 });

        Assert.InRange(fast.Bpm, 136.0, 144.0);
        Assert.InRange(half.Bpm, 67.0, 73.0);
    }

    [Fact]
    public void MultiBandOnsetsSeparateKickFromHiHat()
    {
        // Low kick (75 Hz) at 0.5, 1.5, 2.5, 3.5 s; High hat (6500 Hz) at 1.0, 2.0, 3.0 s.
        int totalSamples = 4 * Sr;
        var pcm = new float[totalSamples];

        void AddBurst(double sec, double freq, double decay)
        {
            int start = (int)Math.Round(sec * Sr);
            int len = Math.Min((int)(0.07 * Sr), totalSamples - start);
            for (int i = 0; i < len; i++)
            {
                double dt = (double)i / Sr;
                pcm[start + i] += (float)(0.85 * Math.Exp(-dt * decay) * Math.Sin(2.0 * Math.PI * freq * dt));
            }
        }

        foreach (double t in new[] { 0.5, 1.5, 2.5, 3.5 }) AddBurst(t, 75.0, 35.0);
        foreach (double t in new[] { 1.0, 2.0, 3.0 }) AddBurst(t, 6500.0, 60.0);

        var features = AudioFeatures.FromSamples(pcm, Sr);
        var low = AudioAnalyzer.AnalyzeBeats(features, Rational.Fps30, new BeatAnalysisOptions
        {
            IncludeOnsets = true,
            OnsetBand = OnsetBand.Low,
            MinOnsetStrength = 0.35,
        });
        var high = AudioAnalyzer.AnalyzeBeats(features, Rational.Fps30, new BeatAnalysisOptions
        {
            IncludeOnsets = true,
            OnsetBand = OnsetBand.High,
            MinOnsetStrength = 0.35,
        });

        Assert.NotNull(low.Onsets);
        Assert.NotNull(high.Onsets);
        Assert.All(low.Onsets!, o => Assert.Equal("low", o.Band));
        Assert.All(high.Onsets!, o => Assert.Equal("high", o.Band));

        // Every kick time (~0.5, 1.5, 2.5, 3.5) should appear in low onsets and NOT in high onsets.
        foreach (double kt in new[] { 0.5, 1.5, 2.5, 3.5 })
            Assert.Contains(low.Onsets!, o => Math.Abs(o.Time - kt) <= 0.04);
        foreach (double ht in new[] { 1.0, 2.0, 3.0 })
            Assert.Contains(high.Onsets!, o => Math.Abs(o.Time - ht) <= 0.04);
        Assert.DoesNotContain(low.Onsets!, o => Math.Abs(o.Time - 1.0) <= 0.04 || Math.Abs(o.Time - 2.0) <= 0.04);
        Assert.DoesNotContain(high.Onsets!, o => Math.Abs(o.Time - 0.5) <= 0.04 || Math.Abs(o.Time - 1.5) <= 0.04);
    }

    [Fact]
    public void SectionDetectionFindsQuietToLoudDropAndRelativeEnergy()
    {
        // 0..4s quiet verse, 4..8s loud chorus/drop, 8..12s quiet outro.
        int totalSamples = 12 * Sr;
        var pcm = new float[totalSamples];
        for (int i = 0; i < totalSamples; i++)
        {
            double t = (double)i / Sr;
            double amp = (t >= 4.0 && t < 8.0) ? 0.9 : 0.12;
            double sig = Math.Sin(2.0 * Math.PI * 110.0 * t) * 0.6 + Math.Sin(2.0 * Math.PI * 550.0 * t) * 0.4;
            pcm[i] = (float)(amp * sig);
        }

        var features = AudioFeatures.FromSamples(pcm, Sr);
        var result = AudioAnalyzer.AnalyzeBeats(features, Rational.Fps30, new BeatAnalysisOptions { IncludeSections = true });

        Assert.NotNull(result.Sections);
        Assert.True(result.Sections!.Count >= 3, $"Expected >= 3 sections, got {result.Sections.Count}");
        var loudest = result.Sections.OrderByDescending(s => s.AvgEnergy).First();
        // Loudest section should span the 4..8s chorus (frames ~120..240).
        Assert.InRange(loudest.StartFrame, 90, 150);
        Assert.InRange(loudest.EndFrame, 210, 270);
        Assert.True(loudest.AvgEnergy > 0.7);
    }

    [Fact]
    public void EnvelopeDetectsSilenceIntervalsAndRespectsBucketCap()
    {
        // 0..2s tone, 2..4s silence, 4..6s tone (at 30 fps: silence is frames 60..119).
        int totalSamples = 6 * Sr;
        var pcm = new float[totalSamples];
        for (int i = 0; i < totalSamples; i++)
        {
            double t = (double)i / Sr;
            if (t < 2.0 || t >= 4.0)
                pcm[i] = (float)(0.5 * Math.Sin(2.0 * Math.PI * 440.0 * t));
        }

        var features = AudioFeatures.FromSamples(pcm, Sr);
        var env = AudioAnalyzer.AnalyzeEnvelope(features, Rational.Fps30, startFrame: 0, endFrame: 179, new EnvelopeOptions
        {
            MaxBuckets = 30,
            SilenceThresholdDb = -40.0,
            MinSilenceSeconds = 0.5,
        });

        Assert.True(env.HasSignal);
        Assert.True(env.Buckets.Count <= 30);
        Assert.InRange(env.OverallPeak, 0.45, 0.55);
        var silence = Assert.Single(env.Silences);
        Assert.InRange(silence.StartFrame, 58, 62);
        Assert.InRange(silence.EndFrame, 117, 121);
        Assert.InRange(silence.DurationSeconds, 1.85, 2.05);
    }

    [Fact]
    public void PureSilenceProducesEmptyAnalysis()
    {
        var features = AudioFeatures.FromSamples(new float[3 * Sr], Sr);
        var beats = AudioAnalyzer.AnalyzeBeats(features, Rational.Fps30, new BeatAnalysisOptions
        {
            IncludeOnsets = true,
            IncludeSections = true,
        });

        Assert.False(beats.HasSignal);
        Assert.Equal(0, beats.Bpm);
        Assert.Empty(beats.Beats);
        Assert.Empty(beats.Onsets!);
        Assert.Empty(beats.Sections!);
    }

    [Fact]
    public void MapBeatsAndEnvelopeHandleTrimOffsetSpeedAndLoops()
    {
        // 120 BPM source = beats every 15 frames at 30 fps (frames 0, 15, 30, 45, 60, 75, 90, 105, ...).
        float[] pcm = SynthesizeBeatTrack(bpm: 120.0, durationSeconds: 6.0);
        var features = AudioFeatures.FromSamples(pcm, Sr);
        var fps = Rational.Fps30;
        var raw = AudioAnalyzer.AnalyzeBeats(features, fps);

        // Clip uses source frames [30..89] (60 source frames = 2.0 s), played at 2x speed (30 frames/loop) x 2 loops = 60 timeline frames,
        // placed at timeline Start = 100 (timeline frames 100..159).
        var map = new AudioTimeMap(
            TimelineStart: 100,
            TimelineLength: 60,
            SourceIn: 30,
            SourceLength: 60,
            Speed: 2.0,
            Loops: 2,
            OneLoopLength: 30);

        var mapped = AudioAnalyzer.MapBeatsToTimeline(raw, map, fps, rangeStart: 100, rangeEnd: 159);
        Assert.InRange(mapped.Bpm, 236.0, 244.0); // 120 * 2x speed
        Assert.All(mapped.Beats, b => Assert.InRange(b.Frame, 100, 159));
        // Should contain beats in both loop 1 (100..129) and loop 2 (130..159).
        Assert.Contains(mapped.Beats, b => b.Frame < 130);
        Assert.Contains(mapped.Beats, b => b.Frame >= 130);

        // Mapped envelope outside clip bounds should be silent, inside should have signal.
        var env = AudioAnalyzer.AnalyzeMappedEnvelope(features, map, fps, rangeStart: 80, rangeEnd: 159, new EnvelopeOptions
        {
            BucketFrames = 10,
            MaxBuckets = 50,
            MinSilenceSeconds = 0.3,
        });
        Assert.True(env.HasSignal);
        Assert.Equal(0, env.Buckets[0].Peak); // frames 80..89 before clip start
        Assert.Contains(env.Buckets, b => b.StartFrame >= 100 && b.Peak > 0.3);
        Assert.Contains(env.Silences, s => s.StartFrame == 80 && s.EndFrame == 99);
    }

    [Fact]
    public async Task ExtractsRealMediaFilesViaFfmpegWhenAvailable()
    {
        string? ffmpeg = Tools.Ffmpeg;
        if (string.IsNullOrEmpty(ffmpeg) || !File.Exists(ffmpeg)) return;

        string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        string audioFile = Path.Combine(repoRoot, "tests", "testmedia", "7seconds-audio-only.m4a");
        if (!File.Exists(audioFile)) return;

        var (features, error) = await AudioAnalysisExtractor.ExtractAsync(ffmpeg, audioFile, isAviSynthScript: false);
        Assert.Null(error);
        Assert.NotNull(features);
        Assert.True(features!.DurationSeconds > 5.0);
        Assert.True(features.HopCount > 100);

        var env = AudioAnalyzer.AnalyzeEnvelope(features, Rational.Fps30, 0, Rational.Fps30.FramesFor(features.DurationSeconds) - 1);
        Assert.NotEmpty(env.Buckets);
    }
}
