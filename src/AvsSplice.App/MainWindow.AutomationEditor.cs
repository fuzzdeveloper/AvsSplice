// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.IO;
using System.Text.Json;
using AvsSplice.App.Automation;
using AvsSplice.App.Controls;
using AvsSplice.Automation.Contracts;
using AvsSplice.Core;
using AvsSplice.Core.Generation;
using AvsSplice.Core.Model;

namespace AvsSplice.App;

public partial class MainWindow
{
    private void EnsureAutomationNoDialog()
    {
        if (GetBlockingDialog() is { } dialog)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.BlockedByDialog,
                $"A dialog is open in the editor ({dialog.Title}); the user must handle it first.", dialog);
    }

    private ProjectStateInfo CurrentProjectState() => new()
    {
        Path = _projectPath,
        Title = ProjectTitle,
        Dirty = _dirty,
        FormatPending = _matchFirstClip,
    };

    private UndoState BuildUndoState() => new()
    {
        CanUndo = _history.CanUndo,
        CanRedo = _history.CanRedo,
        UndoLabel = _history.UndoLabel,
        RedoLabel = _history.RedoLabel,
    };

    // ---- apply_operations --------------------------------------------------------------

    internal async Task<ApplyOperationsResult> AutomationApplyOperationsAsync(JsonElement operations,
        string? defaultTimelineId, string? label, bool atomic, bool dryRun, long? ifRevision,
        CancellationToken cancellationToken = default)
    {
        EnsureAutomationNoDialog();
        long startRevision = _projectRevision;
        if (ifRevision is long expected && expected != _projectRevision)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.RevisionMismatch,
                "The project changed since the expected revision.",
                new { ifRevision = expected, projectRevision = _projectRevision, viewRevision = _viewRevision });
        if (operations.ValueKind != JsonValueKind.Array)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                "operations must be an array.");
        var ops = new List<JsonElement>();
        int opIndex = 0;
        foreach (var item in operations.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                    $"operations[{opIndex}] must be an object.");
            if (!item.TryGetProperty("op", out var opEl) || opEl.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(opEl.GetString()))
                throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                    $"operations[{opIndex}].op is required and must be a non-empty string.");
            ops.Add(item.Clone());
            opIndex++;
        }
        if (ops.Count == 0)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                "operations must contain at least one operation.");

        string defaultId = defaultTimelineId ?? ActiveTimelineId;
        if (defaultId.Length == 0)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                "timelineId must not be empty.");
        if (defaultId.StartsWith('$'))
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                "timelineId does not accept aliases; use a literal \"root\" or group id.");
        if (defaultId != "root" && _project.FindGroup(defaultId) == null)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.TimelineNotFound,
                $"Timeline '{defaultId}' was not found.", new { timelineId = defaultId });

        if (label != null && label.Trim().Length == 0)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                "label must not be empty.");
        string labelText = label?.Trim() ?? DefaultOperationLabel(ops);

        var working = ProjectFile.Clone(_project);
        var ctx = new OperationExecutionContext
        {
            Project = working,
            DefaultTimelineId = defaultId,
            ActiveTimelineId = ActiveTimelineId,
            Playhead = Timeline.Playhead,
            FormatPending = _matchFirstClip,
            FfmpegPath = Tools.Ffmpeg,
        };
        var executor = new OperationExecutor(ops, ctx);
        List<OperationOutcome> outcomes;
        try
        {
            outcomes = await executor.RunAsync(cancellationToken).ConfigureAwait(true);
        }
        catch (OperationBatchFailure failure)
        {
            if (_projectRevision != startRevision)
                ThrowConcurrentProjectChange(startRevision);
            bool partialCommit = !dryRun && !atomic && failure.Outcomes.Count > 0;
            if (partialCommit)
            {
                string partialLabel = label?.Trim() ??
                    DefaultOperationLabel(failure.Outcomes.Select(o => o.Op));
                await CommitOperationBatchAsync(working, failure.Outcomes.ToList(), partialLabel, ctx).ConfigureAwait(true);
            }
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.OperationFailed,
                $"Operation {failure.Index} ({failure.Op}) failed: {failure.Message}",
                new
                {
                    index = failure.Index,
                    op = failure.Op,
                    reason = failure.Reason,
                    message = failure.Message,
                    partial = partialCommit,
                    outcomes = failure.Outcomes,
                });
        }

        if (_projectRevision != startRevision)
            ThrowConcurrentProjectChange(startRevision);

        if (dryRun)
        {
            var script = GenerateScriptForProject(working, ctx.ActiveTimelineId, false);
            var dryOutcome = outcomes.Select(o => o).ToList();
            return BuildApplyResult(CurrentRevisions, dryRun: true, labelText, dryOutcome, ToProblemsState(script));
        }
        return await CommitOperationBatchAsync(working, outcomes, labelText, ctx).ConfigureAwait(true);
    }

    private void ThrowConcurrentProjectChange(long startRevision) =>
        throw new AutomationCommandException(AutomationProtocol.ErrorCodes.RevisionMismatch,
            "The project changed while the operations were running; no changes were committed.",
            new { startRevision, projectRevision = _projectRevision, viewRevision = _viewRevision });

    private async Task<ApplyOperationsResult> CommitOperationBatchAsync(Project working,
        List<OperationOutcome> outcomes, string label, OperationExecutionContext ctx)
    {
        var savedSelection = Timeline.Selection;
        var savedMulti = Timeline.MultiSelection.ToList();
        bool savedMultiMode = Timeline.MultiSelectMode;
        int savedPlayhead = Timeline.Playhead;
        double savedPpf = Timeline.PixelsPerFrame;
        double savedScroll = Timeline.ScrollFrames;
        string savedPath = CurrentGroupPath;
        var oldSettings = _project.Settings.Clone();

        SaveCurrentView();
        Checkpoint(label);

        _project = working;
        Timeline.Project = working;
        SetGroupPath(savedPath);
        string postPath = CurrentGroupPath;
        Timeline.Context = CurrentTimeline;
        Timeline.PixelsPerFrame = savedPpf;
        Timeline.ScrollFrames = savedScroll;

        if (ctx.ClearSelection || postPath != savedPath)
        {
            Timeline.Selection = TimelineSel.None;
            Timeline.ClearMultiSelection();
        }
        else
        {
            Timeline.RestoreSelection(savedSelection, savedMulti, savedMultiMode);
        }

        _sourceMedia = _sourceMedia is { } sourceMedia ? working.FindMedia(sourceMedia.Id) : null;
        _sourceSegment = null;
        if (postPath != savedPath) RebuildBreadcrumb();

        bool fpsChanged = oldSettings.Fps != working.Settings.Fps;
        bool sizeChanged = oldSettings.Width != working.Settings.Width || oldSettings.Height != working.Settings.Height;
        bool loaderChanged = oldSettings.SourceLoader != working.Settings.SourceLoader;
        if (!SimpleMode && loaderChanged) RememberSourceLoader(working.Settings.SourceLoader);
        if (!ctx.FormatPending) SetMatchFirstClip(false);

        int newPlayhead = Math.Clamp(ctx.NewPlayhead ?? savedPlayhead, 0,
            Math.Max(0, TimelineOutputLength(CurrentTimeline) - 1));
        Timeline.Playhead = newPlayhead;
        _modeFrames[PreviewMode.Timeline] = newPlayhead;

        ProjectChanged();
        if (postPath != savedPath) TouchView();
        if (ctx.ClearSelection || ctx.NewPlayhead.HasValue) TouchView();
        if (fpsChanged || loaderChanged) MeasureUnmeasured(preserveRanges: loaderChanged);
        if ((sizeChanged || fpsChanged) && _mode == PreviewMode.Source && _sourceMedia != null)
            ShowSource(_sourceMedia, null, keepFrame: Preview.CurrentFrame);

        await FlushPendingRegenerationAsync(false).ConfigureAwait(true);
        var g = GenerateScriptForAutomation(ActiveTimelineId, false);
        return BuildApplyResult(CurrentRevisions, dryRun: false, label, outcomes, ToProblemsState(g));
    }

    private static ApplyOperationsResult BuildApplyResult(AutomationRevisions revisions, bool dryRun,
        string label, IReadOnlyList<OperationOutcome> outcomes, ProblemsState problems)
    {
        static List<string> Distinct(IEnumerable<string> values)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var list = new List<string>();
            foreach (string value in values)
                if (seen.Add(value)) list.Add(value);
            return list;
        }
        return new ApplyOperationsResult
        {
            Revisions = revisions,
            DryRun = dryRun,
            Label = label,
            CreatedIds = Distinct(outcomes.SelectMany(o => o.CreatedIds)),
            ChangedIds = Distinct(outcomes.SelectMany(o => o.ChangedIds)),
            DeletedIds = Distinct(outcomes.SelectMany(o => o.DeletedIds)),
            Operations = outcomes.ToList(),
            Warnings = Distinct(outcomes.SelectMany(o => o.Warnings)),
            Problems = problems,
        };
    }

    private GeneratedScript GenerateScriptForProject(Project project, string? timelineId, bool render444 = false)
    {
        if (timelineId == null || timelineId == "root" || project.FindGroup(timelineId) == null)
            return ScriptGenerator.Generate(project, GeneratorOptions(render444));
        return ScriptGenerator.GenerateGroup(project, project.FindGroup(timelineId)!, GeneratorOptions(render444));
    }

    private static string DefaultOperationLabel(IReadOnlyList<JsonElement> ops) =>
        DefaultOperationLabel(ops.Select(o => o.GetProperty("op").GetString()!));

    private static string DefaultOperationLabel(IEnumerable<string> opNames)
    {
        string Phrase(string op) => op switch
        {
            "project.update_settings" => "update project settings",
            "project.update_custom_code" => "update project custom code",
            "timeline.update" => "update timeline",
            "main.add_media" => "add media",
            "main.add_blank" => "add blank clip",
            "main.add_group" => "add group",
            "main.update_segment" => "update segment",
            "main.set_transition" => "change transition",
            "main.move" => "move segment",
            "main.split" => "split segment",
            "main.split_by_scene" => "split by scene",
            "main.delete" => "delete segment",
            "main.trim_before" => "trim before",
            "main.trim_after" => "trim after",
            "main.ungroup" => "ungroup",
            "overlay.add_media" => "add overlay",
            "overlay.add_box" => "add box",
            "overlay.add_blur" => "add blur",
            "overlay.update" => "update overlay",
            "overlay.delete" => "delete overlay",
            "text.add" => "add text",
            "text.update" => "update text",
            "text.delete" => "delete text",
            "audio.add" => "add audio",
            "audio.update" => "update audio",
            "audio.delete" => "delete audio",
            "motion.enable" => "enable animation",
            "motion.remove" => "remove animation",
            "motion.set_position" => "set position",
            "motion.set_keyframes" => "set keyframes",
            "motion.add_keyframe" => "add keyframe",
            "motion.delete_keyframe" => "delete keyframe",
            "motion.set_easing" => "change easing",
            _ => op,
        };
        var phrases = new List<string>();
        foreach (string op in opNames)
        {
            string phrase = Phrase(op);
            if (!phrases.Contains(phrase, StringComparer.Ordinal)) phrases.Add(phrase);
        }
        string summary = phrases.Count == 0 ? "edit" :
            phrases.Count == 1 ? phrases[0] :
            phrases.Count == 2 ? $"{phrases[0]} and {phrases[1]}" :
            $"{string.Join(", ", phrases.Take(2))} and {phrases.Count - 2} more";
        return $"AI: {summary}";
    }

    // ---- undo / redo -------------------------------------------------------------------

    internal async Task<HistoryResult> AutomationUndoRedoAsync(bool redo, long? ifRevision = null)
    {
        EnsureAutomationNoDialog();
        if (ifRevision is long expected && expected != _projectRevision)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.RevisionMismatch,
                "The project changed since the expected revision.",
                new { ifRevision = expected, projectRevision = _projectRevision, viewRevision = _viewRevision });
        string? label = redo ? _history.RedoLabel : _history.UndoLabel;
        var step = redo ? _history.RedoWithContext(_project) : _history.UndoWithContext(_project);
        if (step == null)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidState,
                redo ? "Nothing to redo." : "Nothing to undo.");
        ReplaceProject(step);
        TouchView();
        SetStatus($"{(redo ? "Redo" : "Undo")}: {step.Label}.");
        await FlushPendingRegenerationAsync(false).ConfigureAwait(true);
        return new HistoryResult
        {
            Label = label ?? step.Label,
            Undo = BuildUndoState(),
            Revisions = CurrentRevisions,
        };
    }

    // ---- selection and playhead --------------------------------------------------------

    internal SelectResult AutomationSelect(JsonElement? itemsElement, bool clear, bool additive, string? timelineId)
    {
        EnsureAutomationNoDialog();
        string targetId = timelineId ?? ActiveTimelineId;
        if (targetId.Length == 0)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                "timelineId must not be empty.");
        if (targetId != "root" && _project.FindGroup(targetId) == null)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.TimelineNotFound,
                $"Timeline '{targetId}' was not found.", new { timelineId = targetId });
        if (targetId != ActiveTimelineId) NavigateToTimelineForAutomation(targetId);
        var tl = CurrentTimeline;

        var selections = new List<TimelineSel>();
        if (itemsElement is { } items && items.ValueKind != JsonValueKind.Null)
        {
            if (items.ValueKind != JsonValueKind.Array)
                throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                    "items must be an array.");
            int pos = 0;
            foreach (var item in items.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                    throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                        $"items[{pos}] must be an object.");
                TimelineSel sel;
                try
                {
                    AutomationJson.RejectUnknown(item, "kind", "id", "index");
                    TimelineItemKind kind = AutomationJson.ParseEnum<TimelineItemKind>(item, "kind");
                    if (kind == TimelineItemKind.None)
                        throw new OperationException("kind must be segment, overlay, text or audio.");
                    bool hasIndex = item.TryGetProperty("index", out var indexEl);
                    bool hasId = item.TryGetProperty("id", out var idEl) && idEl.ValueKind != JsonValueKind.Null;
                    if (hasIndex == hasId)
                        throw new OperationException("Provide exactly one of index or id for each item.");
                    int count = kind switch
                    {
                        TimelineItemKind.Segment => tl.Main.Count,
                        TimelineItemKind.Overlay => tl.Overlays.Count,
                        TimelineItemKind.Text => tl.Texts.Count,
                        TimelineItemKind.Audio => tl.Audio.Count,
                        _ => 0,
                    };
                    int index;
                    if (hasIndex)
                    {
                        index = AutomationJson.RequireInt(item, "index", min: 0);
                        if (index >= count)
                            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.ItemNotFound,
                                $"No {AutomationJson.EnumName(kind)} exists at index {index} on timeline '{targetId}'.",
                                new { timelineId = targetId, kind = AutomationJson.EnumName(kind), index });
                    }
                    else
                    {
                        if (idEl.ValueKind != JsonValueKind.String)
                            throw new OperationException("id must be a string.");
                        string id = idEl.GetString()!;
                        if (id.Length == 0) throw new OperationException("id must not be empty.");
                        index = kind switch
                        {
                            TimelineItemKind.Segment => tl.Main.FindIndex(s => s.Id == id),
                            TimelineItemKind.Overlay => tl.Overlays.FindIndex(o => o.Id == id),
                            TimelineItemKind.Text => tl.Texts.FindIndex(t => t.Id == id),
                            TimelineItemKind.Audio => tl.Audio.FindIndex(a => a.Id == id),
                            _ => -1,
                        };
                        if (index < 0)
                            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.ItemNotFound,
                                $"No {AutomationJson.EnumName(kind)} with id '{id}' exists on timeline '{targetId}'.",
                                new { timelineId = targetId, kind = AutomationJson.EnumName(kind), id });
                    }
                    sel = new TimelineSel(kind, index);
                }
                catch (OperationException ex)
                {
                    throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                        $"items[{pos}]: {ex.Message}");
                }
                selections.Add(sel);
                pos++;
            }
        }
        if (selections.Count == 0 && !clear && !additive)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                "Provide at least one item or clear: true.");
        Timeline.AutomationSetSelection(selections, additive, clear);
        return new SelectResult { Selection = BuildSelectionState(), Revisions = CurrentRevisions };
    }

    internal SetPlayheadResult AutomationSetPlayhead(int frame)
    {
        EnsureAutomationNoDialog();
        int length = TimelineOutputLength(CurrentTimeline);
        int clamped = Math.Clamp(frame, 0, Math.Max(0, length - 1));
        if (!PreviewTab.IsSelected) ShowTimeline(clamped);
        Timeline.Playhead = clamped;
        _modeFrames[PreviewMode.Timeline] = clamped;
        if (PreviewTab.IsSelected) Preview.Seek(clamped);
        return new SetPlayheadResult
        {
            Playhead = new PlayheadState
            {
                Frame = Timeline.Playhead,
                TimelineId = ActiveTimelineId,
                TimelineLength = length,
            },
            Revisions = CurrentRevisions,
        };
    }

    // ---- group navigation --------------------------------------------------------------

    internal GroupNavigationResult AutomationOpenGroup(string? groupId, string? segmentId)
    {
        EnsureAutomationNoDialog();
        if ((groupId == null) == (segmentId == null))
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                "Provide exactly one of groupId or segmentId.");
        if (groupId != null)
        {
            if (groupId.Length == 0)
                throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                    "groupId must not be empty.");
            if (groupId == "root")
                throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                    "groupId must identify a group, not \"root\".");
            var paths = FindGroupPaths(groupId);
            if (paths.Count == 0)
                throw new AutomationCommandException(AutomationProtocol.ErrorCodes.TimelineNotFound,
                    $"Group '{groupId}' was not found.", new { groupId });
            if (paths.Count > 1)
                throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidState,
                    $"Group '{groupId}' is referenced more than once; open it by segmentId on its parent timeline.",
                    new { groupId, pathCount = paths.Count });
            var path = paths[0];
            var current = _levels.Select(l => l.GroupId).ToList();
            if (path.SequenceEqual(current)) return CurrentGroupNavigationResult();
            int common = 0;
            while (common < current.Count && common < path.Count && current[common] == path[common]) common++;
            if (common < current.Count) CloseToLevel(common);
            foreach (string id in path.Skip(common))
            {
                int clipIndex = CurrentTimeline.Main.FindIndex(s => s.GroupId == id);
                if (clipIndex < 0)
                    throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidState,
                        $"Group '{id}' is no longer reachable from the current timeline.");
                EnterGroup(CurrentTimeline.Main[clipIndex], clipIndex);
            }
            return CurrentGroupNavigationResult();
        }

        if (segmentId!.Length == 0)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                "segmentId must not be empty.");
        string timelineId = ActiveTimelineId;
        var timeline = CurrentTimeline;
        int index = timeline.Main.FindIndex(s => s.Id == segmentId);
        if (index < 0)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.ItemNotFound,
                $"Segment '{segmentId}' was not found on timeline '{timelineId}'.",
                new { timelineId, segmentId });
        var clip = timeline.Main[index];
        if (!clip.IsGroup)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidState,
                $"Segment '{segmentId}' is not a group clip.", new { timelineId, segmentId });
        if (_project.FindGroup(clip.GroupId) == null)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidState,
                "This group's definition is missing.", new { timelineId, segmentId, groupId = clip.GroupId });
        EnterGroup(clip, index);
        return CurrentGroupNavigationResult();
    }

    internal GroupNavigationResult AutomationCloseGroup(bool all)
    {
        EnsureAutomationNoDialog();
        if (_levels.Count > 0)
            CloseToLevel(all ? 0 : Math.Max(0, _levels.Count - 1));
        return CurrentGroupNavigationResult();
    }

    private GroupNavigationResult CurrentGroupNavigationResult() => new()
    {
        CurrentTimeline = ActiveTimelineId,
        GroupPath = _levels.Select(l => l.GroupId).ToList(),
        Playhead = new PlayheadState
        {
            Frame = Timeline.Playhead,
            TimelineId = ActiveTimelineId,
            TimelineLength = TimelineOutputLength(CurrentTimeline),
        },
        Revisions = CurrentRevisions,
    };

    private List<List<string>> FindGroupPaths(string targetId)
    {
        var results = new List<List<string>>();
        void Visit(Timeline tl, List<string> prefix, HashSet<string> onPath)
        {
            foreach (var seg in tl.Main)
            {
                if (seg.GroupId is not { } gid || _project.FindGroup(gid) is not { } group || onPath.Contains(gid)) continue;
                var next = new List<string>(prefix) { gid };
                if (gid == targetId)
                {
                    results.Add(next);
                    if (results.Count >= 2) return;
                    continue;
                }
                onPath.Add(gid);
                Visit(group.Content, next, onPath);
                onPath.Remove(gid);
                if (results.Count >= 2) return;
            }
        }
        Visit(_project.Timeline, [], new HashSet<string>(StringComparer.Ordinal));
        return results;
    }

    private void NavigateToTimelineForAutomation(string targetId)
    {
        List<string>? path = targetId == "root" ? [] : FindGroupPath(targetId);
        if (path == null)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.TimelineNotFound,
                $"Timeline '{targetId}' was not found.", new { timelineId = targetId });
        string targetPath = string.Join("/", path);
        if (targetPath == CurrentGroupPath) return;
        SaveCurrentView();
        SetMultiSelect(false);
        SetGroupPath(targetPath);
        Timeline.Context = CurrentTimeline;
        _waveforms.SyncTimeline(_project, CurrentTimeline);
        _openTimelineScript = null;
        Timeline.Playhead = 0;
        _modeFrames[PreviewMode.Timeline] = 0;
        Timeline.FitAll();
        RebuildBreadcrumb();
        ShowTimeline(0);
        TouchView();
    }

    private List<string>? FindGroupPath(string targetId)
    {
        List<string>? Visit(Timeline tl, List<string> prefix, HashSet<string> seen)
        {
            foreach (var seg in tl.Main)
            {
                if (seg.GroupId is not { } gid || !seen.Add(gid)) continue;
                var next = new List<string>(prefix) { gid };
                if (gid == targetId) return next;
                if (_project.FindGroup(gid) is { } group && Visit(group.Content, next, seen) is { } found)
                    return found;
            }
            return null;
        }
        return Visit(_project.Timeline, [], new HashSet<string>(StringComparer.Ordinal));
    }

    // ---- project lifecycle -------------------------------------------------------------

    internal async Task<ProjectActionResult> AutomationProjectNewAsync(JsonElement? settingsPatch, bool discardUnsaved,
        bool matchFirstClip = false)
    {
        EnsureAutomationNoDialog();
        if (_dirty && !discardUnsaved)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.ProjectDirty,
                "The current project has unsaved changes; pass discardUnsaved: true to replace it.",
                new { dirty = true, path = _projectPath });
        var settings = Tools.DefaultProjectSettings();
        if (settingsPatch is { } patch)
        {
            if (patch.ValueKind != JsonValueKind.Object)
                throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                    "settings must be an object.");
            try
            {
                settings = AutomationSettings.Apply(settings, patch, []);
                AutomationSettings.Validate(settings);
            }
            catch (OperationException ex)
            {
                throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams, ex.Message);
            }
        }
        if (!SimpleMode) RememberSourceLoader(settings.SourceLoader);
        _regenTimer.Stop();
        SetProject(new Project { Settings = settings }, null);
        SetMatchFirstClip(matchFirstClip);
        SetStatus(matchFirstClip ? "New project – its format will match the first video you add." : "New project.");
        await FlushPendingRegenerationAsync(false).ConfigureAwait(true);
        return new ProjectActionResult
        {
            Project = CurrentProjectState(),
            ScriptPath = null,
            Warnings = [],
            Revisions = CurrentRevisions,
        };
    }

    internal async Task<ProjectActionResult> AutomationProjectOpenAsync(string path, bool discardUnsaved)
    {
        EnsureAutomationNoDialog();
        if (path.Length == 0)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                "path is required and must not be empty.");
        string full;
        try { full = Path.GetFullPath(path); }
        catch (Exception ex)
        {
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                $"path is not valid: {ex.Message}");
        }
        if (!Path.IsPathFullyQualified(path))
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                "path must be absolute.");
        if (!IsProjectPath(full))
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                "path must be an .avsproj file.");
        if (!File.Exists(full))
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.FileNotFound,
                $"Project file '{full}' was not found.", new { path = full });
        if (_dirty && !discardUnsaved)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.ProjectDirty,
                "The current project has unsaved changes; pass discardUnsaved: true to replace it.",
                new { dirty = true, path = _projectPath });
        Project loaded;
        try { loaded = ProjectFile.Load(full); }
        catch (Exception ex)
        {
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.ProjectLoadFailed,
                $"Could not open the project: {ex.Message}", new { path = full, error = ex.Message });
        }
        _regenTimer.Stop();
        SetProject(loaded, full);
        _settings.AddRecent(_projectPath!);
        _settings.Save();
        RebuildRecentMenu();
        var missing = loaded.Media.Where(m => !File.Exists(m.Path)).ToList();
        int missingCount = FlagMissingMedia();
        var warnings = missing.Select(m => $"Media file not found: {m.Path}").ToList();
        SetStatus(missingCount > 0
            ? $"Opened {Path.GetFileName(full)} – {missingCount} media file(s) missing (right-click a red bin row → Locate file…)."
            : $"Opened {Path.GetFileName(full)}.");
        await FlushPendingRegenerationAsync(false).ConfigureAwait(true);
        return new ProjectActionResult
        {
            Project = CurrentProjectState(),
            ScriptPath = null,
            Warnings = warnings,
            Revisions = CurrentRevisions,
        };
    }

    internal ProjectActionResult AutomationProjectSave()
    {
        EnsureAutomationNoDialog();
        if (_projectPath == null)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidState,
                "The project is untitled; use project_save_as with a path.");
        return SaveProjectForAutomation(_projectPath);
    }

    internal ProjectActionResult AutomationProjectSaveAs(string path, bool overwrite)
    {
        EnsureAutomationNoDialog();
        if (path.Length == 0)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                "path is required and must not be empty.");
        string full;
        try { full = Path.GetFullPath(path); }
        catch (Exception ex)
        {
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                $"path is not valid: {ex.Message}");
        }
        if (!IsProjectPath(full))
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidParams,
                "path must end with .avsproj.");
        if (File.Exists(full) && !overwrite)
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.TargetExists,
                $"Target '{full}' already exists; pass overwrite: true to replace it.", new { path = full });
        return SaveProjectForAutomation(full);
    }

    private ProjectActionResult SaveProjectForAutomation(string path)
    {
        string full = Path.GetFullPath(path);
        string avs = Path.ChangeExtension(full, ".avs");
        if (_project.Media.Any(m => m.IsScript && SamePath(m.Path, avs)))
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.InvalidState,
                $"{Path.GetFileName(avs)} is an imported source; choose a different path to avoid overwriting it.",
                new { path = avs });
        try
        {
            ProjectFile.Save(_project, full);
            _projectPath = full;
            var g = ScriptGenerator.Generate(_project, GeneratorOptions());
            File.WriteAllText(avs, g.Text);
            _dirty = false;
            TouchProject();
            DiscardAutosave();
            _settings.AddRecent(_projectPath);
            _settings.Save();
            RebuildRecentMenu();
            UpdateTitle();
            if (CurrentGroup == null) ShowGeneratedScript(g);
            SetStatus($"Saved {Path.GetFileName(_projectPath)} and {Path.GetFileName(avs)}"
                      + (CurrentGroup == null ? "." : " (the .avs is the whole project; the Script tab keeps showing the open group)."));
            return new ProjectActionResult
            {
                Project = CurrentProjectState(),
                ScriptPath = avs,
                Warnings = [],
                Revisions = CurrentRevisions,
            };
        }
        catch (AutomationCommandException) { throw; }
        catch (Exception ex)
        {
            App.Log($"Automation save {full}: {ex}");
            throw new AutomationCommandException(AutomationProtocol.ErrorCodes.OperationFailed,
                $"Could not save: {ex.Message}", new { path = full });
        }
    }
}
