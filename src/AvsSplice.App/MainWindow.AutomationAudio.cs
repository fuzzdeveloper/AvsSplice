// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.IO;
using System.Text;
using System.Text.Json;
using AvsSplice.App.Automation;
using AvsSplice.App.Preview;
using AvsSplice.Automation.Contracts;
using AvsSplice.Core.Generation;
using AvsSplice.Core.Media;
using AvsSplice.Core.Model;

namespace AvsSplice.App;

public partial class MainWindow
{
    private sealed record ResolvedAudioSource(
        AudioTargetInfo Target,
        AudioTimeMap TimeMap,
        int TotalFrames,
        double DurationSeconds,
        bool KnownSilent,
        string? MediaPath,
        bool IsAviSynthScript,
        string? ScriptText,
        string? ScriptTag);

    internal async Task<object> AutomationAnalyzeBeatsAsync(
        string? mediaId,
        string? timelineId,
        string? itemId,
        int? startFrame,
        int? endFrame,
        BeatAnalysisOptions options,
        bool downbeatsOnly,
        string? outputPath,
        bool overwrite,
        CancellationToken cancellationToken)
    {
        string? fullOutputPath = outputPath == null ? null : ResolveAnalysisOutputPath(outputPath, overwrite);
        var fps = _project.Settings.Fps;
        var resolved = ResolveAudioSource(mediaId, timelineId, itemId, fps);
        var (features, totalFrames, durationSeconds) = await ExtractFeaturesAsync(resolved, fps, cancellationToken)
            .ConfigureAwait(true);

        var (rangeStart, rangeEnd) = ValidateAudioRange(resolved, totalFrames, startFrame, endFrame);

        if (features == null || !features.HasSignal || totalFrames <= 0)
        {
            var silentResult = new AnalyzeBeatsResult
            {
                Target = resolved.Target,
                Fps = ToFpsInfo(fps),
                DurationSeconds = Math.Round(durationSeconds, 4),
                TotalFrames = totalFrames,
                RangeStartFrame = rangeStart,
                RangeEndFrame = rangeEnd,
                HasSignal = false,
                Bpm = 0,
                BpmConfidence = 0,
                AlternateBpms = [],
                BeatsPerBar = options.BeatsPerBar,
                Beats = [],
                Onsets = options.IncludeOnsets ? [] : null,
                Sections = options.IncludeSections ? [] : null,
                Revisions = CurrentRevisions,
            };
            return FinishAnalyzeBeatsResult(silentResult, downbeatsOnly, fullOutputPath);
        }

        // Run pure DSP off the UI thread.
        var timeMap = resolved.TimeMap.IsIdentity ? AudioTimeMap.Identity(totalFrames) : resolved.TimeMap;
        var analyzed = await Task.Run(() =>
        {
            var raw = AudioAnalyzer.AnalyzeBeats(features, fps, options);
            return AudioAnalyzer.MapBeatsToTimeline(raw, timeMap, fps, rangeStart, rangeEnd);
        }, cancellationToken).ConfigureAwait(true);

        var result = new AnalyzeBeatsResult
        {
            Target = resolved.Target,
            Fps = ToFpsInfo(fps),
            DurationSeconds = Math.Round(durationSeconds, 4),
            TotalFrames = totalFrames,
            RangeStartFrame = rangeStart,
            RangeEndFrame = rangeEnd,
            HasSignal = analyzed.HasSignal,
            Bpm = analyzed.Bpm,
            BpmConfidence = analyzed.BpmConfidence,
            AlternateBpms = analyzed.AlternateBpms.ToList(),
            BeatsPerBar = analyzed.BeatsPerBar,
            Beats = analyzed.Beats.Select(b => new BeatEventDto
            {
                Index = b.Index,
                Bar = b.Bar,
                BeatInBar = b.BeatInBar,
                Frame = b.Frame,
                Time = b.Time,
                Strength = b.Strength,
                IsDownbeat = b.IsDownbeat,
            }).ToList(),
            Onsets = analyzed.Onsets?.Select(o => new OnsetEventDto
            {
                Frame = o.Frame,
                Time = o.Time,
                Strength = o.Strength,
                Band = o.Band,
            }).ToList(),
            Sections = analyzed.Sections?.Select(s => new AudioSectionDto
            {
                StartFrame = s.StartFrame,
                EndFrame = s.EndFrame,
                StartTime = s.StartTime,
                EndTime = s.EndTime,
                AvgEnergy = s.AvgEnergy,
                PeakEnergy = s.PeakEnergy,
                AvgRmsDb = s.AvgRmsDb,
                ChangeScore = s.ChangeScore,
            }).ToList(),
            Revisions = CurrentRevisions,
        };
        return FinishAnalyzeBeatsResult(result, downbeatsOnly, fullOutputPath);
    }

    private string ResolveAnalysisOutputPath(string outputPath, bool overwrite)
    {
        if (string.IsNullOrWhiteSpace(outputPath))
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                "outputPath must not be empty.");
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(Path.IsPathRooted(outputPath)
                ? outputPath
                : Path.Combine(ProjectWorkingDirectory, outputPath));
        }
        catch (Exception ex)
        {
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                $"outputPath is not valid: {ex.Message}");
        }
        if (Directory.Exists(fullPath))
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                "outputPath points to a directory; provide a file path.");
        if (File.Exists(fullPath) && !overwrite)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.TargetExists,
                $"{Path.GetFileName(fullPath)} already exists; pass overwrite: true to replace it.",
                new { path = fullPath });
        return fullPath;
    }

    private static object FinishAnalyzeBeatsResult(AnalyzeBeatsResult result, bool downbeatsOnly, string? fullOutputPath)
    {
        if (downbeatsOnly)
        {
            int index = 0;
            result.Beats = result.Beats
                .Where(b => b.IsDownbeat)
                .Select(b =>
                {
                    b.Index = index++;
                    return b;
                })
                .ToList();
        }
        if (fullOutputPath == null)
            return result;

        string json = JsonSerializer.Serialize(result, AutomationProtocol.Json);
        byte[] bytes = new UTF8Encoding(false).GetBytes(json);
        try
        {
            string? dir = Path.GetDirectoryName(fullOutputPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllBytes(fullOutputPath, bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.OperationFailed,
                $"Could not write outputPath '{fullOutputPath}': {ex.Message}",
                new { path = fullOutputPath });
        }
        List<string> keys;
        using (var doc = JsonDocument.Parse(json))
            keys = doc.RootElement.EnumerateObject().Select(p => p.Name).ToList();
        return new AnalyzeBeatsSavedResult
        {
            OutputPath = fullOutputPath,
            Bytes = bytes.LongLength,
            Keys = keys,
            Counts = new AnalyzeBeatsCounts
            {
                Beats = result.Beats.Count,
                Downbeats = result.Beats.Count(b => b.IsDownbeat),
                Onsets = result.Onsets?.Count ?? 0,
                Sections = result.Sections?.Count ?? 0,
            },
            Target = result.Target,
            Fps = result.Fps,
            DurationSeconds = result.DurationSeconds,
            TotalFrames = result.TotalFrames,
            RangeStartFrame = result.RangeStartFrame,
            RangeEndFrame = result.RangeEndFrame,
            HasSignal = result.HasSignal,
            Bpm = result.Bpm,
            BpmConfidence = result.BpmConfidence,
            AlternateBpms = result.AlternateBpms,
            BeatsPerBar = result.BeatsPerBar,
            Revisions = result.Revisions,
        };
    }

    internal async Task<GetAudioEnvelopeResult> AutomationGetAudioEnvelopeAsync(
        string? mediaId,
        string? timelineId,
        string? itemId,
        int? startFrame,
        int? endFrame,
        EnvelopeOptions options,
        CancellationToken cancellationToken)
    {
        var fps = _project.Settings.Fps;
        var resolved = ResolveAudioSource(mediaId, timelineId, itemId, fps);
        var (features, totalFrames, durationSeconds) = await ExtractFeaturesAsync(resolved, fps, cancellationToken)
            .ConfigureAwait(true);

        var (rangeStart, rangeEnd) = ValidateAudioRange(resolved, totalFrames, startFrame, endFrame);

        if (features == null || totalFrames <= 0)
        {
            return new GetAudioEnvelopeResult
            {
                Target = resolved.Target,
                Fps = ToFpsInfo(fps),
                DurationSeconds = Math.Round(durationSeconds, 4),
                TotalFrames = totalFrames,
                RangeStartFrame = rangeStart,
                RangeEndFrame = rangeEnd,
                HasSignal = false,
                BucketFrames = options.BucketFrames ?? 1,
                OverallPeak = 0,
                OverallRmsDb = -96.0,
                Buckets = [],
                Silences = [],
                Revisions = CurrentRevisions,
            };
        }

        var timeMap = resolved.TimeMap.IsIdentity ? AudioTimeMap.Identity(totalFrames) : resolved.TimeMap;
        var env = await Task.Run(
            () => AudioAnalyzer.AnalyzeMappedEnvelope(features, timeMap, fps, rangeStart, rangeEnd, options),
            cancellationToken).ConfigureAwait(true);

        return new GetAudioEnvelopeResult
        {
            Target = resolved.Target,
            Fps = ToFpsInfo(fps),
            DurationSeconds = Math.Round(durationSeconds, 4),
            TotalFrames = totalFrames,
            RangeStartFrame = rangeStart,
            RangeEndFrame = rangeEnd,
            HasSignal = env.HasSignal,
            BucketFrames = env.BucketFrames,
            OverallPeak = env.OverallPeak,
            OverallRmsDb = env.OverallRmsDb,
            Buckets = env.Buckets.Select(b => new EnvelopeBucketDto
            {
                StartFrame = b.StartFrame,
                EndFrame = b.EndFrame,
                StartTime = b.StartTime,
                Peak = b.Peak,
                Rms = b.Rms,
                RmsDb = b.RmsDb,
            }).ToList(),
            Silences = env.Silences.Select(s => new SilenceIntervalDto
            {
                StartFrame = s.StartFrame,
                EndFrame = s.EndFrame,
                StartTime = s.StartTime,
                EndTime = s.EndTime,
                DurationSeconds = s.DurationSeconds,
            }).ToList(),
            Revisions = CurrentRevisions,
        };
    }

    private ResolvedAudioSource ResolveAudioSource(string? mediaId, string? timelineId, string? itemId, Rational fps)
    {
        if (mediaId != null && (timelineId != null || itemId != null))
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                "Specify either mediaId or timelineId/itemId, not both.");

        // Case 1: media bin item.
        if (mediaId != null)
        {
            var media = _project.FindMedia(mediaId)
                ?? throw new AutomationCommandException(AutomationProtocol.ErrorCodes.ItemNotFound,
                    $"Media item '{mediaId}' was not found.", new { mediaId });
            if (media.Kind == MediaKind.Image)
                throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                    $"Media item '{mediaId}' is an image and has no audio.", new { mediaId });

            MediaItem? effective = ResolveMediaForAnalysis(media);
            int estimatedFrames = media.FramesAt(fps) ?? 0;
            double estimatedDur = media.Info is { DurationSeconds: > 0 } ? media.Info.DurationSeconds : fps.SecondsFor(estimatedFrames);
            var target = new AudioTargetInfo { Kind = "media", MediaId = media.Id };

            if (effective == null)
            {
                return new ResolvedAudioSource(
                    target, AudioTimeMap.Identity(estimatedFrames), estimatedFrames, estimatedDur,
                    KnownSilent: true, null, false, null, null);
            }
            if (!File.Exists(effective.Path))
                throw new AutomationCommandException(AutomationProtocol.ErrorCodes.FileNotFound,
                    $"Audio source file was not found on disk: {effective.Path}", new { mediaId = effective.Id, path = effective.Path });

            return new ResolvedAudioSource(
                target, AudioTimeMap.Identity(estimatedFrames), estimatedFrames, estimatedDur,
                KnownSilent: false, effective.Path, effective.IsScript, null, null);
        }

        // Case 2: timeline or item on timeline.
        FlushRegenTimer();
        string targetTimelineId = timelineId ?? ActiveTimelineId;
        Timeline tl;
        if (targetTimelineId == "root")
        {
            tl = _project.Timeline;
        }
        else if (_project.FindGroup(targetTimelineId) is { } group)
        {
            tl = group.Content;
        }
        else
        {
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.TimelineNotFound,
                $"Timeline '{targetTimelineId}' was not found.", new { timelineId = targetTimelineId });
        }

        // Subcase 2a: whole timeline/group mix.
        if (itemId == null)
        {
            var g = GenerateScriptForAutomation(targetTimelineId, render444: false);
            if (g.Errors.Count > 0)
                throw new AutomationCommandException(AutomationProtocol.ErrorCodes.ScriptError,
                    "The composition has script errors; fix them before analyzing audio.",
                    new { timelineId = targetTimelineId, problems = ToProblemsState(g) });
            if (g.FrameCount <= 0)
                throw new AutomationCommandException(AutomationProtocol.ErrorCodes.NoFrames,
                    "The timeline has no frames to analyze.", new { timelineId = targetTimelineId });

            string script = $"SetWorkingDir({AvsSyntax.Quote(ProjectWorkingDirectory)})\n" + g.Text;
            var target = new AudioTargetInfo { Kind = "timeline", TimelineId = targetTimelineId };
            return new ResolvedAudioSource(
                target, AudioTimeMap.Identity(g.FrameCount), g.FrameCount, fps.SecondsFor(g.FrameCount),
                KnownSilent: false, null, true, script, targetTimelineId);
        }

        // Subcase 2b: specific AudioClip on timeline.
        if (tl.Audio.FirstOrDefault(a => a.Id == itemId) is { } audioClip)
        {
            var media = _project.FindMedia(audioClip.MediaId)
                ?? throw new AutomationCommandException(AutomationProtocol.ErrorCodes.ItemNotFound,
                    $"Media item '{audioClip.MediaId}' referenced by audio clip '{itemId}' was not found.",
                    new { timelineId = targetTimelineId, itemId, mediaId = audioClip.MediaId });
            if (!File.Exists(media.Path))
                throw new AutomationCommandException(AutomationProtocol.ErrorCodes.FileNotFound,
                    $"Audio file was not found on disk: {media.Path}",
                    new { timelineId = targetTimelineId, itemId, mediaId = media.Id, path = media.Path });

            var map = new AudioTimeMap(
                TimelineStart: audioClip.Start,
                TimelineLength: audioClip.Length,
                SourceIn: audioClip.In,
                SourceLength: Math.Max(1, audioClip.Out - audioClip.In + 1),
                Speed: 1.0,
                Loops: 1,
                OneLoopLength: audioClip.Length);
            var target = new AudioTargetInfo
            {
                Kind = "audio",
                TimelineId = targetTimelineId,
                ItemId = audioClip.Id,
                MediaId = media.Id,
            };
            return new ResolvedAudioSource(
                target, map, audioClip.Length, fps.SecondsFor(audioClip.Length),
                KnownSilent: false, media.Path, media.IsScript, null, null);
        }

        // Subcase 2c: specific main-track Segment on timeline.
        int segIdx = tl.Main.FindIndex(s => s.Id == itemId);
        if (segIdx >= 0)
        {
            var seg = tl.Main[segIdx];
            var (starts, _) = tl.LayoutMain();
            int segStart = segIdx < starts.Length ? starts[segIdx] : 0;
            var (speedNum, speedDen) = seg.SpeedRatio;
            double speed = (double)speedNum / speedDen;
            int loops = Math.Max(1, seg.Loops);
            int oneLoopLen = Math.Max(1, seg.SpeedLength(seg.SourceLength));
            var map = new AudioTimeMap(
                TimelineStart: segStart,
                TimelineLength: seg.Length,
                SourceIn: seg.In,
                SourceLength: Math.Max(1, seg.SourceLength),
                Speed: speed,
                Loops: loops,
                OneLoopLength: oneLoopLen);
            var target = new AudioTargetInfo
            {
                Kind = "segment",
                TimelineId = targetTimelineId,
                ItemId = seg.Id,
                MediaId = seg.IsBlank || seg.IsGroup ? null : seg.MediaId,
            };

            if (seg.IsBlank)
            {
                return new ResolvedAudioSource(
                    target, map, seg.Length, fps.SecondsFor(seg.Length),
                    KnownSilent: true, null, false, null, null);
            }

            if (seg.IsGroup)
            {
                var group = _project.FindGroup(seg.GroupId!)
                    ?? throw new AutomationCommandException(AutomationProtocol.ErrorCodes.TimelineNotFound,
                        $"Group '{seg.GroupId}' referenced by segment '{itemId}' was not found.",
                        new { timelineId = targetTimelineId, itemId, groupId = seg.GroupId });
                var g = ScriptGenerator.GenerateGroup(_project, group, GeneratorOptions(false));
                if (g.Errors.Count > 0)
                    throw new AutomationCommandException(AutomationProtocol.ErrorCodes.ScriptError,
                        "The group composition has script errors; fix them before analyzing audio.",
                        new { timelineId = group.Id, problems = ToProblemsState(g) });
                if (g.FrameCount <= 0)
                    return new ResolvedAudioSource(target, map, seg.Length, fps.SecondsFor(seg.Length),
                        KnownSilent: true, null, false, null, null);

                string script = $"SetWorkingDir({AvsSyntax.Quote(ProjectWorkingDirectory)})\n" + g.Text;
                return new ResolvedAudioSource(
                    target, map, seg.Length, fps.SecondsFor(seg.Length),
                    KnownSilent: false, null, true, script, group.Id);
            }

            var media = _project.FindMedia(seg.MediaId)
                ?? throw new AutomationCommandException(AutomationProtocol.ErrorCodes.ItemNotFound,
                    $"Media item '{seg.MediaId}' referenced by segment '{itemId}' was not found.",
                    new { timelineId = targetTimelineId, itemId, mediaId = seg.MediaId });

            MediaItem? effective = ResolveMediaForAnalysis(media);
            if (effective == null)
            {
                return new ResolvedAudioSource(
                    target, map, seg.Length, fps.SecondsFor(seg.Length),
                    KnownSilent: true, null, false, null, null);
            }
            if (!File.Exists(effective.Path))
                throw new AutomationCommandException(AutomationProtocol.ErrorCodes.FileNotFound,
                    $"Audio source file was not found on disk: {effective.Path}",
                    new { timelineId = targetTimelineId, itemId, mediaId = effective.Id, path = effective.Path });

            return new ResolvedAudioSource(
                target, map, seg.Length, fps.SecondsFor(seg.Length),
                KnownSilent: false, effective.Path, effective.IsScript, null, null);
        }

        if (tl.Overlays.Any(o => o.Id == itemId) || tl.Texts.Any(t => t.Id == itemId))
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                $"Item '{itemId}' is an overlay or text item and does not contribute audio.",
                new { timelineId = targetTimelineId, itemId });

        throw new AutomationCommandException(AutomationProtocol.ErrorCodes.ItemNotFound,
            $"Item '{itemId}' was not found on timeline '{targetTimelineId}'.",
            new { timelineId = targetTimelineId, itemId });
    }

    private MediaItem? ResolveMediaForAnalysis(MediaItem media)
    {
        if (media.Kind == MediaKind.Image) return null;
        if (media.Kind == MediaKind.Video && media.AudioReplacementId is { } repId &&
            _project.FindMedia(repId) is { } rep)
        {
            if (rep.Kind == MediaKind.Audio || rep.Info?.HasAudio != false)
                return rep;
        }
        if (media.Kind == MediaKind.Audio) return media;
        // Video with known HasAudio == false is silent; unprobed video (Info == null) is attempted via ffmpeg.
        return media.Info is { HasAudio: false } ? null : media;
    }

    private async Task<(AudioFeatures? Features, int TotalFrames, double DurationSeconds)> ExtractFeaturesAsync(
        ResolvedAudioSource resolved, Rational fps, CancellationToken ct)
    {
        if (resolved.KnownSilent)
            return (null, resolved.TotalFrames, resolved.DurationSeconds);

        if (string.IsNullOrEmpty(Tools.Ffmpeg) || !File.Exists(Tools.Ffmpeg))
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidState,
                "ffmpeg.exe was not found. Configure it in File → Options.");

        (AudioFeatures? features, string? error) = resolved.ScriptText != null
            ? await _audioAnalysis.GetScriptFeaturesAsync(resolved.ScriptText, resolved.ScriptTag ?? "tl", ct).ConfigureAwait(true)
            : await _audioAnalysis.GetMediaFeaturesAsync(resolved.MediaPath!, resolved.IsAviSynthScript, ct).ConfigureAwait(true);

        if (features == null)
        {
            string msg = error ?? "Audio extraction failed.";
            // A video file with no audio stream returns an empty output error from ffmpeg; treat as silent.
            if (!resolved.IsAviSynthScript &&
                (msg.Contains("does not contain any stream", StringComparison.OrdinalIgnoreCase) ||
                 msg.Contains("matches no streams", StringComparison.OrdinalIgnoreCase)))
            {
                return (null, resolved.TotalFrames, resolved.DurationSeconds);
            }

            string code = resolved.IsAviSynthScript &&
                          (msg.Contains("avisynth", StringComparison.OrdinalIgnoreCase) ||
                           msg.Contains("script error", StringComparison.OrdinalIgnoreCase))
                ? AutomationProtocol.ErrorCodes.ScriptError
                : AutomationProtocol.ErrorCodes.OperationFailed;
            throw new AutomationCommandException(code, $"Could not extract audio for analysis: {msg}");
        }

        if (resolved.Target.Kind == "media")
        {
            int frames = features.DurationSeconds > 0
                ? Math.Max(1, fps.FramesFor(features.DurationSeconds))
                : resolved.TotalFrames;
            double dur = features.DurationSeconds > 0 ? features.DurationSeconds : resolved.DurationSeconds;
            return (features, frames, dur);
        }

        return (features, resolved.TotalFrames, resolved.DurationSeconds);
    }

    private static (int Start, int End) ValidateAudioRange(
        ResolvedAudioSource resolved, int totalFrames, int? startFrame, int? endFrame)
    {
        int defaultStart = resolved.TimeMap.IsIdentity ? 0 : resolved.TimeMap.TimelineStart;
        int defaultEnd = resolved.TimeMap.IsIdentity
            ? Math.Max(0, totalFrames - 1)
            : Math.Max(defaultStart, resolved.TimeMap.TimelineEnd);

        int start = startFrame ?? defaultStart;
        int end = endFrame ?? defaultEnd;

        if (start < 0)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                "startFrame must be >= 0.");
        if (end < start)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                $"endFrame ({end}) must be >= startFrame ({start}).");
        return (start, end);
    }
}
