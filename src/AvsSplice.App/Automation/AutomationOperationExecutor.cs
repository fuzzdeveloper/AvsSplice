// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.IO;
using System.Text.Json;
using AvsSplice.Automation.Contracts;
using AvsSplice.Core;
using AvsSplice.Core.Media;
using AvsSplice.Core.Model;

namespace AvsSplice.App.Automation;

internal sealed class OperationExecutionContext
{
    public required Project Project { get; init; }
    public required string DefaultTimelineId { get; init; }
    public required string ActiveTimelineId { get; init; }
    public required int Playhead { get; init; }
    public string? FfmpegPath { get; init; }
    public required bool FormatPending { get; set; }
    public int? NewPlayhead { get; set; }
    public bool ClearSelection { get; set; }
}

internal sealed class OperationBatchFailure : Exception
{
    public OperationBatchFailure(int index, string op, string? reason, string message,
        IReadOnlyList<OperationOutcome> outcomes) : base(message)
    {
        Index = index;
        Op = op;
        Reason = reason;
        Outcomes = outcomes;
    }

    public int Index { get; }
    public string Op { get; }
    public string? Reason { get; }
    public IReadOnlyList<OperationOutcome> Outcomes { get; }
}

/// <summary>Runs the apply_operations catalog against a project (a live clone or a dry-run clone).</summary>
internal sealed class OperationExecutor
{
    private enum MotionItemKind
    {
        Overlay,
        Text,
    }

    private static readonly HashSet<string> KnownOps = new(StringComparer.Ordinal)
    {
        "project.update_settings", "project.update_custom_code", "timeline.update",
        "main.add_media", "main.add_blank", "main.add_group", "main.update_segment", "main.set_transition",
        "main.move", "main.split", "main.split_by_scene", "main.delete", "main.trim_before", "main.trim_after", "main.ungroup",
        "overlay.add_media", "overlay.add_box", "overlay.add_blur", "overlay.update", "overlay.delete",
        "text.add", "text.update", "text.delete",
        "audio.add", "audio.update", "audio.delete",
        "motion.enable", "motion.remove", "motion.set_position", "motion.set_keyframes",
        "motion.add_keyframe", "motion.delete_keyframe", "motion.set_easing",
    };

    private static readonly HashSet<string> CreateOps = new(StringComparer.Ordinal)
    {
        "main.add_media", "main.add_blank", "main.add_group", "main.split",
        "overlay.add_media", "overlay.add_box", "overlay.add_blur",
        "text.add", "audio.add",
    };

    private readonly IReadOnlyList<JsonElement> _operations;
    private readonly OperationExecutionContext _ctx;
    private readonly Dictionary<string, string> _aliases = new(StringComparer.Ordinal);
    private readonly List<OperationOutcome> _outcomes = [];

    public OperationExecutor(IReadOnlyList<JsonElement> operations, OperationExecutionContext context)
    {
        _operations = operations;
        _ctx = context;
    }

    public IReadOnlyList<OperationOutcome> Outcomes => _outcomes;

    public async Task<List<OperationOutcome>> RunAsync(CancellationToken cancellationToken = default)
    {
        for (int i = 0; i < _operations.Count; i++)
        {
            var el = _operations[i];
            string opName = el.GetProperty("op").GetString()!;
            try
            {
                if (!KnownOps.Contains(opName))
                    throw new OperationException($"Unknown operation '{opName}'.", "unknownOperation");
                string? alias = ParseAlias(opName, el);
                var outcome = opName == "main.split_by_scene"
                    ? await MainSplitBySceneAsync(i, opName, alias, el, cancellationToken).ConfigureAwait(false)
                    : ExecuteOne(i, opName, alias, el);
                if (alias != null)
                {
                    string? primary = outcome.SegmentId ?? outcome.OverlayId ?? outcome.TextId ?? outcome.AudioId;
                    if (primary == null)
                        throw new OperationException($"Operation '{opName}' did not produce an id for alias '{alias}'.");
                    _aliases[alias] = primary;
                }
                _outcomes.Add(outcome);
            }
            catch (OperationException ex)
            {
                throw new OperationBatchFailure(i, opName, ex.Reason ?? "invalidParams", ex.Message, _outcomes.ToList());
            }
        }
        return _outcomes;
    }

    private string? ParseAlias(string opName, JsonElement el)
    {
        if (!el.TryGetProperty("as", out var av) || av.ValueKind == JsonValueKind.Null) return null;
        if (av.ValueKind != JsonValueKind.String)
            throw new OperationException("as must be a string.");
        string alias = av.GetString()!;
        if (alias.Length == 0 || !IsAliasStart(alias[0]) || alias.Skip(1).Any(c => !IsAliasPart(c)))
            throw new OperationException("as must be an identifier (letters, digits or underscore, not starting with a digit).");
        if (!CreateOps.Contains(opName))
            throw new OperationException($"Operation '{opName}' does not create an item and cannot use 'as'.");
        if (_aliases.ContainsKey(alias))
            throw new OperationException($"Alias '{alias}' is already used in this batch.");
        return alias;
    }

    private static bool IsAliasStart(char c) => char.IsAsciiLetter(c) || c == '_';
    private static bool IsAliasPart(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';

    private OperationOutcome ExecuteOne(int index, string opName, string? alias, JsonElement el)
    {
        return opName switch
        {
            "project.update_settings" => ProjectUpdateSettings(index, opName, alias, el),
            "project.update_custom_code" => ProjectUpdateCustomCode(index, opName, alias, el),
            "timeline.update" => TimelineUpdate(index, opName, alias, el),
            "main.add_media" => MainAddMedia(index, opName, alias, el),
            "main.add_blank" => MainAddBlank(index, opName, alias, el),
            "main.add_group" => MainAddGroup(index, opName, alias, el),
            "main.update_segment" => MainUpdateSegment(index, opName, alias, el),
            "main.set_transition" => MainSetTransition(index, opName, alias, el),
            "main.move" => MainMove(index, opName, alias, el),
            "main.split" => MainSplit(index, opName, alias, el),
            "main.split_by_scene" => throw new InvalidOperationException("main.split_by_scene is async."),
            "main.delete" => MainDelete(index, opName, alias, el),
            "main.trim_before" => MainTrim(index, opName, alias, el, before: true),
            "main.trim_after" => MainTrim(index, opName, alias, el, before: false),
            "main.ungroup" => MainUngroup(index, opName, alias, el),
            "overlay.add_media" => OverlayAddMedia(index, opName, alias, el),
            "overlay.add_box" => OverlayAddBox(index, opName, alias, el),
            "overlay.add_blur" => OverlayAddBlur(index, opName, alias, el),
            "overlay.update" => OverlayUpdate(index, opName, alias, el),
            "overlay.delete" => OverlayDelete(index, opName, alias, el),
            "text.add" => TextAdd(index, opName, alias, el),
            "text.update" => TextUpdate(index, opName, alias, el),
            "text.delete" => TextDelete(index, opName, alias, el),
            "audio.add" => AudioAdd(index, opName, alias, el),
            "audio.update" => AudioUpdate(index, opName, alias, el),
            "audio.delete" => AudioDelete(index, opName, alias, el),
            "motion.enable" => MotionEnable(index, opName, alias, el),
            "motion.remove" => MotionRemove(index, opName, alias, el),
            "motion.set_position" => MotionSetPosition(index, opName, alias, el),
            "motion.set_keyframes" => MotionSetKeyframes(index, opName, alias, el),
            "motion.add_keyframe" => MotionAddKeyframe(index, opName, alias, el),
            "motion.delete_keyframe" => MotionDeleteKeyframe(index, opName, alias, el),
            "motion.set_easing" => MotionSetEasing(index, opName, alias, el),
            _ => throw new OperationException($"Unknown operation '{opName}'.", "unknownOperation"),
        };
    }

    // ---- Shared helpers ----------------------------------------------------------------

    private static OperationOutcome Outcome(int index, string opName, string? alias, string? timelineId = null) => new()
    {
        Index = index,
        Op = opName,
        Alias = alias,
        TimelineId = timelineId,
    };

    private static void Allowed(JsonElement el, params string[] specific) =>
        AutomationJson.RejectUnknown(el, ["op", "as", "timelineId", .. specific]);

    private string? ReadTimelineId(JsonElement el)
    {
        if (!el.TryGetProperty("timelineId", out var tv)) return null;
        if (tv.ValueKind != JsonValueKind.String)
            throw new OperationException("timelineId must be a string.");
        string value = tv.GetString()!;
        if (value.Length == 0) throw new OperationException("timelineId must not be empty.");
        if (value.StartsWith('$'))
            throw new OperationException("timelineId does not accept aliases; use a literal \"root\" or group id.");
        return value;
    }

    private (Timeline Timeline, string Id) ResolveTimeline(JsonElement el)
    {
        string id = ReadTimelineId(el) ?? _ctx.DefaultTimelineId;
        if (string.IsNullOrEmpty(id)) id = "root";
        if (id.StartsWith('$'))
            throw new OperationException("timelineId does not accept aliases; use a literal \"root\" or group id.");
        if (id == "root") return (_ctx.Project.Timeline, "root");
        if (_ctx.Project.FindGroup(id) is not { } group)
            throw new OperationException($"Timeline '{id}' was not found.", "timelineNotFound");
        return (group.Content, id);
    }

    private string ResolveId(string raw)
    {
        if (raw.Length > 1 && raw[0] == '$')
        {
            string alias = raw[1..];
            if (!_aliases.TryGetValue(alias, out var value))
                throw new OperationException($"Unknown alias '{raw}'.");
            return value;
        }
        return raw;
    }

    private static string RequiredId(JsonElement el, string name)
    {
        string value = AutomationJson.RequireString(el, name);
        if (value.Length == 0) throw new OperationException($"{name} must not be empty.");
        return value;
    }

    private static string? OptionalLabel(JsonElement el, string name)
    {
        string? value = AutomationJson.NullableString(el, name, out _);
        if (value == null) return null;
        value = value.Trim();
        return value.Length == 0 ? null : value;
    }

    private static void EnsureEvenFrameSize(ProjectSettings s) => AutomationSettings.Validate(s);

    private void EnsureFormatDecided(string action)
    {
        if (!_ctx.FormatPending) return;
        throw new OperationException(
            $"{action} is not available while the project format is still pending. Set the project format first or create a new project.",
            "formatPending");
    }

    private static (int Index, Segment Segment) FindSegment(Timeline tl, string id, string timelineId)
    {
        int index = tl.Main.FindIndex(s => s.Id == id);
        if (index < 0) throw new OperationException($"Segment '{id}' was not found on timeline '{timelineId}'.");
        return (index, tl.Main[index]);
    }

    private static (int Index, OverlayItem Overlay) FindOverlay(Timeline tl, string id, string timelineId)
    {
        int index = tl.Overlays.FindIndex(o => o.Id == id);
        if (index < 0) throw new OperationException($"Overlay '{id}' was not found on timeline '{timelineId}'.");
        return (index, tl.Overlays[index]);
    }

    private static (int Index, TextItem Text) FindText(Timeline tl, string id, string timelineId)
    {
        int index = tl.Texts.FindIndex(t => t.Id == id);
        if (index < 0) throw new OperationException($"Text '{id}' was not found on timeline '{timelineId}'.");
        return (index, tl.Texts[index]);
    }

    private static (int Index, AudioClip Audio) FindAudio(Timeline tl, string id, string timelineId)
    {
        int index = tl.Audio.FindIndex(a => a.Id == id);
        if (index < 0) throw new OperationException($"Audio clip '{id}' was not found on timeline '{timelineId}'.");
        return (index, tl.Audio[index]);
    }

    private MediaItem RequireMedia(string id, bool picture)
    {
        if (_ctx.Project.FindMedia(id) is not { } media)
            throw new OperationException($"Media '{id}' was not found.");
        if (picture && media.Kind == MediaKind.Audio)
            throw new OperationException($"Media '{id}' is audio-only and cannot be used as a picture source.");
        return media;
    }

    // ---- Project and timeline ----------------------------------------------------------

    private OperationOutcome ProjectUpdateCustomCode(int index, string opName, string? alias, JsonElement el)
    {
        if (el.TryGetProperty("timelineId", out _))
            throw new OperationException("project.update_custom_code is project-wide and does not accept timelineId.", "invalidParams");
        Allowed(el, "start", "end");
        bool hasStart = el.TryGetProperty("start", out _);
        bool hasEnd = el.TryGetProperty("end", out _);
        if (!hasStart && !hasEnd)
            throw new OperationException("project.update_custom_code requires start and/or end.");
        string? start = AutomationJson.NullableString(el, "start", out _);
        string? end = AutomationJson.NullableString(el, "end", out _);
        var outcome = Outcome(index, opName, alias);
        if (hasStart) { _ctx.Project.CustomCodeStart = start ?? ""; outcome.ChangedFields.Add("start"); }
        if (hasEnd) { _ctx.Project.CustomCodeEnd = end ?? ""; outcome.ChangedFields.Add("end"); }
        return outcome;
    }

    private OperationOutcome ProjectUpdateSettings(int index, string opName, string? alias, JsonElement el)
    {
        if (el.TryGetProperty("timelineId", out _))
            throw new OperationException("project.update_settings is project-wide and does not accept timelineId.", "invalidParams");
        Allowed(el, "patch");
        if (!AutomationJson.TryGetNonNull(el, "patch", out var patch))
            throw new OperationException("patch is required and must be an object.");
        if (patch.ValueKind != JsonValueKind.Object)
            throw new OperationException("patch must be an object.");
        var outcome = Outcome(index, opName, alias);
        var settings = AutomationSettings.Apply(_ctx.Project.Settings, patch, outcome.ChangedFields);
        EnsureEvenFrameSize(settings);
        Edits.ApplySettings(_ctx.Project, settings);
        _ctx.FormatPending = false;
        return outcome;
    }

    private OperationOutcome TimelineUpdate(int index, string opName, string? alias, JsonElement el)
    {
        Allowed(el, "patch");
        if (!AutomationJson.TryGetNonNull(el, "patch", out var patch))
            throw new OperationException("patch is required and must be an object.");
        if (patch.ValueKind != JsonValueKind.Object)
            throw new OperationException("patch must be an object.");
        var (tl, timelineId) = ResolveTimeline(el);
        var outcome = Outcome(index, opName, alias, timelineId);
        AutomationJson.RejectUnknown(patch, "fadeInFrames", "fadeOutFrames", "fadeInColor", "fadeOutColor");
        AutomationJson.EnsureNonNullWhenPresent(patch, "fadeInFrames", "fadeOutFrames", "fadeInColor", "fadeOutColor");
        if (!patch.EnumerateObject().Any())
            throw new OperationException("patch must contain at least one field.");
        var updates = new List<Action>();
        foreach (var property in patch.EnumerateObject())
        {
            switch (property.Name)
            {
                case "fadeInFrames":
                {
                    int v = AutomationJson.OptionalInt(patch, "fadeInFrames", tl.FadeInFrames, min: 0);
                    updates.Add(() => tl.FadeInFrames = v);
                    outcome.ChangedFields.Add("fadeInFrames");
                    break;
                }
                case "fadeOutFrames":
                {
                    int v = AutomationJson.OptionalInt(patch, "fadeOutFrames", tl.FadeOutFrames, min: 0);
                    updates.Add(() => tl.FadeOutFrames = v);
                    outcome.ChangedFields.Add("fadeOutFrames");
                    break;
                }
                case "fadeInColor":
                {
                    int v = AutomationJson.ParseColor(patch, "fadeInColor");
                    updates.Add(() => tl.FadeInColor = v);
                    outcome.ChangedFields.Add("fadeInColor");
                    break;
                }
                case "fadeOutColor":
                {
                    int v = AutomationJson.ParseColor(patch, "fadeOutColor");
                    updates.Add(() => tl.FadeOutColor = v);
                    outcome.ChangedFields.Add("fadeOutColor");
                    break;
                }
            }
        }
        foreach (var update in updates) update();
        return outcome;
    }

    // ---- Main track --------------------------------------------------------------------

    private OperationOutcome MainAddMedia(int index, string opName, string? alias, JsonElement el)
    {
        Allowed(el, "mediaId", "in", "out", "index", "fit", "label", "volume", "customCode");
        AutomationJson.EnsureNonNullWhenPresent(el, "in", "out", "index", "volume");
        EnsureFormatDecided("Adding media to the timeline");
        var (tl, timelineId) = ResolveTimeline(el);
        string mediaId = ResolveId(RequiredId(el, "mediaId"));
        var media = RequireMedia(mediaId, picture: true);
        int @in = AutomationJson.OptionalInt(el, "in", 0, min: 0);
        int? @out = AutomationJson.OptionalIntOrNull(el, "out", min: 0);
        if (@out is int o && o < @in) throw new OperationException("out must be >= in.");
        int? insertIndex = AutomationJson.OptionalIntOrNull(el, "index", min: 0);
        if (insertIndex is int ii && ii > tl.Main.Count)
            throw new OperationException($"index {ii} is out of range (0..{tl.Main.Count}).");
        FitMode? fit = AutomationJson.OptionalEnum<FitMode>(el, "fit", out _);
        string? label = OptionalLabel(el, "label");
        double volume = AutomationJson.OptionalNumber(el, "volume", 1.0, min: 0);
        string customCode = AutomationJson.NullableString(el, "customCode", out _) ?? "";

        var seg = Edits.AddSegment(_ctx.Project, media, @in, @out, insertIndex ?? -1, tl);
        seg.Fit = fit;
        seg.Label = label;
        seg.Volume = volume;
        seg.CustomCode = customCode;
        var outcome = Outcome(index, opName, alias, timelineId);
        outcome.SegmentId = seg.Id;
        outcome.CreatedIds.Add(seg.Id);
        return outcome;
    }

    private OperationOutcome MainAddBlank(int index, string opName, string? alias, JsonElement el)
    {
        Allowed(el, "length", "color", "index", "customCode");
        AutomationJson.EnsureNonNullWhenPresent(el, "length", "color", "index");
        EnsureFormatDecided("Adding a blank clip");
        var (tl, timelineId) = ResolveTimeline(el);
        int? length = AutomationJson.OptionalIntOrNull(el, "length", min: 1);
        int color = AutomationJson.OptionalColor(el, "color", out bool colorPresent) ?? 0x000000;
        _ = colorPresent;
        int? insertIndex = AutomationJson.OptionalIntOrNull(el, "index", min: 0);
        if (insertIndex is int ii && ii > tl.Main.Count)
            throw new OperationException($"index {ii} is out of range (0..{tl.Main.Count}).");
        string customCode = AutomationJson.NullableString(el, "customCode", out _) ?? "";
        var seg = Edits.AddBlankClip(_ctx.Project, length, color, insertIndex ?? -1, tl);
        seg.CustomCode = customCode;
        var outcome = Outcome(index, opName, alias, timelineId);
        outcome.SegmentId = seg.Id;
        outcome.CreatedIds.Add(seg.Id);
        return outcome;
    }

    private OperationOutcome MainAddGroup(int index, string opName, string? alias, JsonElement el)
    {
        Allowed(el, "segmentIds", "overlayIds", "textIds", "audioIds", "index", "length", "label", "customCode");
        bool grouping = el.TryGetProperty("segmentIds", out var segmentsElement) && segmentsElement.ValueKind != JsonValueKind.Null;
        if (grouping && segmentsElement.ValueKind != JsonValueKind.Array)
            throw new OperationException("segmentIds must be an array of segment ids.");
        var (tl, timelineId) = ResolveTimeline(el);
        string customCode = AutomationJson.NullableString(el, "customCode", out _) ?? "";
        string? requestedLabel = null;
        bool hasLabel = el.TryGetProperty("label", out var labelElement);
        if (hasLabel && labelElement.ValueKind != JsonValueKind.Null)
        {
            if (labelElement.ValueKind != JsonValueKind.String)
                throw new OperationException("label must be a string or null.");
            requestedLabel = labelElement.GetString()!.Trim();
            if (requestedLabel.Length == 0)
                throw new OperationException("label must not be empty.");
        }
        string? ValidateNewLabel()
        {
            if (requestedLabel == null) return null;
            var probe = new Segment { GroupId = "__new_group__" };
            if (!Edits.ValidateGroupLabel(_ctx.Project, probe, requestedLabel, out string? error))
                throw new OperationException(error!);
            return requestedLabel;
        }

        if (!grouping)
        {
            static bool NonNull(JsonElement el, string name) =>
                el.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null;
            if (NonNull(el, "overlayIds") || NonNull(el, "textIds") || NonNull(el, "audioIds"))
                throw new OperationException("overlayIds, textIds and audioIds require segmentIds.");
            AutomationJson.EnsureNonNullWhenPresent(el, "index", "length");
            EnsureFormatDecided("Adding an empty group");
            int? insertIndex = AutomationJson.OptionalIntOrNull(el, "index", min: 0);
            if (insertIndex is int ii && ii > tl.Main.Count)
                throw new OperationException($"index {ii} is out of range (0..{tl.Main.Count}).");
            int? length = AutomationJson.OptionalIntOrNull(el, "length", min: 1);
            string? emptyLabel = ValidateNewLabel();
            var clip = Edits.AddEmptyGroup(_ctx.Project, insertIndex ?? -1, tl);
            if (length is int groupLength)
            {
                clip.In = 0;
                clip.Out = groupLength - 1;
            }
            if (emptyLabel != null) clip.Label = emptyLabel;
            clip.CustomCode = customCode;
            var outcome = Outcome(index, opName, alias, timelineId);
            outcome.SegmentId = clip.Id;
            outcome.GroupId = clip.GroupId;
            outcome.CreatedIds.Add(clip.Id);
            return outcome;
        }

        if (el.TryGetProperty("index", out _) || el.TryGetProperty("length", out _))
            throw new OperationException("index and length are only valid when segmentIds is omitted.");
        var segmentIds = ReadIdArray(el, "segmentIds");
        if (segmentIds.Count == 0)
            throw new OperationException("Select at least one video clip to group.");
        var segmentIndices = new List<int>();
        foreach (string id in segmentIds)
        {
            int segIndex = tl.Main.FindIndex(s => s.Id == id);
            if (segIndex < 0)
                throw new OperationException($"Segment '{id}' was not found on timeline '{timelineId}'.");
            if (!segmentIndices.Contains(segIndex)) segmentIndices.Add(segIndex);
        }
        var overlayIndices = ResolveIdIndices(el, "overlayIds", timelineId,
            id => tl.Overlays.FindIndex(o => o.Id == id), "Overlay");
        var textIndices = ResolveIdIndices(el, "textIds", timelineId,
            id => tl.Texts.FindIndex(t => t.Id == id), "Text");
        var audioIndices = ResolveIdIndices(el, "audioIds", timelineId,
            id => tl.Audio.FindIndex(a => a.Id == id), "Audio clip");
        string? groupLabel = ValidateNewLabel();
        var plan = Edits.PlanGroup(_ctx.Project, tl, segmentIndices, overlayIndices, textIndices, audioIndices);
        if (!plan.Ok)
            throw new OperationException(plan.Error!, "invalidParams");
        var movedIds = plan.Segments.Select(i => tl.Main[i].Id)
            .Concat(plan.Overlays.Select(i => tl.Overlays[i].Id))
            .Concat(plan.Texts.Select(i => tl.Texts[i].Id))
            .Concat(plan.Audio.Select(i => tl.Audio[i].Id))
            .ToList();
        var groupClip = Edits.ApplyGroup(_ctx.Project, tl, plan);
        if (groupClip == null)
            throw new OperationException("Could not group the selected items.");
        if (groupLabel != null) groupClip.Label = groupLabel;
        groupClip.CustomCode = customCode;
        var grouped = Outcome(index, opName, alias, timelineId);
        grouped.SegmentId = groupClip.Id;
        grouped.GroupId = groupClip.GroupId;
        grouped.CreatedIds.Add(groupClip.Id);
        grouped.ChangedIds.AddRange(movedIds);
        grouped.Warnings.AddRange(plan.Warnings);
        return grouped;
    }

    private List<string> ReadIdArray(JsonElement el, string name)
    {
        if (!el.TryGetProperty(name, out var array) || array.ValueKind == JsonValueKind.Null) return [];
        if (array.ValueKind != JsonValueKind.Array)
            throw new OperationException($"{name} must be an array of ids.");
        var ids = new List<string>();
        int pos = 0;
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
                throw new OperationException($"{name}[{pos}] must be a string id.");
            string raw = item.GetString()!;
            if (raw.Length == 0) throw new OperationException($"{name}[{pos}] must not be empty.");
            ids.Add(ResolveId(raw));
            pos++;
        }
        return ids;
    }

    private List<int> ResolveIdIndices(JsonElement el, string name, string timelineId,
        Func<string, int> find, string kind)
    {
        var result = new List<int>();
        foreach (string id in ReadIdArray(el, name))
        {
            int i = find(id);
            if (i < 0)
                throw new OperationException($"{kind} '{id}' was not found on timeline '{timelineId}'.");
            if (!result.Contains(i)) result.Add(i);
        }
        return result;
    }

    private OperationOutcome MainUpdateSegment(int index, string opName, string? alias, JsonElement el)
    {
        Allowed(el, "segmentId", "patch");
        var (tl, timelineId) = ResolveTimeline(el);
        string id = ResolveId(RequiredId(el, "segmentId"));
        var (_, seg) = FindSegment(tl, id, timelineId);
        if (!AutomationJson.TryGetNonNull(el, "patch", out var patch) || patch.ValueKind != JsonValueKind.Object)
            throw new OperationException("patch is required and must be an object.");
        AutomationJson.RejectUnknown(patch,
            "in", "out", "length", "fit", "label", "volume", "speed", "loops", "crop", "blankColor", "customCode");
        if (!patch.EnumerateObject().Any())
            throw new OperationException("patch must contain at least one field.");
        AutomationJson.EnsureNonNullWhenPresent(patch,
            "in", "out", "length", "volume", "speed", "loops", "blankColor");

        bool hasIn = AutomationJson.Has(patch, "in");
        bool hasOut = AutomationJson.Has(patch, "out");
        bool hasLength = AutomationJson.Has(patch, "length");
        if (hasLength && (hasIn || hasOut))
            throw new OperationException("length cannot be combined with in or out.");
        if (seg.IsBlank && (hasIn || hasOut))
            throw new OperationException("Blank clips use length and blankColor, not in/out.");

        var outcome = Outcome(index, opName, alias, timelineId);
        int? newIn = AutomationJson.OptionalIntOrNull(patch, "in", min: 0);
        int? newOut = AutomationJson.OptionalIntOrNull(patch, "out", min: 0);
        int? newLength = AutomationJson.OptionalIntOrNull(patch, "length", min: 1);
        bool hasFit = patch.TryGetProperty("fit", out var fitElement);
        FitMode? fit = hasFit && fitElement.ValueKind != JsonValueKind.Null
            ? AutomationJson.ReadEnumElement<FitMode>(fitElement, "fit")
            : null;
        bool hasLabel = patch.TryGetProperty("label", out var labelElement);
        string? newLabel = null;
        if (hasLabel && labelElement.ValueKind != JsonValueKind.Null)
        {
            if (labelElement.ValueKind != JsonValueKind.String)
                throw new OperationException("label must be a string or null.");
            string text = labelElement.GetString()!.Trim();
            newLabel = text.Length == 0 ? null : text;
        }
        bool hasVolume = patch.TryGetProperty("volume", out _);
        double newVolume = hasVolume ? AutomationJson.OptionalNumber(patch, "volume", 1, min: 0) : seg.Volume;
        bool hasSpeed = patch.TryGetProperty("speed", out _);
        double rawSpeed = hasSpeed ? AutomationJson.OptionalNumber(patch, "speed", 1, min: double.Epsilon) : seg.Speed;
        bool hasLoops = patch.TryGetProperty("loops", out _);
        int newLoops = hasLoops ? AutomationJson.OptionalInt(patch, "loops", 1, min: 1, max: 100000) : seg.Loops;
        bool hasCrop = patch.TryGetProperty("crop", out var cropElement);
        CropRect? crop = seg.Crop;
        if (hasCrop)
        {
            if (cropElement.ValueKind == JsonValueKind.Null) crop = null;
            else if (cropElement.ValueKind == JsonValueKind.Object)
            {
                if (seg.IsBlank || seg.IsGroup)
                    throw new OperationException("crop is not supported for blank or group clips.");
                AutomationJson.RejectUnknown(cropElement, "left", "top", "right", "bottom");
                int left = AutomationJson.OptionalInt(cropElement, "left", 0, min: 0);
                int top = AutomationJson.OptionalInt(cropElement, "top", 0, min: 0);
                int right = AutomationJson.OptionalInt(cropElement, "right", 0, min: 0);
                int bottom = AutomationJson.OptionalInt(cropElement, "bottom", 0, min: 0);
                var nc = new CropRect { Left = left, Top = top, Right = right, Bottom = bottom };
                crop = nc.IsEmpty ? null : nc;
            }
            else throw new OperationException("crop must be an object or null.");
        }
        bool hasCustomCode = patch.TryGetProperty("customCode", out var customCodeElement);
        string? newCustomCode = null;
        if (hasCustomCode)
        {
            if (customCodeElement.ValueKind == JsonValueKind.Null) newCustomCode = "";
            else if (customCodeElement.ValueKind == JsonValueKind.String) newCustomCode = customCodeElement.GetString()!;
            else throw new OperationException("customCode must be a string or null.");
        }
        bool hasBlankColor = patch.TryGetProperty("blankColor", out var blankColorElement);
        if (hasBlankColor && seg.IsBlank)
        {
            if (blankColorElement.ValueKind == JsonValueKind.Null)
                throw new OperationException("blankColor cannot be null.");
            AutomationJson.ParseColorValue(blankColorElement, "blankColor");
        }
        else if (hasBlankColor)
        {
            throw new OperationException("blankColor is only supported for blank clips.");
        }
        if (hasFit && (seg.IsBlank || seg.IsGroup))
            throw new OperationException("fit is not supported for blank or group clips.");
        if (seg.IsBlank && hasLength && (hasSpeed || hasLoops))
            throw new OperationException("length cannot be combined with speed or loops for blank clips.");

        double speed = Math.Clamp(rawSpeed, 0.001, 1000);
        if (hasSpeed)
        {
            var trial = new Segment { In = seg.In, Out = seg.Out, Speed = speed };
            if (trial.Length < 1)
                throw new OperationException($"Speed {rawSpeed:0.###} is too fast for a {seg.SourceLength}-frame segment (no frames left).");
        }
        if (hasLabel && seg.IsGroup &&
            !Edits.ValidateGroupLabel(_ctx.Project, seg, newLabel ?? "", out string? labelError))
            throw new OperationException(labelError!);

        if (newLength is int len)
        {
            if (seg.IsBlank) Edits.SetBlankClipLength(seg, len);
            else
            {
                int calculated = Edits.SegmentOutForLength(_ctx.Project, seg, len);
                if (calculated != seg.Out) seg.Out = calculated;
            }
            outcome.ChangedFields.Add("length");
        }
        if (newIn is int inValue)
        {
            int clamped = seg.IsGroup
                ? Math.Min(inValue, Math.Min(seg.Out, Edits.GroupContentLength(_ctx.Project, seg) - 1))
                : Math.Min(inValue, seg.Out);
            if (seg.In != clamped) seg.In = clamped;
            outcome.ChangedFields.Add("in");
        }
        if (newOut is int outValue)
        {
            int clamped = Edits.ClampSegmentOut(_ctx.Project, seg, outValue);
            if (seg.Out != clamped) seg.Out = clamped;
            outcome.ChangedFields.Add("out");
        }
        if (hasFit)
        {
            seg.Fit = fit;
            outcome.ChangedFields.Add("fit");
        }
        if (hasLabel)
        {
            seg.Label = newLabel;
            outcome.ChangedFields.Add("label");
        }
        if (hasVolume)
        {
            seg.Volume = newVolume;
            outcome.ChangedFields.Add("volume");
        }
        if (hasSpeed)
        {
            seg.Speed = speed;
            outcome.ChangedFields.Add("speed");
        }
        if (hasLoops)
        {
            seg.Loops = newLoops;
            outcome.ChangedFields.Add("loops");
        }
        if (hasCrop)
        {
            seg.Crop = crop;
            outcome.ChangedFields.Add("crop");
        }
        if (hasBlankColor)
        {
            seg.BlankColor = AutomationJson.ParseColorValue(blankColorElement, "blankColor");
            outcome.ChangedFields.Add("blankColor");
        }
        if (hasCustomCode)
        {
            seg.CustomCode = newCustomCode!;
            outcome.ChangedFields.Add("customCode");
        }
        outcome.SegmentId = seg.Id;
        outcome.ChangedIds.Add(seg.Id);
        return outcome;
    }

    private OperationOutcome MainSetTransition(int index, string opName, string? alias, JsonElement el)
    {
        Allowed(el, "segmentId", "transition");
        var (tl, timelineId) = ResolveTimeline(el);
        string id = ResolveId(RequiredId(el, "segmentId"));
        var (_, seg) = FindSegment(tl, id, timelineId);
        if (!el.TryGetProperty("transition", out var tv))
            throw new OperationException("transition is required (object or null).");
        var outcome = Outcome(index, opName, alias, timelineId);
        if (tv.ValueKind == JsonValueKind.Null)
        {
            seg.TransitionOut = null;
        }
        else if (tv.ValueKind == JsonValueKind.Object)
        {
            AutomationJson.RejectUnknown(tv, "kind", "frames", "color");
            var kind = AutomationJson.ParseEnum<TransitionKind>(tv, "kind");
            if (kind == TransitionKind.Cut)
            {
                seg.TransitionOut = null;
            }
            else
            {
                int defaultFrames = Math.Max(1, _ctx.Project.Settings.Fps.FramesFor(0.5));
                int frames = AutomationJson.OptionalIntOrNull(tv, "frames", min: 1)
                    ?? seg.TransitionOut?.Frames ?? defaultFrames;
                int color = AutomationJson.OptionalColor(tv, "color", out _)
                    ?? seg.TransitionOut?.Color ?? 0x000000;
                seg.TransitionOut = new Transition { Kind = kind, Frames = frames, Color = color };
            }
        }
        else
        {
            throw new OperationException("transition must be an object or null.");
        }
        outcome.SegmentId = seg.Id;
        outcome.ChangedIds.Add(seg.Id);
        outcome.ChangedFields.Add("transitionOut");
        return outcome;
    }

    private OperationOutcome MainMove(int index, string opName, string? alias, JsonElement el)
    {
        Allowed(el, "segmentId", "fromIndex", "toIndex");
        var (tl, timelineId) = ResolveTimeline(el);
        int to = AutomationJson.RequireInt(el, "toIndex", min: 0);
        if (tl.Main.Count == 0) throw new OperationException("The main track has no clips to move.");
        if (to >= tl.Main.Count)
            throw new OperationException($"toIndex {to} is out of range (0..{tl.Main.Count - 1}).");
        string? rawId = AutomationJson.OptionalString(el, "segmentId");
        int? fromIndex = AutomationJson.OptionalIntOrNull(el, "fromIndex", min: 0);
        if ((rawId == null) == (fromIndex == null))
            throw new OperationException("Provide exactly one of segmentId or fromIndex.");
        int from;
        string movedId;
        if (rawId != null)
        {
            string id = ResolveId(rawId);
            var found = FindSegment(tl, id, timelineId);
            from = found.Index;
            movedId = id;
        }
        else
        {
            from = fromIndex!.Value;
            if (from >= tl.Main.Count)
                throw new OperationException($"fromIndex {from} is out of range (0..{tl.Main.Count - 1}).");
            movedId = tl.Main[from].Id;
        }
        Edits.Move(_ctx.Project, from, to, tl);
        var outcome = Outcome(index, opName, alias, timelineId);
        outcome.SegmentId = movedId;
        outcome.ChangedIds.Add(movedId);
        outcome.ChangedFields.Add("index");
        return outcome;
    }

    private OperationOutcome MainSplit(int index, string opName, string? alias, JsonElement el)
    {
        Allowed(el, "frame");
        var (tl, timelineId) = ResolveTimeline(el);
        int frame = AutomationJson.RequireInt(el, "frame", min: 0);
        if (!Edits.CanSplitAt(_ctx.Project, frame, tl))
            throw new OperationException($"No main-track clip can be split at frame {frame} on timeline '{timelineId}'.");
        int hit = Edits.HitTest(_ctx.Project, frame, tl);
        var original = tl.Main[hit];
        var second = Edits.SplitAt(_ctx.Project, frame, tl)!;
        var outcome = Outcome(index, opName, alias, timelineId);
        outcome.SegmentId = second.Id;
        outcome.SplitSegmentIds = [original.Id, second.Id];
        outcome.CreatedIds.Add(second.Id);
        outcome.ChangedIds.Add(original.Id);
        outcome.ChangedFields.Add("out");
        return outcome;
    }

    private async Task<OperationOutcome> MainSplitBySceneAsync(int index, string opName, string? alias,
        JsonElement el, CancellationToken cancellationToken)
    {
        Allowed(el, "segmentId", "threshold");
        AutomationJson.EnsureNonNullWhenPresent(el, "segmentId", "threshold");
        EnsureFormatDecided("Splitting by scene");
        var (tl, timelineId) = ResolveTimeline(el);
        string id = ResolveId(RequiredId(el, "segmentId"));
        var (segIndex, seg) = FindSegment(tl, id, timelineId);
        if (seg.IsGroup)
            throw new OperationException("Group clips cannot be split by scene.", "invalidState");
        if (seg.IsBlank)
            throw new OperationException("Blank clips cannot be split by scene.", "invalidState");
        if (seg.Loops > 1)
            throw new OperationException("Looped clips cannot be split by scene.", "invalidState");
        if (_ctx.Project.FindMedia(seg.MediaId) is not { Kind: MediaKind.Video } media)
            throw new OperationException("Only video clips can be split by scene.", "invalidState");
        if (!File.Exists(media.Path))
            throw new OperationException($"Media file for segment '{id}' was not found.", "invalidState");
        if (string.IsNullOrEmpty(_ctx.FfmpegPath) || !File.Exists(_ctx.FfmpegPath))
            throw new OperationException("ffmpeg.exe was not found. Configure it in File → Options.", "invalidState");

        double threshold = AutomationJson.OptionalNumber(el, "threshold", SceneDetection.DefaultThreshold,
            min: 0.05, max: 0.95);
        var (scanStart, scanDuration) = SceneDetection.TrimmedScanRange(_ctx.Project.Settings.Fps, seg.In, seg.Out);
        SceneDetectionResult detected;
        try
        {
            detected = await SceneDetection.DetectAsync(_ctx.FfmpegPath, media.Path, media.IsScript,
                threshold, scanStart, scanDuration, progress: null, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw new OperationException("Scene detection was cancelled.", "operationFailed");
        }
        if (detected.Error != null)
            throw new OperationException($"Scene detection failed: {detected.Error}", "operationFailed");

        var sourceFrames = detected.Timestamps
            .Select(t => SceneDetection.FrameForTime(t, _ctx.Project.Settings.Fps))
            .Where(f => f > seg.In && f <= seg.Out)
            .Distinct()
            .OrderBy(f => f)
            .ToList();
        int cuts = Edits.SplitSegmentAtSourceFrames(_ctx.Project, tl, segIndex, sourceFrames);

        var outcome = Outcome(index, opName, alias, timelineId);
        outcome.SegmentId = seg.Id;
        outcome.SplitSegmentIds.Add(seg.Id);
        if (cuts == 0)
        {
            outcome.Warnings.Add(
                $"No scene changes found in segment '{seg.Id}' at threshold {threshold:0.###}.");
            return outcome;
        }
        var created = tl.Main.Skip(segIndex + 1).Take(cuts).ToList();
        outcome.SplitSegmentIds.AddRange(created.Select(s => s.Id));
        outcome.CreatedIds.AddRange(created.Select(s => s.Id));
        outcome.ChangedIds.Add(seg.Id);
        outcome.ChangedFields.Add("out");
        return outcome;
    }

    private OperationOutcome MainDelete(int index, string opName, string? alias, JsonElement el)
    {
        Allowed(el, "segmentId");
        var (tl, timelineId) = ResolveTimeline(el);
        string id = ResolveId(RequiredId(el, "segmentId"));
        var (segIndex, _) = FindSegment(tl, id, timelineId);
        Edits.DeleteSegment(_ctx.Project, tl, segIndex);
        var outcome = Outcome(index, opName, alias, timelineId);
        outcome.SegmentId = id;
        outcome.DeletedIds.Add(id);
        return outcome;
    }

    private OperationOutcome MainUngroup(int index, string opName, string? alias, JsonElement el)
    {
        Allowed(el, "segmentId");
        var (tl, timelineId) = ResolveTimeline(el);
        string id = ResolveId(RequiredId(el, "segmentId"));
        var (_, clip) = FindSegment(tl, id, timelineId);
        if (!Edits.CanUngroup(_ctx.Project, clip, out var reason))
            throw new OperationException(reason ?? "This group clip can't be ungrouped.", "invalidState");
        var group = _ctx.Project.FindGroup(clip.GroupId);
        var restoredIds = new List<string>();
        if (group != null)
        {
            restoredIds.AddRange(group.Content.Main.Select(s => s.Id));
            restoredIds.AddRange(group.Content.Overlays.Select(o => o.Id));
            restoredIds.AddRange(group.Content.Texts.Select(t => t.Id));
            restoredIds.AddRange(group.Content.Audio.Select(a => a.Id));
        }
        string groupId = clip.GroupId!;
        if (!Edits.Ungroup(_ctx.Project, tl, clip))
            throw new OperationException(reason ?? "This group clip can't be ungrouped.", "invalidState");
        var outcome = Outcome(index, opName, alias, timelineId);
        outcome.SegmentId = id;
        outcome.GroupId = groupId;
        outcome.DeletedIds.Add(id);
        outcome.ChangedIds.AddRange(restoredIds);
        return outcome;
    }

    private OperationOutcome MainTrim(int index, string opName, string? alias, JsonElement el, bool before)
    {
        Allowed(el, "frame", "includeOtherLanes");
        var (tl, timelineId) = ResolveTimeline(el);
        int frame = AutomationJson.RequireInt(el, "frame", min: 0);
        bool include = AutomationJson.RequireBool(el, "includeOtherLanes");
        if (!Edits.CanTrimAtPlayhead(_ctx.Project, frame, before, include, out var reason, tl))
            throw new OperationException(reason ?? $"Cannot trim at frame {frame}.");
        bool affectsOthers = Edits.PlayheadTrimAffectsOtherLanes(tl, frame, before);
        var beforeItems = SnapshotTimelineItems(tl);
        if (!Edits.TrimAtPlayhead(_ctx.Project, frame, before, include, tl))
            throw new OperationException($"Cannot trim at frame {frame}.");
        var afterItems = SnapshotTimelineItems(tl);
        var outcome = Outcome(index, opName, alias, timelineId);
        foreach (var (id, state) in beforeItems)
        {
            if (!afterItems.TryGetValue(id, out var afterState))
                outcome.DeletedIds.Add(id);
            else if (!string.Equals(state, afterState, StringComparison.Ordinal))
                outcome.ChangedIds.Add(id);
        }
        foreach (string id in afterItems.Keys)
            if (!beforeItems.ContainsKey(id)) outcome.CreatedIds.Add(id);
        if (affectsOthers && include)
            outcome.Warnings.Add("Overlays, text and audio across this point were also trimmed because includeOtherLanes is true.");
        else if (affectsOthers)
            outcome.Warnings.Add("Overlays, text and audio across this point were left untouched because includeOtherLanes is false.");
        outcome.ChangedFields.Add(before ? "trimBefore" : "trimAfter");
        if (timelineId == _ctx.ActiveTimelineId)
        {
            _ctx.ClearSelection = true;
            if (before) _ctx.NewPlayhead = 0;
        }
        return outcome;
    }

    private static Dictionary<string, string> SnapshotTimelineItems(Timeline tl)
    {
        var snapshot = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var seg in tl.Main) snapshot[seg.Id] = JsonSerializer.Serialize(seg, AutomationProtocol.Json);
        foreach (var o in tl.Overlays) snapshot[o.Id] = JsonSerializer.Serialize(o, AutomationProtocol.Json);
        foreach (var t in tl.Texts) snapshot[t.Id] = JsonSerializer.Serialize(t, AutomationProtocol.Json);
        foreach (var a in tl.Audio) snapshot[a.Id] = JsonSerializer.Serialize(a, AutomationProtocol.Json);
        return snapshot;
    }

    // ---- Overlays ----------------------------------------------------------------------

    private OperationOutcome OverlayAddMedia(int index, string opName, string? alias, JsonElement el)
    {
        Allowed(el, "mediaId", "start", "length", "lane", "in", "x", "y", "width", "height",
            "opacity", "fadeIn", "fadeOut", "mode", "mask", "keyColor", "keyTolerance", "maskMediaId", "label", "customCode");
        AutomationJson.EnsureNonNullWhenPresent(el, "start", "length", "lane", "in", "x", "y", "opacity",
            "fadeIn", "fadeOut", "mode", "mask", "keyColor", "keyTolerance");
        EnsureFormatDecided("Adding an overlay");
        var (tl, timelineId) = ResolveTimeline(el);
        string mediaId = ResolveId(RequiredId(el, "mediaId"));
        var media = RequireMedia(mediaId, picture: true);
        int start = AutomationJson.RequireInt(el, "start", min: 0);
        int? length = AutomationJson.OptionalIntOrNull(el, "length", min: 1);
        int? lane = AutomationJson.OptionalIntOrNull(el, "lane", min: 0);
        int? inFrame = AutomationJson.OptionalIntOrNull(el, "in", min: 0);
        int? x = AutomationJson.OptionalIntOrNull(el, "x");
        int? y = AutomationJson.OptionalIntOrNull(el, "y");
        int? width = NullablePositiveInt(el, "width");
        int? height = NullablePositiveInt(el, "height");
        double opacity = AutomationJson.OptionalNumber(el, "opacity", 1.0, min: 0, max: 1);
        int fadeIn = AutomationJson.OptionalInt(el, "fadeIn", 0, min: 0);
        int fadeOut = AutomationJson.OptionalInt(el, "fadeOut", 0, min: 0);
        var mode = AutomationJson.OptionalEnum<OverlayMode>(el, "mode", out _);
        var mask = AutomationJson.OptionalEnum<OverlayMask>(el, "mask", out _);
        int? keyColor = AutomationJson.OptionalColor(el, "keyColor", out _);
        int keyTolerance = AutomationJson.OptionalInt(el, "keyTolerance", 100, min: 0, max: 255);
        string? maskMediaId = null;
        bool hasMaskMedia = el.TryGetProperty("maskMediaId", out var mmv);
        if (hasMaskMedia && mmv.ValueKind != JsonValueKind.Null)
        {
            if (mmv.ValueKind != JsonValueKind.String)
                throw new OperationException("maskMediaId must be a string or null.");
            maskMediaId = ResolveId(mmv.GetString()!);
            if (maskMediaId.Length == 0) maskMediaId = null;
            if (maskMediaId != null) RequireMedia(maskMediaId, picture: true);
        }
        string? label = OptionalLabel(el, "label");
        string customCode = AutomationJson.NullableString(el, "customCode", out _) ?? "";

        var o = Edits.AddOverlay(_ctx.Project, media, start, length, lane, tl);
        if (inFrame is int inValue)
        {
            if (media.Kind == MediaKind.Image)
                throw new OperationException("in is only supported for video overlays with source frames.");
            Edits.SetOverlayIn(_ctx.Project, o, inValue);
        }
        if (el.TryGetProperty("width", out _)) o.Width = width;
        if (el.TryGetProperty("height", out _)) o.Height = height;
        int defaultW = o.Width ?? (media.Info?.Width > 0 ? media.Info.Width : 0);
        int defaultH = o.Height ?? (media.Info?.Height > 0 ? media.Info.Height : 0);
        o.X = x ?? (defaultW > 0 ? (_ctx.Project.Settings.Width - defaultW) / 2 : 0);
        o.Y = y ?? (defaultH > 0 ? (_ctx.Project.Settings.Height - defaultH) / 2 : 0);
        o.Opacity = opacity;
        o.FadeIn = fadeIn;
        o.FadeOut = fadeOut;
        if (mode is OverlayMode m) o.Mode = m;
        if (mask is OverlayMask mk) o.Mask = mk;
        if (keyColor is int kc) o.KeyColor = kc;
        o.KeyTolerance = keyTolerance;
        if (hasMaskMedia) o.MaskMediaId = maskMediaId;
        if (o.Mask == OverlayMask.MaskClip && _ctx.Project.FindMedia(o.MaskMediaId ?? "") == null)
            o.MaskMediaId = media.Id;
        o.Label = label;
        o.CustomCode = customCode;

        var outcome = Outcome(index, opName, alias, timelineId);
        outcome.OverlayId = o.Id;
        outcome.CreatedIds.Add(o.Id);
        return outcome;
    }

    private OperationOutcome OverlayAddBox(int index, string opName, string? alias, JsonElement el)
    {
        Allowed(el, "start", "length", "x", "y", "width", "height",
            "boxColor", "opacity", "fadeIn", "fadeOut", "lane", "label", "customCode");
        AutomationJson.EnsureNonNullWhenPresent(el, "start", "length", "x", "y", "width", "height",
            "boxColor", "opacity", "fadeIn", "fadeOut", "lane");
        EnsureFormatDecided("Adding a box");
        var (tl, timelineId) = ResolveTimeline(el);
        int start = AutomationJson.RequireInt(el, "start", min: 0);
        int? length = AutomationJson.OptionalIntOrNull(el, "length", min: 1);
        int width = AutomationJson.RequireInt(el, "width", min: 1);
        int height = AutomationJson.RequireInt(el, "height", min: 1);
        int? x = AutomationJson.OptionalIntOrNull(el, "x");
        int? y = AutomationJson.OptionalIntOrNull(el, "y");
        int color = AutomationJson.OptionalColor(el, "boxColor", out _) ?? 0x000000;
        double opacity = AutomationJson.OptionalNumber(el, "opacity", 1.0, min: 0, max: 1);
        int fadeIn = AutomationJson.OptionalInt(el, "fadeIn", 0, min: 0);
        int fadeOut = AutomationJson.OptionalInt(el, "fadeOut", 0, min: 0);
        int? lane = AutomationJson.OptionalIntOrNull(el, "lane", min: 0);
        string? label = OptionalLabel(el, "label");
        string customCode = AutomationJson.NullableString(el, "customCode", out _) ?? "";

        var o = Edits.AddBox(_ctx.Project, start, length, width, height, color, lane, tl);
        o.X = x ?? (_ctx.Project.Settings.Width - width) / 2;
        o.Y = y ?? (_ctx.Project.Settings.Height - height) / 2;
        o.Opacity = opacity;
        o.FadeIn = fadeIn;
        o.FadeOut = fadeOut;
        o.Label = label;
        o.CustomCode = customCode;
        var outcome = Outcome(index, opName, alias, timelineId);
        outcome.OverlayId = o.Id;
        outcome.CreatedIds.Add(o.Id);
        return outcome;
    }

    private OperationOutcome OverlayAddBlur(int index, string opName, string? alias, JsonElement el)
    {
        Allowed(el, "start", "length", "x", "y", "width", "height", "blurStrength", "lane", "label", "customCode");
        AutomationJson.EnsureNonNullWhenPresent(el, "start", "length", "x", "y", "width", "height", "blurStrength", "lane");
        EnsureFormatDecided("Adding a blur box");
        var (tl, timelineId) = ResolveTimeline(el);
        int start = AutomationJson.RequireInt(el, "start", min: 0);
        int? length = AutomationJson.OptionalIntOrNull(el, "length", min: 1);
        int width = AutomationJson.RequireInt(el, "width", min: 1);
        int height = AutomationJson.RequireInt(el, "height", min: 1);
        int? x = AutomationJson.OptionalIntOrNull(el, "x");
        int? y = AutomationJson.OptionalIntOrNull(el, "y");
        int strength = AutomationJson.OptionalInt(el, "blurStrength", 8, min: 2, max: 100);
        int? lane = AutomationJson.OptionalIntOrNull(el, "lane", min: 0);
        string? label = OptionalLabel(el, "label");
        string customCode = AutomationJson.NullableString(el, "customCode", out _) ?? "";

        var o = Edits.AddBlur(_ctx.Project, start, length, width, height, x, y, lane, tl);
        o.BlurStrength = strength;
        o.Label = label;
        o.CustomCode = customCode;
        var outcome = Outcome(index, opName, alias, timelineId);
        outcome.OverlayId = o.Id;
        outcome.CreatedIds.Add(o.Id);
        return outcome;
    }

    private OperationOutcome OverlayUpdate(int index, string opName, string? alias, JsonElement el)
    {
        Allowed(el, "overlayId", "patch");
        var (tl, timelineId) = ResolveTimeline(el);
        string id = ResolveId(RequiredId(el, "overlayId"));
        var (_, o) = FindOverlay(tl, id, timelineId);
        if (!AutomationJson.TryGetNonNull(el, "patch", out var patch) || patch.ValueKind != JsonValueKind.Object)
            throw new OperationException("patch is required and must be an object.");
        AutomationJson.RejectUnknown(patch,
            "mediaId", "in", "start", "length", "lane", "x", "y", "width", "height",
            "boxColor", "blurStrength", "opacity", "fadeIn", "fadeOut", "mode", "mask",
            "keyColor", "keyTolerance", "maskMediaId", "label", "customCode");
        if (!patch.EnumerateObject().Any())
            throw new OperationException("patch must contain at least one field.");
        AutomationJson.EnsureNonNullWhenPresent(patch,
            "mediaId", "in", "start", "length", "lane", "x", "y", "boxColor", "blurStrength",
            "opacity", "fadeIn", "fadeOut", "mode", "mask", "keyColor", "keyTolerance");

        var outcome = Outcome(index, opName, alias, timelineId);
        MediaItem? newMedia = null;
        if (patch.TryGetProperty("mediaId", out var mediaEl))
        {
            if (o.Kind != OverlayKind.Media)
                throw new OperationException("mediaId can only be changed on media overlays.");
            string raw = ResolveId(AutomationJson.RequireString(patch, "mediaId"));
            if (raw.Length == 0) throw new OperationException("mediaId must not be empty.");
            newMedia = RequireMedia(raw, picture: true);
        }
        int? newIn = null;
        if (patch.TryGetProperty("in", out var inEl))
        {
            if (inEl.ValueKind != JsonValueKind.Number || !inEl.TryGetInt32(out int v) || v < 0)
                throw new OperationException("in must be an integer >= 0.");
            if (o.Kind != OverlayKind.Media)
                throw new OperationException("in is only supported for media overlays with source frames.");
            var effective = newMedia ?? _ctx.Project.FindMedia(o.MediaId);
            if (effective == null || effective.Kind == MediaKind.Image)
                throw new OperationException("in is only supported for video overlays with source frames.");
            newIn = v;
        }
        int? newStart = patch.TryGetProperty("start", out _) ? RequiredIntFromPatch(patch, "start", min: 0) : null;
        int? newLength = patch.TryGetProperty("length", out _) ? RequiredIntFromPatch(patch, "length", min: 1) : null;
        int? newLane = patch.TryGetProperty("lane", out _) ? RequiredIntFromPatch(patch, "lane", min: 0) : null;
        int? newX = patch.TryGetProperty("x", out _) ? RequiredIntFromPatch(patch, "x") : null;
        int? newY = patch.TryGetProperty("y", out _) ? RequiredIntFromPatch(patch, "y") : null;
        bool hasWidth = patch.TryGetProperty("width", out _);
        int? newWidth = hasWidth ? NullablePositiveInt(patch, "width") : null;
        bool hasHeight = patch.TryGetProperty("height", out _);
        int? newHeight = hasHeight ? NullablePositiveInt(patch, "height") : null;
        int? newBoxColor = null;
        if (patch.TryGetProperty("boxColor", out var boxEl))
        {
            if (o.Kind != OverlayKind.Box)
                throw new OperationException("boxColor is only supported on box overlays.");
            newBoxColor = AutomationJson.ParseColorValue(boxEl, "boxColor");
        }
        int? newBlurStrength = null;
        if (patch.TryGetProperty("blurStrength", out var blurEl))
        {
            if (o.Kind != OverlayKind.Blur)
                throw new OperationException("blurStrength is only supported on blur overlays.");
            if (blurEl.ValueKind != JsonValueKind.Number || !blurEl.TryGetInt32(out int v) || v is < 2 or > 100)
                throw new OperationException("blurStrength must be an integer between 2 and 100.");
            newBlurStrength = v;
        }
        double? newOpacity = patch.TryGetProperty("opacity", out var opacityEl) ? ReadUnitNumber(opacityEl, "opacity") : null;
        int? newFadeIn = patch.TryGetProperty("fadeIn", out _) ? RequiredIntFromPatch(patch, "fadeIn", min: 0) : null;
        int? newFadeOut = patch.TryGetProperty("fadeOut", out _) ? RequiredIntFromPatch(patch, "fadeOut", min: 0) : null;
        OverlayMode? newMode = patch.TryGetProperty("mode", out var modeEl)
            ? AutomationJson.ReadEnumElement<OverlayMode>(modeEl, "mode") : null;
        OverlayMask? newMask = patch.TryGetProperty("mask", out var maskEl)
            ? AutomationJson.ReadEnumElement<OverlayMask>(maskEl, "mask") : null;
        int? newKeyColor = null;
        if (patch.TryGetProperty("keyColor", out var keyEl))
            newKeyColor = AutomationJson.ParseColorValue(keyEl, "keyColor");
        int? newKeyTolerance = patch.TryGetProperty("keyTolerance", out _)
            ? RequiredIntFromPatch(patch, "keyTolerance", min: 0, max: 255) : null;
        bool hasMaskMedia = patch.TryGetProperty("maskMediaId", out var mmv);
        string? newMaskMediaId = o.MaskMediaId;
        if (hasMaskMedia)
        {
            if (mmv.ValueKind == JsonValueKind.Null) newMaskMediaId = null;
            else if (mmv.ValueKind == JsonValueKind.String)
            {
                string raw = ResolveId(mmv.GetString()!);
                if (raw.Length == 0) throw new OperationException("maskMediaId must not be empty (use null to clear).");
                newMaskMediaId = raw;
                RequireMedia(raw, picture: true);
            }
            else throw new OperationException("maskMediaId must be a string or null.");
        }
        string? newLabel = patch.TryGetProperty("label", out _) ? OptionalLabel(patch, "label") : null;
        bool hasCustomCode = patch.TryGetProperty("customCode", out var customCodeElement);
        string? newCustomCode = null;
        if (hasCustomCode)
        {
            if (customCodeElement.ValueKind == JsonValueKind.Null) newCustomCode = "";
            else if (customCodeElement.ValueKind == JsonValueKind.String) newCustomCode = customCodeElement.GetString()!;
            else throw new OperationException("customCode must be a string or null.");
        }

        if (newMedia != null)
        {
            o.MediaId = newMedia.Id;
            if (Edits.OverlayHasSource(_ctx.Project, o)) Edits.SetOverlayIn(_ctx.Project, o, o.In);
            outcome.ChangedFields.Add("mediaId");
        }
        if (newIn is int inValue)
        {
            Edits.SetOverlayIn(_ctx.Project, o, inValue);
            outcome.ChangedFields.Add("in");
        }
        if (newStart is int start) { o.Start = start; outcome.ChangedFields.Add("start"); }
        if (newLength is int length) { o.Length = Math.Min(length, Edits.OverlayMaxLength(_ctx.Project, o)); outcome.ChangedFields.Add("length"); }
        if (newLane is int lane) { o.Lane = lane; outcome.ChangedFields.Add("lane"); }
        if (newX is int x) { o.X = x; outcome.ChangedFields.Add("x"); }
        if (newY is int y) { o.Y = y; outcome.ChangedFields.Add("y"); }
        if (hasWidth) { o.Width = newWidth; outcome.ChangedFields.Add("width"); }
        if (hasHeight) { o.Height = newHeight; outcome.ChangedFields.Add("height"); }
        if (newBoxColor is int bc) { o.BoxColor = bc; outcome.ChangedFields.Add("boxColor"); }
        if (newBlurStrength is int bs) { o.BlurStrength = bs; outcome.ChangedFields.Add("blurStrength"); }
        if (newOpacity is double op) { o.Opacity = op; outcome.ChangedFields.Add("opacity"); }
        if (newFadeIn is int fi) { o.FadeIn = fi; outcome.ChangedFields.Add("fadeIn"); }
        if (newFadeOut is int fo) { o.FadeOut = fo; outcome.ChangedFields.Add("fadeOut"); }
        if (newMode is OverlayMode mode) { o.Mode = mode; outcome.ChangedFields.Add("mode"); }
        if (newMask is OverlayMask mask) { o.Mask = mask; outcome.ChangedFields.Add("mask"); }
        if (newKeyColor is int kc) { o.KeyColor = kc; outcome.ChangedFields.Add("keyColor"); }
        if (newKeyTolerance is int kt) { o.KeyTolerance = kt; outcome.ChangedFields.Add("keyTolerance"); }
        if (hasMaskMedia) { o.MaskMediaId = newMaskMediaId; outcome.ChangedFields.Add("maskMediaId"); }
        if (patch.TryGetProperty("label", out _)) { o.Label = newLabel; outcome.ChangedFields.Add("label"); }
        if (hasCustomCode) { o.CustomCode = newCustomCode!; outcome.ChangedFields.Add("customCode"); }
        if (o.Mask == OverlayMask.MaskClip && _ctx.Project.FindMedia(o.MaskMediaId ?? "") == null)
            o.MaskMediaId = _ctx.Project.FindMedia(o.MediaId)?.Id
                ?? _ctx.Project.Media.FirstOrDefault(m => m.Kind != MediaKind.Audio)?.Id;
        outcome.OverlayId = o.Id;
        outcome.ChangedIds.Add(o.Id);
        return outcome;
    }

    private OperationOutcome OverlayDelete(int index, string opName, string? alias, JsonElement el)
    {
        Allowed(el, "overlayId");
        var (tl, timelineId) = ResolveTimeline(el);
        string id = ResolveId(RequiredId(el, "overlayId"));
        var (overlayIndex, _) = FindOverlay(tl, id, timelineId);
        tl.Overlays.RemoveAt(overlayIndex);
        var outcome = Outcome(index, opName, alias, timelineId);
        outcome.OverlayId = id;
        outcome.DeletedIds.Add(id);
        return outcome;
    }

    private static int? NullablePositiveInt(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null) return null;
        if (v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out int n) || n <= 0)
            throw new OperationException($"{name} must be a positive integer or null.");
        return n;
    }

    // ---- Text --------------------------------------------------------------------------

    private OperationOutcome TextAdd(int index, string opName, string? alias, JsonElement el)
    {
        Allowed(el, "start", "length", "text", "lane", "font", "size", "color", "haloColor",
            "bold", "italic", "align", "opacity", "x", "y", "fadeIn", "fadeOut", "customCode");
        AutomationJson.EnsureNonNullWhenPresent(el, "start", "length", "text", "lane", "font", "size",
            "color", "bold", "italic", "align", "opacity", "fadeIn", "fadeOut");
        EnsureFormatDecided("Adding text");
        var (tl, timelineId) = ResolveTimeline(el);
        int start = AutomationJson.RequireInt(el, "start", min: 0);
        int length = AutomationJson.OptionalInt(el, "length", _ctx.Project.Settings.DefaultImageFrames, min: 1);
        string text = AutomationJson.NormalizeNewlines(AutomationJson.RequireString(el, "text"));
        int? lane = AutomationJson.OptionalIntOrNull(el, "lane", min: 0);
        string font = OptionalNonEmptyString(el, "font", "Arial");
        double size = AutomationJson.OptionalNumber(el, "size", 72, min: double.Epsilon);
        int color = AutomationJson.OptionalColor(el, "color", out _) ?? 0xFFFFFF;
        int? halo = AutomationJson.OptionalColor(el, "haloColor", out bool hasHalo);
        bool bold = AutomationJson.OptionalBool(el, "bold", true);
        bool italic = AutomationJson.OptionalBool(el, "italic", false);
        int align = AutomationJson.OptionalInt(el, "align", 2, min: 1, max: 9);
        double opacity = AutomationJson.OptionalNumber(el, "opacity", 1.0, min: 0, max: 1);
        double? x = AutomationJson.OptionalNumberOrNull(el, "x");
        double? y = AutomationJson.OptionalNumberOrNull(el, "y");
        int fadeIn = AutomationJson.OptionalInt(el, "fadeIn", 0, min: 0);
        int fadeOut = AutomationJson.OptionalInt(el, "fadeOut", 0, min: 0);
        string? customCode = AutomationJson.NullableString(el, "customCode", out _);

        var t = Edits.AddText(_ctx.Project, start, length, text, tl);
        if (lane is int laneValue) t.Lane = laneValue;
        t.Font = font;
        t.Size = size;
        t.Color = color;
        if (hasHalo) t.HaloColor = halo;
        t.Bold = bold;
        t.Italic = italic;
        t.Align = align;
        t.Opacity = opacity;
        t.X = x;
        t.Y = y;
        t.FadeIn = fadeIn;
        t.FadeOut = fadeOut;
        t.CustomCode = customCode ?? "";
        var outcome = Outcome(index, opName, alias, timelineId);
        outcome.TextId = t.Id;
        outcome.CreatedIds.Add(t.Id);
        return outcome;
    }

    private OperationOutcome TextUpdate(int index, string opName, string? alias, JsonElement el)
    {
        Allowed(el, "textId", "patch");
        var (tl, timelineId) = ResolveTimeline(el);
        string id = ResolveId(RequiredId(el, "textId"));
        var (_, t) = FindText(tl, id, timelineId);
        if (!AutomationJson.TryGetNonNull(el, "patch", out var patch) || patch.ValueKind != JsonValueKind.Object)
            throw new OperationException("patch is required and must be an object.");
        AutomationJson.RejectUnknown(patch,
            "start", "length", "text", "lane", "font", "size", "color", "haloColor",
            "bold", "italic", "align", "opacity", "x", "y", "fadeIn", "fadeOut", "customCode");
        if (!patch.EnumerateObject().Any())
            throw new OperationException("patch must contain at least one field.");
        AutomationJson.EnsureNonNullWhenPresent(patch,
            "start", "length", "text", "lane", "font", "size", "color", "bold", "italic",
            "align", "opacity", "fadeIn", "fadeOut");

        var outcome = Outcome(index, opName, alias, timelineId);
        int? newStart = patch.TryGetProperty("start", out _) ? RequiredIntFromPatch(patch, "start", min: 0) : null;
        int? newLength = patch.TryGetProperty("length", out _) ? RequiredIntFromPatch(patch, "length", min: 1) : null;
        string? newText = null;
        if (patch.TryGetProperty("text", out var textEl))
            newText = AutomationJson.NormalizeNewlines(AutomationJson.RequireString(patch, "text"));
        int? newLane = patch.TryGetProperty("lane", out _) ? RequiredIntFromPatch(patch, "lane", min: 0) : null;
        string? newFont = null;
        if (patch.TryGetProperty("font", out var fontEl))
            newFont = OptionalNonEmptyString(patch, "font", t.Font);
        double? newSize = null;
        if (patch.TryGetProperty("size", out var sizeEl))
        {
            if (sizeEl.ValueKind != JsonValueKind.Number || !sizeEl.TryGetDouble(out double v) || !double.IsFinite(v) || v <= 0)
                throw new OperationException("size must be a number > 0.");
            newSize = v;
        }
        int? newColor = patch.TryGetProperty("color", out var colorEl) ? AutomationJson.ParseColorValue(colorEl, "color") : null;
        bool hasHalo = patch.TryGetProperty("haloColor", out var haloEl);
        int? newHalo = hasHalo && haloEl.ValueKind != JsonValueKind.Null ? AutomationJson.ParseColorValue(haloEl, "haloColor") : null;
        bool? newBold = patch.TryGetProperty("bold", out var boldEl) ? ReadPatchBool(boldEl, "bold") : null;
        bool? newItalic = patch.TryGetProperty("italic", out var italicEl) ? ReadPatchBool(italicEl, "italic") : null;
        int? newAlign = patch.TryGetProperty("align", out _) ? RequiredIntFromPatch(patch, "align", min: 1, max: 9) : null;
        double? newOpacity = patch.TryGetProperty("opacity", out var opacityEl) ? ReadUnitNumber(opacityEl, "opacity") : null;
        bool hasX = patch.TryGetProperty("x", out var xEl);
        double? newX = hasX && xEl.ValueKind != JsonValueKind.Null ? ReadFiniteNumber(xEl, "x") : null;
        bool hasY = patch.TryGetProperty("y", out var yEl);
        double? newY = hasY && yEl.ValueKind != JsonValueKind.Null ? ReadFiniteNumber(yEl, "y") : null;
        int? newFadeIn = patch.TryGetProperty("fadeIn", out _) ? RequiredIntFromPatch(patch, "fadeIn", min: 0) : null;
        int? newFadeOut = patch.TryGetProperty("fadeOut", out _) ? RequiredIntFromPatch(patch, "fadeOut", min: 0) : null;
        bool hasCustomCode = patch.TryGetProperty("customCode", out var customCodeElement);
        string? newCustomCode = null;
        if (hasCustomCode)
        {
            if (customCodeElement.ValueKind == JsonValueKind.Null) newCustomCode = "";
            else if (customCodeElement.ValueKind == JsonValueKind.String) newCustomCode = customCodeElement.GetString()!;
            else throw new OperationException("customCode must be a string or null.");
        }

        if (newStart is int start) { t.Start = start; outcome.ChangedFields.Add("start"); }
        if (newLength is int length) { t.Length = length; outcome.ChangedFields.Add("length"); }
        if (newText != null) { t.Text = newText; outcome.ChangedFields.Add("text"); }
        if (newLane is int lane) { t.Lane = lane; outcome.ChangedFields.Add("lane"); }
        if (newFont != null) { t.Font = newFont; outcome.ChangedFields.Add("font"); }
        if (newSize is double size) { t.Size = size; outcome.ChangedFields.Add("size"); }
        if (newColor is int color) { t.Color = color; outcome.ChangedFields.Add("color"); }
        if (hasHalo) { t.HaloColor = newHalo; outcome.ChangedFields.Add("haloColor"); }
        if (newBold is bool bold) { t.Bold = bold; outcome.ChangedFields.Add("bold"); }
        if (newItalic is bool italic) { t.Italic = italic; outcome.ChangedFields.Add("italic"); }
        if (newAlign is int align) { t.Align = align; outcome.ChangedFields.Add("align"); }
        if (newOpacity is double opacity) { t.Opacity = opacity; outcome.ChangedFields.Add("opacity"); }
        if (hasX) { t.X = newX; outcome.ChangedFields.Add("x"); }
        if (hasY) { t.Y = newY; outcome.ChangedFields.Add("y"); }
        if (newFadeIn is int fi) { t.FadeIn = fi; outcome.ChangedFields.Add("fadeIn"); }
        if (newFadeOut is int fo) { t.FadeOut = fo; outcome.ChangedFields.Add("fadeOut"); }
        if (hasCustomCode) { t.CustomCode = newCustomCode!; outcome.ChangedFields.Add("customCode"); }
        outcome.TextId = t.Id;
        outcome.ChangedIds.Add(t.Id);
        return outcome;
    }

    private OperationOutcome TextDelete(int index, string opName, string? alias, JsonElement el)
    {
        Allowed(el, "textId");
        var (tl, timelineId) = ResolveTimeline(el);
        string id = ResolveId(RequiredId(el, "textId"));
        var (textIndex, _) = FindText(tl, id, timelineId);
        tl.Texts.RemoveAt(textIndex);
        var outcome = Outcome(index, opName, alias, timelineId);
        outcome.TextId = id;
        outcome.DeletedIds.Add(id);
        return outcome;
    }

    // ---- Audio -------------------------------------------------------------------------

    private OperationOutcome AudioAdd(int index, string opName, string? alias, JsonElement el)
    {
        Allowed(el, "mediaId", "start", "in", "length", "lane", "volume", "mainVolume",
            "fadeIn", "fadeOut", "label", "customCode");
        AutomationJson.EnsureNonNullWhenPresent(el, "start", "in", "length", "lane", "volume", "mainVolume",
            "fadeIn", "fadeOut");
        EnsureFormatDecided("Adding an audio clip");
        var (tl, timelineId) = ResolveTimeline(el);
        string mediaId = ResolveId(RequiredId(el, "mediaId"));
        var media = RequireMedia(mediaId, picture: false);
        if (!media.CanProvideAudio)
            throw new OperationException($"Media '{mediaId}' has no audio.");
        int start = AutomationJson.RequireInt(el, "start", min: 0);
        int inFrame = AutomationJson.OptionalInt(el, "in", 0, min: 0);
        int total = media.FramesAt(_ctx.Project.Settings.Fps) ?? _ctx.Project.Settings.DefaultImageFrames;
        if (inFrame > Math.Max(0, total - 1))
            throw new OperationException($"in {inFrame} is out of range for media '{mediaId}' (0..{Math.Max(0, total - 1)}).");
        int available = Math.Max(1, total - inFrame);
        int? requestedLength = AutomationJson.OptionalIntOrNull(el, "length", min: 1);
        int length = Math.Min(requestedLength ?? available, available);
        int? lane = AutomationJson.OptionalIntOrNull(el, "lane", min: 0);
        double volume = AutomationJson.OptionalNumber(el, "volume", 1.0, min: 0);
        double mainVolume = AutomationJson.OptionalNumber(el, "mainVolume", 1.0, min: 0);
        int fadeIn = AutomationJson.OptionalInt(el, "fadeIn", 0, min: 0);
        int fadeOut = AutomationJson.OptionalInt(el, "fadeOut", 0, min: 0);
        string? label = OptionalLabel(el, "label");
        string? customCode = AutomationJson.NullableString(el, "customCode", out _);

        var a = Edits.AddAudio(_ctx.Project, media, start, length, lane, tl);
        a.In = inFrame;
        a.Out = inFrame + length - 1;
        a.Volume = volume;
        a.MainVolume = mainVolume;
        a.FadeIn = fadeIn;
        a.FadeOut = fadeOut;
        a.Label = label;
        a.CustomCode = customCode ?? "";
        var outcome = Outcome(index, opName, alias, timelineId);
        outcome.AudioId = a.Id;
        outcome.CreatedIds.Add(a.Id);
        return outcome;
    }

    private OperationOutcome AudioUpdate(int index, string opName, string? alias, JsonElement el)
    {
        Allowed(el, "audioId", "patch");
        var (tl, timelineId) = ResolveTimeline(el);
        string id = ResolveId(RequiredId(el, "audioId"));
        var (_, a) = FindAudio(tl, id, timelineId);
        if (!AutomationJson.TryGetNonNull(el, "patch", out var patch) || patch.ValueKind != JsonValueKind.Object)
            throw new OperationException("patch is required and must be an object.");
        AutomationJson.RejectUnknown(patch,
            "start", "in", "length", "lane", "volume", "mainVolume", "fadeIn", "fadeOut", "label", "customCode");
        if (!patch.EnumerateObject().Any())
            throw new OperationException("patch must contain at least one field.");
        AutomationJson.EnsureNonNullWhenPresent(patch,
            "start", "in", "length", "lane", "volume", "mainVolume", "fadeIn", "fadeOut");

        var outcome = Outcome(index, opName, alias, timelineId);
        int? newStart = patch.TryGetProperty("start", out _) ? RequiredIntFromPatch(patch, "start", min: 0) : null;
        int? newIn = patch.TryGetProperty("in", out _) ? RequiredIntFromPatch(patch, "in", min: 0) : null;
        int? newLength = patch.TryGetProperty("length", out _) ? RequiredIntFromPatch(patch, "length", min: 1) : null;
        int? newLane = patch.TryGetProperty("lane", out _) ? RequiredIntFromPatch(patch, "lane", min: 0) : null;
        double? newVolume = patch.TryGetProperty("volume", out var volumeEl) ? ReadNonNegativeNumber(volumeEl, "volume") : null;
        double? newMainVolume = patch.TryGetProperty("mainVolume", out var mainEl) ? ReadNonNegativeNumber(mainEl, "mainVolume") : null;
        int? newFadeIn = patch.TryGetProperty("fadeIn", out _) ? RequiredIntFromPatch(patch, "fadeIn", min: 0) : null;
        int? newFadeOut = patch.TryGetProperty("fadeOut", out _) ? RequiredIntFromPatch(patch, "fadeOut", min: 0) : null;
        string? newLabel = patch.TryGetProperty("label", out _) ? OptionalLabel(patch, "label") : null;
        bool hasCustomCode = patch.TryGetProperty("customCode", out var customCodeElement);
        string? newCustomCode = null;
        if (hasCustomCode)
        {
            if (customCodeElement.ValueKind == JsonValueKind.Null) newCustomCode = "";
            else if (customCodeElement.ValueKind == JsonValueKind.String) newCustomCode = customCodeElement.GetString()!;
            else throw new OperationException("customCode must be a string or null.");
        }

        if (newStart is int start) { a.Start = start; outcome.ChangedFields.Add("start"); }
        if (newIn is int inValue) { Edits.SetAudioIn(_ctx.Project, a, inValue); outcome.ChangedFields.Add("in"); }
        if (newLength is int length) { Edits.SetAudioLength(_ctx.Project, a, length); outcome.ChangedFields.Add("length"); }
        if (newLane is int lane) { a.Lane = lane; outcome.ChangedFields.Add("lane"); }
        if (newVolume is double volume) { a.Volume = volume; outcome.ChangedFields.Add("volume"); }
        if (newMainVolume is double mainVolume) { a.MainVolume = mainVolume; outcome.ChangedFields.Add("mainVolume"); }
        if (newFadeIn is int fi) { a.FadeIn = fi; outcome.ChangedFields.Add("fadeIn"); }
        if (newFadeOut is int fo) { a.FadeOut = fo; outcome.ChangedFields.Add("fadeOut"); }
        if (patch.TryGetProperty("label", out _)) { a.Label = newLabel; outcome.ChangedFields.Add("label"); }
        if (hasCustomCode) { a.CustomCode = newCustomCode!; outcome.ChangedFields.Add("customCode"); }
        outcome.AudioId = a.Id;
        outcome.ChangedIds.Add(a.Id);
        return outcome;
    }

    private OperationOutcome AudioDelete(int index, string opName, string? alias, JsonElement el)
    {
        Allowed(el, "audioId");
        var (tl, timelineId) = ResolveTimeline(el);
        string id = ResolveId(RequiredId(el, "audioId"));
        var (audioIndex, _) = FindAudio(tl, id, timelineId);
        tl.Audio.RemoveAt(audioIndex);
        var outcome = Outcome(index, opName, alias, timelineId);
        outcome.AudioId = id;
        outcome.DeletedIds.Add(id);
        return outcome;
    }

    // ---- Motion ------------------------------------------------------------------------

    private (IPositionMotion Item, bool IsText, string Id, string TimelineId) ResolveMotionItem(JsonElement el)
    {
        var kind = AutomationJson.ParseEnum<MotionItemKind>(el, "itemKind");
        var (tl, timelineId) = ResolveTimeline(el);
        string id = ResolveId(RequiredId(el, "itemId"));
        if (kind == MotionItemKind.Overlay)
        {
            var (_, o) = FindOverlay(tl, id, timelineId);
            return (o, false, id, timelineId);
        }
        var (_, t) = FindText(tl, id, timelineId);
        return (t, true, id, timelineId);
    }

    private static OperationOutcome MotionOutcome(int index, string opName, string? alias,
        (IPositionMotion Item, bool IsText, string Id, string TimelineId) target)
    {
        var outcome = Outcome(index, opName, alias, target.TimelineId);
        if (target.IsText) outcome.TextId = target.Id;
        else outcome.OverlayId = target.Id;
        return outcome;
    }

    private static int RequireMotionFrame(IPositionMotion item, int timelineFrame)
    {
        int local = timelineFrame - item.Start;
        if (local < 0 || local >= item.Length)
            throw new OperationException(
                $"frame {timelineFrame} is outside the item range {item.Start}..{item.Start + item.Length - 1}.");
        return local;
    }

    private static KeyframeEasing? OptionalMotionEasing(JsonElement el, string name)
    {
        if (!el.TryGetProperty(name, out var value)) return null;
        if (value.ValueKind != JsonValueKind.String)
            throw new OperationException($"{name} must be a string.");
        return AutomationJson.ParseEnumValue<KeyframeEasing>(value.GetString()!, name);
    }

    private OperationOutcome MotionEnable(int index, string opName, string? alias, JsonElement el)
    {
        Allowed(el, "itemKind", "itemId");
        var target = ResolveMotionItem(el);
        var outcome = MotionOutcome(index, opName, alias, target);
        if (!target.Item.IsAnimated)
        {
            if (target.Item is TextItem text)
                Edits.EnableAnimation(text, _ctx.Project.Settings.Width, _ctx.Project.Settings.Height);
            else
                Edits.EnableAnimation(target.Item);
            outcome.ChangedIds.Add(target.Id);
            outcome.ChangedFields.Add("keyframes");
        }
        return outcome;
    }

    private OperationOutcome MotionRemove(int index, string opName, string? alias, JsonElement el)
    {
        Allowed(el, "itemKind", "itemId", "atFrame");
        int? atFrame = el.TryGetProperty("atFrame", out _)
            ? AutomationJson.OptionalIntOrNull(el, "atFrame", min: 0) : null;
        var target = ResolveMotionItem(el);
        var outcome = MotionOutcome(index, opName, alias, target);
        if (target.Item.IsAnimated)
        {
            bool removed = atFrame is int frame
                ? Edits.RemoveAnimation(target.Item,
                    Math.Clamp(frame - target.Item.Start, 0, Math.Max(0, target.Item.Length - 1)))
                : Edits.RemoveAnimation(target.Item);
            if (removed)
            {
                outcome.ChangedIds.Add(target.Id);
                outcome.ChangedFields.Add("keyframes");
            }
        }
        return outcome;
    }

    private OperationOutcome MotionSetPosition(int index, string opName, string? alias, JsonElement el)
    {
        Allowed(el, "itemKind", "itemId", "frame", "x", "y", "easing");
        int frame = AutomationJson.RequireInt(el, "frame", min: 0);
        int x = AutomationJson.RequireInt(el, "x");
        int y = AutomationJson.RequireInt(el, "y");
        KeyframeEasing? easing = OptionalMotionEasing(el, "easing");
        var target = ResolveMotionItem(el);
        var outcome = MotionOutcome(index, opName, alias, target);
        bool changed = false;
        if (!target.Item.IsAnimated)
        {
            if (easing != null)
                throw new OperationException("easing is only valid for animated items; enable animation first.", "invalidParams");
            if (Edits.SetOverlayPosition(target.Item, frame - target.Item.Start, x, y))
            {
                changed = true;
                outcome.ChangedFields.Add("x");
                outcome.ChangedFields.Add("y");
            }
        }
        else
        {
            int local = RequireMotionFrame(target.Item, frame);
            if (Edits.SetOverlayPosition(target.Item, local, x, y))
            {
                changed = true;
                outcome.ChangedFields.Add("x");
                outcome.ChangedFields.Add("y");
            }
            if (easing is KeyframeEasing e && Edits.SetKeyframeEasing(target.Item, local, e))
            {
                changed = true;
                outcome.ChangedFields.Add("easing");
            }
        }
        if (changed) outcome.ChangedIds.Add(target.Id);
        return outcome;
    }

    private OperationOutcome MotionSetKeyframes(int index, string opName, string? alias, JsonElement el)
    {
        Allowed(el, "itemKind", "itemId", "keyframes");
        if (!el.TryGetProperty("keyframes", out var framesElement) || framesElement.ValueKind != JsonValueKind.Array)
            throw new OperationException("keyframes is required and must be an array.");
        var target = ResolveMotionItem(el);
        var byFrame = new SortedDictionary<int, OverlayKeyframe>();
        int pos = 0;
        foreach (var entry in framesElement.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object)
                throw new OperationException($"keyframes[{pos}] must be an object.");
            AutomationJson.RejectUnknown(entry, "frame", "x", "y", "easing");
            int frame = AutomationJson.RequireInt(entry, "frame", min: 0);
            int x = AutomationJson.RequireInt(entry, "x");
            int y = AutomationJson.RequireInt(entry, "y");
            KeyframeEasing easing = KeyframeEasing.Linear;
            if (entry.TryGetProperty("easing", out var easingElement))
            {
                if (easingElement.ValueKind != JsonValueKind.String)
                    throw new OperationException($"keyframes[{pos}].easing must be a string.");
                easing = AutomationJson.ParseEnumValue<KeyframeEasing>(easingElement.GetString()!, $"keyframes[{pos}].easing");
            }
            int local = frame - target.Item.Start;
            if (local < 0 || local >= target.Item.Length)
                throw new OperationException(
                    $"keyframes[{pos}].frame {frame} is outside the item range {target.Item.Start}..{target.Item.Start + target.Item.Length - 1}.");
            byFrame[local] = new OverlayKeyframe { Frame = local, X = x, Y = y, Easing = easing };
            pos++;
        }
        var outcome = MotionOutcome(index, opName, alias, target);
        if (byFrame.Count == 0)
        {
            if (target.Item.IsAnimated)
            {
                target.Item.Keyframes.Clear();
                outcome.ChangedIds.Add(target.Id);
                outcome.ChangedFields.Add("keyframes");
            }
        }
        else
        {
            if (!target.Item.IsAnimated)
            {
                if (target.Item is TextItem text)
                    Edits.EnableAnimation(text, _ctx.Project.Settings.Width, _ctx.Project.Settings.Height);
                else
                    Edits.EnableAnimation(target.Item);
            }
            target.Item.Keyframes = byFrame.Values.ToList();
            outcome.ChangedIds.Add(target.Id);
            outcome.ChangedFields.Add("keyframes");
        }
        return outcome;
    }

    private OperationOutcome MotionAddKeyframe(int index, string opName, string? alias, JsonElement el)
    {
        Allowed(el, "itemKind", "itemId", "frame");
        int frame = AutomationJson.RequireInt(el, "frame", min: 0);
        var target = ResolveMotionItem(el);
        if (!target.Item.IsAnimated)
            throw new OperationException("Item is not animated; call motion.enable or motion.set_keyframes first.", "invalidState");
        int local = RequireMotionFrame(target.Item, frame);
        if (Edits.KeyframeAt(target.Item, local) != null)
            throw new OperationException($"A keyframe already exists at frame {frame}.", "invalidState");
        if (!Edits.AddKeyframe(target.Item, local))
            throw new OperationException($"Could not add a keyframe at frame {frame}.", "invalidState");
        var outcome = MotionOutcome(index, opName, alias, target);
        outcome.ChangedIds.Add(target.Id);
        outcome.ChangedFields.Add("keyframes");
        return outcome;
    }

    private OperationOutcome MotionDeleteKeyframe(int index, string opName, string? alias, JsonElement el)
    {
        Allowed(el, "itemKind", "itemId", "frame");
        int frame = AutomationJson.RequireInt(el, "frame", min: 0);
        var target = ResolveMotionItem(el);
        if (!target.Item.IsAnimated)
            throw new OperationException("Item is not animated.", "invalidState");
        int local = RequireMotionFrame(target.Item, frame);
        if (Edits.KeyframeAt(target.Item, local) == null)
            throw new OperationException($"No keyframe exists at frame {frame}.", "invalidState");
        if (!Edits.DeleteKeyframe(target.Item, local))
            throw new OperationException($"Could not delete the keyframe at frame {frame}.", "invalidState");
        var outcome = MotionOutcome(index, opName, alias, target);
        outcome.ChangedIds.Add(target.Id);
        outcome.ChangedFields.Add("keyframes");
        return outcome;
    }

    private OperationOutcome MotionSetEasing(int index, string opName, string? alias, JsonElement el)
    {
        Allowed(el, "itemKind", "itemId", "frame", "easing");
        int frame = AutomationJson.RequireInt(el, "frame", min: 0);
        var easing = AutomationJson.ParseEnum<KeyframeEasing>(el, "easing");
        var target = ResolveMotionItem(el);
        if (!target.Item.IsAnimated)
            throw new OperationException("Item is not animated.", "invalidState");
        int local = RequireMotionFrame(target.Item, frame);
        if (Edits.SegmentKeyframe(target.Item, local) == null)
            throw new OperationException($"No keyframe exists at or before frame {frame} to take an easing.", "invalidState");
        var outcome = MotionOutcome(index, opName, alias, target);
        if (Edits.SetKeyframeEasing(target.Item, local, easing))
        {
            outcome.ChangedIds.Add(target.Id);
            outcome.ChangedFields.Add("easing");
        }
        return outcome;
    }

    private static bool ReadPatchBool(JsonElement value, string name)
    {
        if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new OperationException($"{name} must be a boolean.");
        return value.GetBoolean();
    }

    private static double ReadUnitNumber(JsonElement value, string name)
    {
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out double d) ||
            !double.IsFinite(d) || d is < 0 or > 1)
            throw new OperationException($"{name} must be a number between 0 and 1.");
        return d;
    }

    private static double ReadNonNegativeNumber(JsonElement value, string name)
    {
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out double d) ||
            !double.IsFinite(d) || d < 0)
            throw new OperationException($"{name} must be a finite number >= 0.");
        return d;
    }

    private static string OptionalNonEmptyString(JsonElement obj, string name, string fallback)
    {
        if (!obj.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null) return fallback;
        if (v.ValueKind != JsonValueKind.String) throw new OperationException($"{name} must be a string.");
        string value = v.GetString()!.Trim();
        if (value.Length == 0) throw new OperationException($"{name} must not be empty.");
        return value;
    }

    private static int RequiredIntFromPatch(JsonElement patch, string name, int? min = null, int? max = null)
    {
        if (!patch.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null)
            throw new OperationException($"{name} cannot be null.");
        return AutomationJson.OptionalInt(patch, name, 0, min, max);
    }

    private static double ReadFiniteNumber(JsonElement v, string name)
    {
        if (v.ValueKind != JsonValueKind.Number || !v.TryGetDouble(out double d) || !double.IsFinite(d))
            throw new OperationException($"{name} must be a finite number.");
        return d;
    }
}

/// <summary>Applies a validated ProjectSettings patch.</summary>
internal static class AutomationSettings
{
    public static void Validate(ProjectSettings s)
    {
        if (s.Width is < 16 or > 16384 || s.Height is < 16 or > 16384)
            throw new OperationException("width and height must be between 16 and 16384.");
        int mod = s.PixelType == PixelType.RGB32 ? 1 : 2;
        if (s.Width % mod != 0 || s.Height % mod != 0)
            throw new OperationException($"{s.PixelType} needs an even width and height.");
        if (s.AudioRate is < 1 or > 384000)
            throw new OperationException("audioRate must be between 1 and 384000.");
        if (s.AudioChannels is < 1 or > 8)
            throw new OperationException("audioChannels must be between 1 and 8.");
        if (string.IsNullOrWhiteSpace(s.Resizer))
            throw new OperationException("resizer must not be empty.");
        if (s.DefaultImageFrames < 1)
            throw new OperationException("defaultImageFrames must be >= 1.");
    }

    public static ProjectSettings Apply(ProjectSettings baseline, JsonElement patch, List<string> changedFields)
    {
        AutomationJson.RejectUnknown(patch,
            "width", "height", "fps", "pixelType", "previewInYv24", "sourceLoader",
            "audioRate", "audioChannels", "fit", "borderColor", "resizer", "defaultImageFrames");
        if (!patch.EnumerateObject().Any())
            throw new OperationException("patch must contain at least one field.");
        var s = baseline.Clone();
        foreach (var property in patch.EnumerateObject())
        {
            switch (property.Name)
            {
                case "width":
                    s.Width = RequirePatchInt(patch, "width");
                    break;
                case "height":
                    s.Height = RequirePatchInt(patch, "height");
                    break;
                case "fps":
                    s.Fps = AutomationJson.ParseFps(patch, "fps");
                    break;
                case "pixelType":
                    s.PixelType = RequireEnum<PixelType>(patch, "pixelType");
                    break;
                case "previewInYv24":
                    s.PreviewInYv24 = RequirePatchBool(patch, "previewInYv24");
                    break;
                case "sourceLoader":
                    s.SourceLoader = RequireEnum<SourceLoader>(patch, "sourceLoader");
                    break;
                case "audioRate":
                    s.AudioRate = RequirePatchInt(patch, "audioRate");
                    break;
                case "audioChannels":
                    s.AudioChannels = RequirePatchInt(patch, "audioChannels");
                    break;
                case "fit":
                    s.Fit = RequireEnum<FitMode>(patch, "fit");
                    break;
                case "borderColor":
                    if (property.Value.ValueKind == JsonValueKind.Null) throw new OperationException("borderColor cannot be null.");
                    s.BorderColor = AutomationJson.ParseColor(patch, "borderColor");
                    break;
                case "resizer":
                {
                    if (property.Value.ValueKind != JsonValueKind.String)
                        throw new OperationException("resizer must be a string.");
                    string value = property.Value.GetString()!.Trim();
                    if (value.Length == 0) throw new OperationException("resizer must not be empty.");
                    s.Resizer = value;
                    break;
                }
                case "defaultImageFrames":
                    s.DefaultImageFrames = RequirePatchInt(patch, "defaultImageFrames");
                    break;
            }
            changedFields.Add(property.Name);
        }
        return s;
    }

    private static int RequirePatchInt(JsonElement patch, string name)
    {
        if (!patch.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null)
            throw new OperationException($"{name} cannot be null.");
        if (v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out int n))
            throw new OperationException($"{name} must be an integer.");
        return n;
    }

    private static bool RequirePatchBool(JsonElement patch, string name)
    {
        if (!patch.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null)
            throw new OperationException($"{name} cannot be null.");
        if (v.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new OperationException($"{name} must be a boolean.");
        return v.GetBoolean();
    }

    private static TEnum RequireEnum<TEnum>(JsonElement patch, string name) where TEnum : struct, Enum
    {
        if (!patch.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null)
            throw new OperationException($"{name} cannot be null.");
        if (v.ValueKind != JsonValueKind.String)
            throw new OperationException($"{name} must be a string.");
        return AutomationJson.ParseEnumValue<TEnum>(v.GetString()!, name);
    }
}
