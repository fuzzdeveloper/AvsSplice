// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.IO;
using AvsSplice.App.Automation;
using AvsSplice.Automation.Contracts;
using AvsSplice.Core;
using AvsSplice.Core.Media;
using AvsSplice.Core.Model;

namespace AvsSplice.App;

internal sealed record MediaMeasureOutcome(bool Measured, string? Error);

public partial class MainWindow
{
    // ---- Media automation tools -------------------------------------------------------------

    private string ResolveAutomationMediaPath(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                "Media paths must not be empty.");
        try
        {
            return Path.GetFullPath(Path.IsPathRooted(raw) ? raw : Path.Combine(ProjectWorkingDirectory, raw));
        }
        catch (Exception ex)
        {
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                $"Media path '{raw}' is not valid: {ex.Message}");
        }
    }

    private MediaItem RequireAutomationMedia(string mediaId, string fieldName = "mediaId")
    {
        if (string.IsNullOrWhiteSpace(mediaId))
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                $"{fieldName} is required and must not be empty.");
        return _project.FindMedia(mediaId)
            ?? throw new AutomationCommandException(AutomationProtocol.ErrorCodes.ItemNotFound,
                $"Media '{mediaId}' was not found.", new Dictionary<string, object?> { [fieldName] = mediaId });
    }

    internal async Task<JobState> AutomationMediaImportAsync(List<string> rawPaths, double waitSeconds,
        CancellationToken ct)
    {
        EnsureAutomationNoDialog();
        if (rawPaths.Count == 0)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                "paths must contain at least one media file path.");
        var paths = rawPaths.Select(ResolveAutomationMediaPath).ToList();
        var project = _project;
        return await StartAutomationMediaJobAsync("mediaImport",
            (jobId, token) => RunMediaImportJobAsync(jobId, token, paths), waitSeconds, ct).ConfigureAwait(true);
    }

    private async Task<(object Result, List<string>? Warnings)> RunMediaImportJobAsync(string jobId,
        CancellationToken ct, List<string> paths)
    {
        var project = _project;
        var warnings = new List<string>();
        var added = new List<MediaItem>();
        var measureErrors = new Dictionary<string, string>(StringComparer.Ordinal);
        MediaProber? prober = null;
        bool warnedMissingProbe = false;
        int total = Math.Max(1, paths.Count);

        for (int i = 0; i < paths.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            EnsureMediaJobProject(project);
            string path = paths[i];
            string name = Path.GetFileName(path);
            _automationJobs.Progress(jobId, i / (double)total, $"Reading {name}");

            if (Path.GetExtension(path).Equals(".avsi", StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add($"{name}: script libraries (.avsi) cannot be imported; choose an .avs file that returns a video clip.");
                continue;
            }
            if (_project.Media.FirstOrDefault(m => string.Equals(m.Path, path, StringComparison.OrdinalIgnoreCase)) is { } existing)
            {
                added.Add(existing);
                continue;
            }
            bool script = MediaItem.IsScriptPath(path);
            if (script && IsOwnGeneratedScript(path))
            {
                warnings.Add($"{name}: can't import this project's own generated script.");
                continue;
            }
            if (!script && prober == null)
            {
                if (Tools.Ffprobe is { } ffprobe) prober = new MediaProber(ffprobe);
                else
                {
                    if (!warnedMissingProbe)
                    {
                        warnings.Add("ffprobe.exe was not found. Set its location in File → Options.");
                        warnedMissingProbe = true;
                    }
                    continue;
                }
            }
            if (!File.Exists(path))
            {
                warnings.Add($"{name}: file not found.");
                continue;
            }

            SetStatus($"Reading {name}…");
            MediaInfo info;
            int? nativeFrames = null;
            try
            {
                if (script)
                {
                    _automationJobs.Progress(jobId, (i + 0.2) / total, $"Measuring {name}");
                    var avs = await _measurer.MeasureAsync(path, ct).ConfigureAwait(true);
                    EnsureMediaJobProject(project);
                    if (!avs.HasVideo || avs.FrameCount <= 0 || avs.Fps <= 0)
                    {
                        warnings.Add($"{name}: must return a clip with video frames.");
                        continue;
                    }
                    info = MediaInfoFromScript(avs);
                    nativeFrames = avs.FrameCount;
                }
                else
                {
                    _automationJobs.Progress(jobId, (i + 0.2) / total, $"Probing {name}");
                    info = await prober!.ProbeAsync(path, ct).ConfigureAwait(true);
                    EnsureMediaJobProject(project);
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                EnsureMediaJobProject(project);
                warnings.Add($"Could not import {name}: {FirstLine(ex.Message)}");
                continue;
            }

            if (_project.Media.FirstOrDefault(m => SamePath(m.Path, path)) is { } raced)
            {
                added.Add(raced);
                continue;
            }
            if (script && IsOwnGeneratedScript(path))
            {
                warnings.Add($"{name}: can't import this project's own generated script.");
                continue;
            }
            var kind = script ? MediaKind.Video : MediaProber.GuessKind(path, info);
            if (kind != MediaKind.Audio && !info.HasVideo || kind == MediaKind.Audio && !info.HasAudio)
            {
                warnings.Add($"{name}: has no usable video or audio stream.");
                continue;
            }

            Checkpoint("Import media");
            var item = new MediaItem { Id = _project.NewId("m"), Path = path, Kind = kind, Info = info };
            item.CaptureFileStamp(path);
            _project.Media.Add(item);
            if (_matchFirstClip && kind == MediaKind.Video)
            {
                SetMatchFirstClip(false);
                Edits.ApplySettings(_project, Edits.MatchMedia(_project.Settings, info));
                SetStatus($"Project format set from {item.FileName}: {_project.Settings.Width}×{_project.Settings.Height} @ {Dialogs.ProjectSettingsDialog.FormatFps(_project.Settings.Fps)} fps"
                          + (info.IsVariableFrameRate ? " (variable frame rate source – kept the project frame rate)" : ""));
            }
            else SetStatus($"Imported {item.FileName}.");
            if (nativeFrames != null && info.Fps == _project.Settings.Fps)
            {
                item.FrameCount = nativeFrames;
                item.FrameCountFps = info.Fps;
            }
            added.Add(item);
            ProjectChanged();
            SelectMedia(item.Id);

            await MeasureForAutomationJobAsync(jobId, project, item, warnings, measureErrors, ct,
                (i + 0.5) / total, $"Measuring {item.FileName}").ConfigureAwait(true);
            _automationJobs.Progress(jobId, (i + 1) / total, $"Imported {item.FileName}");
        }

        // Existing items returned by the import also get measured when needed.
        foreach (var item in added.Distinct().ToList())
        {
            if (item.Kind is MediaKind.Image or MediaKind.Audio) continue;
            if (_project.FindMedia(item.Id) != item) continue;
            if (measureErrors.ContainsKey(item.Id)) continue;
            if (item.IsMeasured(_project.Settings.Fps)) continue;
            await MeasureForAutomationJobAsync(jobId, project, item, warnings, measureErrors, ct,
                null, $"Measuring {item.FileName}").ConfigureAwait(true);
        }

        EnsureMediaJobProject(project);
        var unique = new List<MediaItem>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in added)
        {
            if (!seen.Add(item.Id)) continue;
            if (_project.FindMedia(item.Id) != item)
            {
                warnings.Add($"{item.FileName}: was removed before the import finished.");
                continue;
            }
            unique.Add(item);
        }
        if (unique.Count == 0)
        {
            string message = warnings.Count > 0
                ? $"No media files could be imported: {warnings[0]}"
                : "No media files could be imported.";
            _automationJobs.SetWarnings(jobId, warnings);
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.OperationFailed,
                message, new { warnings });
        }
        var result = new MediaJobResult
        {
            MediaIds = unique.Select(m => m.Id).ToList(),
            Items = unique.Select(m => ToMediaJobItem(m, measureErrors.GetValueOrDefault(m.Id))).ToList(),
            Warnings = warnings,
        };
        return (result, warnings);
    }

    internal async Task<JobState> AutomationMediaRefreshAsync(string mediaId, double waitSeconds,
        CancellationToken ct)
    {
        EnsureAutomationNoDialog();
        var item = RequireAutomationMedia(mediaId);
        return await StartAutomationMediaJobAsync("mediaRefresh",
            (jobId, token) => RunMediaRefreshJobAsync(jobId, token, _project, item), waitSeconds, ct)
            .ConfigureAwait(true);
    }

    private async Task<(object Result, List<string>? Warnings)> RunMediaRefreshJobAsync(string jobId,
        CancellationToken ct, Project project, MediaItem item)
    {
        var warnings = new List<string>();
        var measureErrors = new Dictionary<string, string>(StringComparer.Ordinal);
        string path = item.Path;
        string name = item.FileName;
        if (!File.Exists(path))
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.FileNotFound,
                $"{name}: file not found.", new { mediaId = item.Id, path });

        _automationJobs.Progress(jobId, 0.1, $"Reading {name}");
        _mediaStatus[item.Id] = ("Reading…", false);
        RefreshBin();
        bool checkpointed = false;
        try
        {
            MediaInfo info;
            int? scriptFrames = null;
            if (item.IsScript)
            {
                var avs = await _measurer.MeasureAsync(path, ct).ConfigureAwait(true);
                EnsureMediaJobLive(project, item, path);
                if (!avs.HasVideo || avs.FrameCount <= 0 || avs.Fps <= 0)
                    throw new AutomationCommandException(AutomationProtocol.ErrorCodes.OperationFailed,
                        $"{name}: must return a clip with video frames.");
                info = MediaInfoFromScript(avs);
                scriptFrames = avs.FrameCount;
            }
            else
            {
                if (Tools.Ffprobe is not { } ffprobe)
                    throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidState,
                        "ffprobe.exe was not found. Set its location in File → Options.");
                _automationJobs.Progress(jobId, 0.35, $"Probing {name}");
                info = await new MediaProber(ffprobe).ProbeAsync(path, ct).ConfigureAwait(true);
                EnsureMediaJobLive(project, item, path);
            }

            var before = item.Info;
            var oldFrameCount = item.FrameCount;
            var oldFrameCountFps = item.FrameCountFps;
            bool infoChanged = !info.SameAs(before);
            bool timingChanged = before == null || before.Fps != info.Fps ||
                                 Math.Abs(before.DurationSeconds - info.DurationSeconds) > 0.001;
            bool scriptFrameSet = scriptFrames is int && info.Fps == _project.Settings.Fps;
            bool scriptFrameChanged = scriptFrameSet &&
                (item.FrameCount != scriptFrames || item.FrameCountFps != info.Fps);
            bool resetFrames = !scriptFrameSet && item.Kind == MediaKind.Video &&
                (timingChanged || item.FrameCount == null || item.FrameCountFps != _project.Settings.Fps);
            bool resetActually = resetFrames && (item.FrameCount != null || item.FrameCountFps != null);
            bool measuredAfter = scriptFrameSet || (!resetFrames && item.IsMeasured(_project.Settings.Fps));
            bool willMeasure = item.Kind == MediaKind.Video && !measuredAfter;
            bool checkpointNeeded = infoChanged || scriptFrameChanged || resetActually || willMeasure;
            if (checkpointNeeded)
            {
                Checkpoint("Refresh media");
                checkpointed = true;
            }
            var beforeRanges = SnapshotMediaMainRanges(project, item.Id);
            item.Info = info;
            item.CaptureFileStamp(path);
            if (scriptFrames is int frames && info.Fps == _project.Settings.Fps)
            {
                item.FrameCount = frames;
                item.FrameCountFps = info.Fps;
                ClampSegmentsToMedia(item, frames);
            }
            else if (resetFrames)
            {
                item.FrameCount = null;
                item.FrameCountFps = null;
            }
            _mediaStatus.Remove(item.Id);
            RefreshBin();

            await MeasureForAutomationJobAsync(jobId, project, item, warnings, measureErrors, ct,
                0.6, $"Measuring {name}").ConfigureAwait(true);
            EnsureMediaJobLive(project, item, path);

            bool frameCountChanged = item.FrameCount != oldFrameCount || item.FrameCountFps != oldFrameCountFps;
            var clamped = new List<(string TimelineId, string SegmentId, int OldOut, int NewOut)>();
            foreach (var (timelineId, segmentId, oldOut) in beforeRanges)
            {
                var segment = FindMediaSegment(project, timelineId, segmentId);
                if (segment != null && segment.Out < oldOut)
                    clamped.Add((timelineId, segmentId, oldOut, segment.Out));
            }
            foreach (var c in clamped)
                warnings.Add($"{name}: clamped segment {c.SegmentId} on timeline {c.TimelineId}: " +
                             $"out {c.OldOut} -> {c.NewOut} (frameCount {item.FrameCount}).");
            bool mutated = infoChanged || frameCountChanged || clamped.Count > 0;
            if (!mutated && checkpointed)
            {
                _history.DiscardLastCheckpoint();
                checkpointed = false;
            }
            if (mutated)
            {
                _dirty = true;
                TouchProject();
                _openTimelineScript = null;
                RefreshAll();
                ScheduleRegenerate();
                if (_sourceMedia == item && _mode == PreviewMode.Source)
                    ShowSource(item, _sourceSegment, keepFrame: Preview.CurrentFrame);
                SetStatus(infoChanged ? $"{name}: media info updated." : $"{name}: media refreshed.");
            }
            else if (_mediaStatus.TryGetValue(item.Id, out var status) && status.Error)
                SetStatus($"{name}: {status.Text}.");
            else SetStatus($"{name}: file is unchanged.");
        }
        catch (OperationCanceledException) { throw; }
        catch (AutomationCommandException ex)
        {
            if (ReferenceEquals(project, _project) && ReferenceEquals(_project.FindMedia(item.Id), item) &&
                item.Path == path)
            {
                _mediaStatus[item.Id] = ("Can't read file: " + FirstLine(ex.Message), true);
                RefreshBin();
            }
            throw;
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(project, _project) && ReferenceEquals(_project.FindMedia(item.Id), item) &&
                item.Path == path)
            {
                _mediaStatus[item.Id] = ("Can't read file: " + FirstLine(ex.Message), true);
                RefreshBin();
            }
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.OperationFailed,
                $"Could not refresh {name}: {FirstLine(ex.Message)}");
        }

        var result = new MediaJobResult
        {
            MediaIds = [item.Id],
            Items = [ToMediaJobItem(item, measureErrors.GetValueOrDefault(item.Id))],
            Warnings = warnings,
        };
        return (result, warnings);
    }

    private static List<(string TimelineId, string SegmentId, int Out)> SnapshotMediaMainRanges(
        Project project, string mediaId)
    {
        var result = new List<(string TimelineId, string SegmentId, int Out)>();
        foreach (var tl in project.AllTimelines())
        {
            string timelineId = ReferenceEquals(tl, project.Timeline)
                ? "root"
                : project.Groups.FirstOrDefault(g => ReferenceEquals(g.Content, tl))?.Id ?? "root";
            foreach (var seg in tl.Main)
                if (seg.MediaId == mediaId) result.Add((timelineId, seg.Id, seg.Out));
        }
        return result;
    }

    private static Segment? FindMediaSegment(Project project, string timelineId, string segmentId)
    {
        var tl = timelineId == "root" ? project.Timeline : project.FindGroup(timelineId)?.Content;
        return tl?.Main.FirstOrDefault(s => s.Id == segmentId);
    }

    internal async Task<JobState> AutomationMediaRelinkAsync(string mediaId, string rawPath,
        double waitSeconds, CancellationToken ct)
    {
        EnsureAutomationNoDialog();
        var item = RequireAutomationMedia(mediaId);
        string path = ResolveAutomationMediaPath(rawPath);
        return await StartAutomationMediaJobAsync("mediaRelink",
            (jobId, token) => RunMediaRelinkJobAsync(jobId, token, _project, item, path), waitSeconds, ct)
            .ConfigureAwait(true);
    }

    private async Task<(object Result, List<string>? Warnings)> RunMediaRelinkJobAsync(string jobId,
        CancellationToken ct, Project project, MediaItem item, string path)
    {
        var warnings = new List<string>();
        var measureErrors = new Dictionary<string, string>(StringComparer.Ordinal);
        string oldPath = item.Path;
        string name = Path.GetFileName(path);
        if (!File.Exists(path))
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.FileNotFound,
                $"File '{path}' was not found.", new { path });
        if (Path.GetExtension(path).Equals(".avsi", StringComparison.OrdinalIgnoreCase))
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.OperationFailed,
                $"{name}: script libraries (.avsi) cannot be used; choose an .avs file that returns a video clip, or the media file itself.");
        if (MediaItem.IsScriptPath(path) && IsOwnGeneratedScript(path))
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.OperationFailed,
                $"{name}: can't point a bin item at this project's own generated script.");

        _automationJobs.Progress(jobId, 0.1, $"Reading {name}");
        var probed = await ProbeForAutomationAsync(path, ct).ConfigureAwait(true);
        EnsureMediaJobLive(project, item, oldPath);

        if (probed.Kind != item.Kind)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.OperationFailed,
                $"{name} is {KindName(probed.Kind)} and '{item.FileName}' is {KindName(item.Kind)}. Import the file instead of relinking.");
        if (_project.Media.Any(o => o != item && SameFilePath(o.Path, path)))
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.OperationFailed,
                $"{name} is already in the project.");
        if (SameFilePath(item.Path, path))
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidState,
                $"{name} is already this item's file; use media_refresh to read it again.");

        Checkpoint(File.Exists(item.Path) ? "Replace media" : "Locate media");
        Edits.RelinkMedia(_project, item, path);
        item.Info = probed.Info;
        item.CaptureFileStamp(path);
        if (probed.Frames is int count && item.Kind != MediaKind.Image && probed.Info.Fps == _project.Settings.Fps)
        {
            item.FrameCount = count;
            item.FrameCountFps = probed.Info.Fps;
        }
        _mediaStatus.Remove(item.Id);
        _openTimelineScript = null;
        ProjectChanged();
        ReopenSourceIfShowing(item);
        SelectMedia(item.Id);
        SetStatus($"'{item.FileName}' now points at {path}.");

        await MeasureForAutomationJobAsync(jobId, project, item, warnings, measureErrors, ct,
            0.6, $"Measuring {item.FileName}").ConfigureAwait(true);
        EnsureMediaJobLive(project, item, path);

        var result = new MediaJobResult
        {
            MediaIds = [item.Id],
            Items = [ToMediaJobItem(item, measureErrors.GetValueOrDefault(item.Id))],
            Warnings = warnings,
        };
        return (result, warnings);
    }

    private async Task MeasureForAutomationJobAsync(string jobId, Project project, MediaItem item,
        List<string> warnings, Dictionary<string, string> errors, CancellationToken ct,
        double? progress, string step)
    {
        ct.ThrowIfCancellationRequested();
        if (item.Kind is MediaKind.Image or MediaKind.Audio) return;
        if (item.IsMeasured(_project.Settings.Fps)) return;
        if (progress is double p) _automationJobs.Progress(jobId, p, step);
        var outcome = await MeasureItemAsync(item, preserveRanges: false, ct).ConfigureAwait(true);
        EnsureMediaJobProject(project);
        if (outcome.Error != null)
        {
            errors[item.Id] = outcome.Error;
            warnings.Add($"{item.FileName}: frame count could not be measured ({outcome.Error}).");
        }
    }

    private async Task<ProbedMedia> ProbeForAutomationAsync(string path, CancellationToken ct)
    {
        string name = Path.GetFileName(path);
        try
        {
            if (MediaItem.IsScriptPath(path))
            {
                var avs = await _measurer.MeasureAsync(path, ct).ConfigureAwait(true);
                if (!avs.HasVideo || avs.FrameCount <= 0 || avs.Fps <= 0)
                    throw new AutomationCommandException(AutomationProtocol.ErrorCodes.OperationFailed,
                        $"{name} must return a clip with video frames.");
                return new ProbedMedia(MediaInfoFromScript(avs), MediaKind.Video, avs.FrameCount);
            }
            if (Tools.Ffprobe is not { } ffprobe)
                throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidState,
                    "ffprobe.exe was not found. Set its location in File → Options.");
            var info = await new MediaProber(ffprobe).ProbeAsync(path, ct).ConfigureAwait(true);
            var kind = MediaProber.GuessKind(path, info);
            if (kind != MediaKind.Audio && !info.HasVideo || kind == MediaKind.Audio && !info.HasAudio)
                throw new AutomationCommandException(AutomationProtocol.ErrorCodes.OperationFailed,
                    $"{name} has no usable video or audio stream.");
            return new ProbedMedia(info, kind, null);
        }
        catch (OperationCanceledException) { throw; }
        catch (AutomationCommandException) { throw; }
        catch (Exception ex)
        {
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.OperationFailed,
                $"Could not read {name}: {FirstLine(ex.Message)}");
        }
    }

    private void EnsureMediaJobProject(Project project)
    {
        if (!ReferenceEquals(project, _project))
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidState,
                "The project changed while the media job was running.");
    }

    private void EnsureMediaJobLive(Project project, MediaItem item, string path)
    {
        if (!ReferenceEquals(project, _project))
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidState,
                "The project changed while the media job was running.");
        if (!ReferenceEquals(_project.FindMedia(item.Id), item))
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidState,
                $"Media '{item.Id}' was removed while the job was running.");
        if (!string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase))
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidState,
                $"Media '{item.Id}' was changed while the job was running.");
    }

    private MediaJobItem ToMediaJobItem(MediaItem item, string? error)
    {
        var (status, statusError) = _mediaStatus.TryGetValue(item.Id, out var st) ? st : ("", false);
        string? effectiveError = error ?? (statusError && status.Length > 0 ? status : null);
        return new MediaJobItem
        {
            MediaId = item.Id,
            Path = item.Path,
            FileName = item.FileName,
            Kind = AutomationJson.EnumName(item.Kind),
            FrameCount = item.FrameCount,
            Frames = item.FramesAt(_project.Settings.Fps),
            Measured = item.IsMeasured(_project.Settings.Fps),
            Status = status.Length > 0 ? status : null,
            StatusIsError = statusError,
            Error = effectiveError,
            Info = ToMediaProbeInfo(item.Info),
        };
    }

    private static MediaProbeInfo? ToMediaProbeInfo(MediaInfo? info)
    {
        if (info == null) return null;
        return new MediaProbeInfo
        {
            Container = info.Container.Length > 0 ? info.Container : null,
            DurationSeconds = info.DurationSeconds > 0 ? info.DurationSeconds : null,
            HasVideo = info.HasVideo,
            HasAudio = info.HasAudio,
            VideoCodec = info.VideoCodec,
            AudioCodec = info.AudioCodec,
            Width = info.HasVideo ? info.Width : null,
            Height = info.HasVideo ? info.Height : null,
            Fps = info.Fps.IsValid ? ToFpsInfo(info.Fps) : null,
            PixelFormat = info.PixelFormat,
            BitDepth = info.HasVideo ? info.BitDepth : null,
            IsVariableFrameRate = info.HasVideo ? info.IsVariableFrameRate : null,
            HasAlpha = info.HasVideo ? info.HasAlpha : null,
            IsFullRange = info.HasVideo ? info.IsFullRange : null,
            ColorMatrix = info.ColorMatrix,
            AudioRate = info.HasAudio ? info.AudioRate : null,
            AudioChannels = info.HasAudio ? info.AudioChannels : null,
        };
    }

    internal MediaRemoveResult AutomationMediaRemove(string mediaId, bool removeUses)
    {
        EnsureAutomationNoDialog();
        var item = RequireAutomationMedia(mediaId);
        var affected = CollectMediaUses(item);
        if (affected.Count > 0 && !removeUses)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidState,
                $"Media '{item.FileName}' is used {affected.Count} time(s). Pass removeUses: true to remove it and those uses.",
                new { mediaId = item.Id, uses = affected.Count, affected });

        Checkpoint("Remove media");
        Edits.RemoveMedia(_project, item);
        if (_sourceMedia == item)
        {
            _sourceMedia = null;
            _sourceSegment = null;
        }
        ProjectChanged();
        SetStatus($"Removed {item.FileName}.");
        return new MediaRemoveResult
        {
            MediaId = item.Id,
            Uses = affected.Count,
            Affected = affected,
            Removed = true,
            Revisions = CurrentRevisions,
        };
    }

    private List<MediaUse> CollectMediaUses(MediaItem item)
    {
        var affected = new List<MediaUse>();
        foreach (var tl in _project.AllTimelines())
        {
            string timelineId = ReferenceEquals(tl, _project.Timeline)
                ? "root"
                : _project.Groups.FirstOrDefault(g => ReferenceEquals(g.Content, tl))?.Id ?? "root";
            foreach (var seg in tl.Main)
                if (seg.MediaId == item.Id)
                    affected.Add(new MediaUse { TimelineId = timelineId, Kind = "segment", ItemId = seg.Id });
            foreach (var audio in tl.Audio)
                if (audio.MediaId == item.Id)
                    affected.Add(new MediaUse { TimelineId = timelineId, Kind = "audio", ItemId = audio.Id });
            foreach (var overlay in tl.Overlays)
            {
                if (overlay.MediaId == item.Id)
                    affected.Add(new MediaUse { TimelineId = timelineId, Kind = "overlay", ItemId = overlay.Id });
                if (overlay.MaskMediaId == item.Id)
                    affected.Add(new MediaUse { TimelineId = timelineId, Kind = "overlayMask", ItemId = overlay.Id });
            }
        }
        foreach (var other in _project.Media)
            if (other.AudioReplacementId == item.Id)
                affected.Add(new MediaUse { TimelineId = null, Kind = "audioReplacement", ItemId = other.Id });
        return affected;
    }

    internal MediaAudioReplacementResult AutomationMediaSetAudioReplacement(string mediaId, string? replacementId)
    {
        EnsureAutomationNoDialog();
        var item = RequireAutomationMedia(mediaId);
        if (item.Kind != MediaKind.Video)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                "Audio replacement is only available for video media items.", new { mediaId });
        MediaItem? replacement = null;
        if (replacementId != null)
        {
            replacement = RequireAutomationMedia(replacementId, "replacementId");
            if (ReferenceEquals(replacement, item))
                throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                    "A media item cannot use its own audio as a replacement.");
            if (!replacement.CanProvideAudio)
                throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                    $"Media '{replacement.FileName}' has no audio to use as a replacement.", new { replacementId });
        }
        if (item.AudioReplacementId == replacementId)
        {
            return new MediaAudioReplacementResult
            {
                MediaId = item.Id,
                AudioReplacementId = item.AudioReplacementId,
                Revisions = CurrentRevisions,
            };
        }
        Checkpoint("Replace audio");
        item.AudioReplacementId = replacementId;
        ProjectChanged();
        SetStatus(replacementId == null
            ? $"{item.FileName} uses its own audio."
            : $"{item.FileName} now uses the audio of {replacement?.FileName}.");
        return new MediaAudioReplacementResult
        {
            MediaId = item.Id,
            AudioReplacementId = item.AudioReplacementId,
            Revisions = CurrentRevisions,
        };
    }
}
