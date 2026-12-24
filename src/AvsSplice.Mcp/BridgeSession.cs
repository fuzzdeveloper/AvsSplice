// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.IO;
using System.Text.Json;
using AvsSplice.Automation.Contracts;
using ModelContextProtocol.Protocol;

namespace AvsSplice.Mcp;

/// <summary>
/// Stateful MCP tool implementation: discovers live editor instances, resolves the target
/// instance (per-call override, sticky selection, or the only live instance), forwards
/// commands to the app's named-pipe endpoint and adapts results (including PNG image content).
/// </summary>
public sealed class BridgeSession
{
    private readonly string _instancesFolder;
    private readonly object _gate = new();
    private string? _selectedInstanceId;

    public BridgeSession(string? instancesFolder = null) =>
        _instancesFolder = instancesFolder ?? AutomationDiscoveryStore.DefaultInstancesFolder;

    public string InstancesFolder => _instancesFolder;

    public string? SelectedInstanceId
    {
        get { lock (_gate) return _selectedInstanceId; }
    }

    public async Task<CallToolResult> CallToolAsync(string name, IDictionary<string, JsonElement>? arguments,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var args = new ToolArguments(arguments);
            return name switch
            {
                "list_instances" => await ListInstancesAsync(args, cancellationToken).ConfigureAwait(false),
                "select_instance" => await SelectInstanceAsync(args, cancellationToken).ConfigureAwait(false),
                "get_state" => await GetStateAsync(args, cancellationToken).ConfigureAwait(false),
                "get_project" => await ForwardSimpleAsync(args, AutomationProtocol.Methods.GetProject, null, cancellationToken).ConfigureAwait(false),
                "describe_operations" => await DescribeOperationsAsync(args, cancellationToken).ConfigureAwait(false),
                "validate_script" => await ValidateScriptAsync(args, cancellationToken).ConfigureAwait(false),
                "get_script" => await GetScriptAsync(args, cancellationToken).ConfigureAwait(false),
                "capture_frame" => await CaptureFrameAsync(args, cancellationToken).ConfigureAwait(false),
                "set_view" => await SetViewAsync(args, cancellationToken).ConfigureAwait(false),
                "apply_operations" => await ApplyOperationsAsync(args, cancellationToken).ConfigureAwait(false),
                "undo" => await UndoRedoAsync(args, AutomationProtocol.Methods.Undo, cancellationToken).ConfigureAwait(false),
                "redo" => await UndoRedoAsync(args, AutomationProtocol.Methods.Redo, cancellationToken).ConfigureAwait(false),
                "select_items" => await SelectItemsAsync(args, cancellationToken).ConfigureAwait(false),
                "set_playhead" => await SetPlayheadAsync(args, cancellationToken).ConfigureAwait(false),
                "open_group" => await OpenGroupAsync(args, cancellationToken).ConfigureAwait(false),
                "close_group" => await CloseGroupAsync(args, cancellationToken).ConfigureAwait(false),
                "project_new" => await ProjectNewAsync(args, cancellationToken).ConfigureAwait(false),
                "project_open" => await ProjectOpenAsync(args, cancellationToken).ConfigureAwait(false),
                "project_save" => await ForwardSimpleAsync(args, AutomationProtocol.Methods.ProjectSave, null, cancellationToken).ConfigureAwait(false),
                "project_save_as" => await ProjectSaveAsAsync(args, cancellationToken).ConfigureAwait(false),
                "media_import" => await MediaImportAsync(args, cancellationToken).ConfigureAwait(false),
                "media_refresh" => await MediaRefreshAsync(args, cancellationToken).ConfigureAwait(false),
                "media_relink" => await MediaRelinkAsync(args, cancellationToken).ConfigureAwait(false),
                "media_remove" => await MediaRemoveAsync(args, cancellationToken).ConfigureAwait(false),
                "media_set_audio_replacement" => await MediaSetAudioReplacementAsync(args, cancellationToken).ConfigureAwait(false),
                "job_status" => await JobStatusAsync(args, cancellationToken).ConfigureAwait(false),
                "job_cancel" => await JobCancelAsync(args, cancellationToken).ConfigureAwait(false),
                "export_options" => await ForwardSimpleAsync(args, AutomationProtocol.Methods.ExportOptions, null, cancellationToken).ConfigureAwait(false),
                "export_start" => await ExportStartAsync(args, cancellationToken).ConfigureAwait(false),
                "analyze_beats" => await AnalyzeBeatsAsync(args, cancellationToken).ConfigureAwait(false),
                "get_audio_envelope" => await GetAudioEnvelopeAsync(args, cancellationToken).ConfigureAwait(false),
                _ => ErrorResult("unknownTool", $"Unknown tool '{name}'. Available tools: list_instances, select_instance, get_state, get_project, describe_operations, validate_script, get_script, capture_frame, set_view, apply_operations, undo, redo, select_items, set_playhead, open_group, close_group, project_new, project_open, project_save, project_save_as, media_import, media_refresh, media_relink, media_remove, media_set_audio_replacement, job_status, job_cancel, export_options, export_start, analyze_beats, get_audio_envelope."),
            };
        }
        catch (ToolArgumentException ex)
        {
            return ErrorResult(AutomationProtocol.ErrorCodes.InvalidParams, ex.Message);
        }
        catch (BridgeTargetException ex)
        {
            string? defaultId = EffectiveDefaultId(ex.Live);
            return ErrorResult(ex.Code, ex.Message, new
            {
                instances = ex.Live.Select(i => InstanceSummary(i.Info, i.Info.InstanceId == defaultId)).ToList(),
            });
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return ErrorResult(AutomationProtocol.ErrorCodes.InternalError, ex.Message);
        }
    }

    // ---- Bridge-only tools --------------------------------------------------------------

    private async Task<CallToolResult> ListInstancesAsync(ToolArguments args, CancellationToken ct)
    {
        args.RejectUnknown();
        var live = await GetLiveInstancesAsync(ct).ConfigureAwait(false);
        string? selected = SelectedInstanceId;
        if (selected != null && live.All(i => i.Info.InstanceId != selected))
        {
            lock (_gate) _selectedInstanceId = null;
            selected = null;
        }
        string? defaultId = EffectiveDefaultId(live);
        var items = live.Select(i => InstanceSummary(i.Info, DefaultFlag: i.Info.InstanceId == defaultId)).ToList();
        return SuccessResult(new
        {
            instances = items,
            selectedInstanceId = selected,
            defaultInstanceId = defaultId,
        });
    }

    private async Task<CallToolResult> SelectInstanceAsync(ToolArguments args, CancellationToken ct)
    {
        args.RejectUnknown("instanceId");
        string instanceId = args.RequireString("instanceId");
        var live = await GetLiveInstancesAsync(ct).ConfigureAwait(false);
        var match = live.FirstOrDefault(i => i.Info.InstanceId == instanceId);
        if (match == null)
        {
            return ErrorResult("instanceNotFound",
                $"No live AvsSplice instance has instanceId '{instanceId}'. Call list_instances to see live instances.",
                InstanceListDetails(live));
        }
        lock (_gate) _selectedInstanceId = instanceId;
        return SuccessResult(new
        {
            selectedInstanceId = instanceId,
            defaultInstanceId = instanceId,
            instance = InstanceSummary(match.Info, DefaultFlag: true),
        });
    }

    // ---- Forwarded inspection tools -----------------------------------------------------

    private async Task<CallToolResult> GetStateAsync(ToolArguments args, CancellationToken ct)
    {
        args.RejectUnknown("include", "instanceId");
        string? instanceId = args.OptionalString("instanceId");
        var payload = new Dictionary<string, object?>();
        if (args.TryGetArray("include", out var include)) payload["include"] = include;
        return await ForwardAsync(instanceId, AutomationProtocol.Methods.GetState, payload, ct).ConfigureAwait(false);
    }

    private async Task<CallToolResult> DescribeOperationsAsync(ToolArguments args, CancellationToken ct)
    {
        args.RejectUnknown("category", "operation", "compact", "includeCommon", "instanceId");
        string? instanceId = args.OptionalString("instanceId");
        string? category = args.OptionalString("category");
        string? operation = args.OptionalString("operation");
        bool? compact = args.OptionalBool("compact");
        bool? includeCommon = args.OptionalBool("includeCommon");
        var payload = new Dictionary<string, object?>();
        if (category != null) payload["category"] = category;
        if (operation != null) payload["operation"] = operation;
        if (compact != null) payload["compact"] = compact;
        if (includeCommon != null) payload["includeCommon"] = includeCommon;
        return await ForwardAsync(instanceId, AutomationProtocol.Methods.DescribeOperations, payload, ct).ConfigureAwait(false);
    }

    private async Task<CallToolResult> ValidateScriptAsync(ToolArguments args, CancellationToken ct)
    {
        args.RejectUnknown("timelineId", "instanceId");
        string? instanceId = args.OptionalString("instanceId");
        string? timelineId = args.OptionalString("timelineId");
        var payload = new Dictionary<string, object?>();
        if (timelineId != null) payload["timelineId"] = timelineId;
        return await ForwardAsync(instanceId, AutomationProtocol.Methods.ValidateScript, payload, ct).ConfigureAwait(false);
    }

    private async Task<CallToolResult> GetScriptAsync(ToolArguments args, CancellationToken ct)
    {
        args.RejectUnknown("timelineId", "offset", "limit", "instanceId");
        string? instanceId = args.OptionalString("instanceId");
        string? timelineId = args.OptionalString("timelineId");
        int? offset = args.OptionalInt("offset", minimum: 0);
        int? limit = args.OptionalInt("limit", minimum: 0);
        var payload = new Dictionary<string, object?>();
        if (timelineId != null) payload["timelineId"] = timelineId;
        if (offset != null) payload["offset"] = offset;
        if (limit != null) payload["limit"] = limit;
        return await ForwardAsync(instanceId, AutomationProtocol.Methods.GetScript, payload, ct).ConfigureAwait(false);
    }

    private async Task<CallToolResult> SetViewAsync(ToolArguments args, CancellationToken ct)
    {
        args.RejectUnknown("tab", "simpleMode", "instanceId");
        string? instanceId = args.OptionalString("instanceId");
        string? tab = args.OptionalString("tab");
        bool? simpleMode = args.OptionalBool("simpleMode");
        if (tab == null && simpleMode == null)
            throw new ToolArgumentException("Provide tab and/or simpleMode.");
        var payload = new Dictionary<string, object?>();
        if (tab != null) payload["tab"] = tab;
        if (simpleMode != null) payload["simpleMode"] = simpleMode;
        return await ForwardAsync(instanceId, AutomationProtocol.Methods.SetView, payload, ct).ConfigureAwait(false);
    }

    private async Task<CallToolResult> ApplyOperationsAsync(ToolArguments args, CancellationToken ct)
    {
        args.RejectUnknown("operations", "timelineId", "label", "atomic", "dryRun", "ifRevision", "instanceId");
        string? instanceId = args.OptionalString("instanceId");
        JsonElement operations = args.RequireRawArray("operations");
        string? timelineId = args.OptionalString("timelineId");
        string? label = args.OptionalString("label");
        bool? atomic = args.OptionalBool("atomic");
        bool? dryRun = args.OptionalBool("dryRun");
        long? ifRevision = args.OptionalLong("ifRevision", minimum: 0);
        var payload = new Dictionary<string, object?>
        {
            ["operations"] = operations,
        };
        if (timelineId != null) payload["timelineId"] = timelineId;
        if (label != null) payload["label"] = label;
        if (atomic != null) payload["atomic"] = atomic;
        if (dryRun != null) payload["dryRun"] = dryRun;
        if (ifRevision != null) payload["ifRevision"] = ifRevision;
        return await ForwardAsync(instanceId, AutomationProtocol.Methods.ApplyOperations, payload, ct).ConfigureAwait(false);
    }

    private async Task<CallToolResult> UndoRedoAsync(ToolArguments args, string method, CancellationToken ct)
    {
        args.RejectUnknown("ifRevision", "instanceId");
        string? instanceId = args.OptionalString("instanceId");
        long? ifRevision = args.OptionalLong("ifRevision", minimum: 0);
        var payload = new Dictionary<string, object?>();
        if (ifRevision != null) payload["ifRevision"] = ifRevision;
        return await ForwardAsync(instanceId, method, payload, ct).ConfigureAwait(false);
    }

    private async Task<CallToolResult> SelectItemsAsync(ToolArguments args, CancellationToken ct)
    {
        args.RejectUnknown("items", "clear", "additive", "timelineId", "instanceId");
        string? instanceId = args.OptionalString("instanceId");
        JsonElement? items = args.OptionalRawArray("items");
        bool? clear = args.OptionalBool("clear");
        bool? additive = args.OptionalBool("additive");
        string? timelineId = args.OptionalString("timelineId");
        var payload = new Dictionary<string, object?>();
        if (items != null) payload["items"] = items;
        if (clear != null) payload["clear"] = clear;
        if (additive != null) payload["additive"] = additive;
        if (timelineId != null) payload["timelineId"] = timelineId;
        return await ForwardAsync(instanceId, AutomationProtocol.Methods.SelectItems, payload, ct).ConfigureAwait(false);
    }

    private async Task<CallToolResult> SetPlayheadAsync(ToolArguments args, CancellationToken ct)
    {
        args.RejectUnknown("frame", "instanceId");
        string? instanceId = args.OptionalString("instanceId");
        int frame = args.RequireInt("frame", minimum: 0);
        var payload = new Dictionary<string, object?> { ["frame"] = frame };
        return await ForwardAsync(instanceId, AutomationProtocol.Methods.SetPlayhead, payload, ct).ConfigureAwait(false);
    }

    private async Task<CallToolResult> OpenGroupAsync(ToolArguments args, CancellationToken ct)
    {
        args.RejectUnknown("groupId", "segmentId", "instanceId");
        string? instanceId = args.OptionalString("instanceId");
        string? groupId = args.OptionalString("groupId");
        string? segmentId = args.OptionalString("segmentId");
        if ((groupId == null) == (segmentId == null))
            throw new ToolArgumentException("Provide exactly one of groupId or segmentId.");
        var payload = new Dictionary<string, object?>();
        if (groupId != null) payload["groupId"] = groupId;
        if (segmentId != null) payload["segmentId"] = segmentId;
        return await ForwardAsync(instanceId, AutomationProtocol.Methods.OpenGroup, payload, ct).ConfigureAwait(false);
    }

    private async Task<CallToolResult> CloseGroupAsync(ToolArguments args, CancellationToken ct)
    {
        args.RejectUnknown("all", "instanceId");
        string? instanceId = args.OptionalString("instanceId");
        bool? all = args.OptionalBool("all");
        var payload = new Dictionary<string, object?>();
        if (all != null) payload["all"] = all;
        return await ForwardAsync(instanceId, AutomationProtocol.Methods.CloseGroup, payload, ct).ConfigureAwait(false);
    }

    private async Task<CallToolResult> ProjectNewAsync(ToolArguments args, CancellationToken ct)
    {
        args.RejectUnknown("settings", "discardUnsaved", "matchFirstClip", "instanceId");
        string? instanceId = args.OptionalString("instanceId");
        JsonElement? settings = args.OptionalRawObject("settings");
        bool? discardUnsaved = args.OptionalBool("discardUnsaved");
        bool? matchFirstClip = args.OptionalBool("matchFirstClip");
        var payload = new Dictionary<string, object?>();
        if (settings != null) payload["settings"] = settings;
        if (discardUnsaved != null) payload["discardUnsaved"] = discardUnsaved;
        if (matchFirstClip != null) payload["matchFirstClip"] = matchFirstClip;
        return await ForwardAsync(instanceId, AutomationProtocol.Methods.ProjectNew, payload, ct).ConfigureAwait(false);
    }

    private async Task<CallToolResult> ProjectOpenAsync(ToolArguments args, CancellationToken ct)
    {
        args.RejectUnknown("path", "discardUnsaved", "instanceId");
        string? instanceId = args.OptionalString("instanceId");
        string path = args.RequireString("path");
        bool? discardUnsaved = args.OptionalBool("discardUnsaved");
        var payload = new Dictionary<string, object?> { ["path"] = path };
        if (discardUnsaved != null) payload["discardUnsaved"] = discardUnsaved;
        return await ForwardAsync(instanceId, AutomationProtocol.Methods.ProjectOpen, payload, ct).ConfigureAwait(false);
    }

    private async Task<CallToolResult> ProjectSaveAsAsync(ToolArguments args, CancellationToken ct)
    {
        args.RejectUnknown("path", "overwrite", "instanceId");
        string? instanceId = args.OptionalString("instanceId");
        string path = args.RequireString("path");
        bool? overwrite = args.OptionalBool("overwrite");
        var payload = new Dictionary<string, object?> { ["path"] = path };
        if (overwrite != null) payload["overwrite"] = overwrite;
        return await ForwardAsync(instanceId, AutomationProtocol.Methods.ProjectSaveAs, payload, ct).ConfigureAwait(false);
    }

    private async Task<CallToolResult> MediaImportAsync(ToolArguments args, CancellationToken ct)
    {
        args.RejectUnknown("paths", "waitSeconds", "instanceId");
        string? instanceId = args.OptionalString("instanceId");
        if (!args.TryGetArray("paths", out var paths))
            throw new ToolArgumentException("paths is required and must be an array of media file paths.");
        double? waitSeconds = args.OptionalNumber("waitSeconds", minimum: 0);
        var payload = new Dictionary<string, object?> { ["paths"] = paths };
        if (waitSeconds != null) payload["waitSeconds"] = waitSeconds;
        return await ForwardAsync(instanceId, AutomationProtocol.Methods.MediaImport, payload, ct).ConfigureAwait(false);
    }

    private async Task<CallToolResult> MediaRefreshAsync(ToolArguments args, CancellationToken ct)
    {
        args.RejectUnknown("mediaId", "waitSeconds", "instanceId");
        string? instanceId = args.OptionalString("instanceId");
        string mediaId = args.RequireString("mediaId");
        double? waitSeconds = args.OptionalNumber("waitSeconds", minimum: 0);
        var payload = new Dictionary<string, object?> { ["mediaId"] = mediaId };
        if (waitSeconds != null) payload["waitSeconds"] = waitSeconds;
        return await ForwardAsync(instanceId, AutomationProtocol.Methods.MediaRefresh, payload, ct).ConfigureAwait(false);
    }

    private async Task<CallToolResult> MediaRelinkAsync(ToolArguments args, CancellationToken ct)
    {
        args.RejectUnknown("mediaId", "path", "waitSeconds", "instanceId");
        string? instanceId = args.OptionalString("instanceId");
        string mediaId = args.RequireString("mediaId");
        string path = args.RequireString("path");
        double? waitSeconds = args.OptionalNumber("waitSeconds", minimum: 0);
        var payload = new Dictionary<string, object?> { ["mediaId"] = mediaId, ["path"] = path };
        if (waitSeconds != null) payload["waitSeconds"] = waitSeconds;
        return await ForwardAsync(instanceId, AutomationProtocol.Methods.MediaRelink, payload, ct).ConfigureAwait(false);
    }

    private async Task<CallToolResult> MediaRemoveAsync(ToolArguments args, CancellationToken ct)
    {
        args.RejectUnknown("mediaId", "removeUses", "instanceId");
        string? instanceId = args.OptionalString("instanceId");
        string mediaId = args.RequireString("mediaId");
        bool? removeUses = args.OptionalBool("removeUses");
        var payload = new Dictionary<string, object?> { ["mediaId"] = mediaId };
        if (removeUses != null) payload["removeUses"] = removeUses;
        return await ForwardAsync(instanceId, AutomationProtocol.Methods.MediaRemove, payload, ct).ConfigureAwait(false);
    }

    private async Task<CallToolResult> MediaSetAudioReplacementAsync(ToolArguments args, CancellationToken ct)
    {
        args.RejectUnknown("mediaId", "replacementId", "instanceId");
        string? instanceId = args.OptionalString("instanceId");
        string mediaId = args.RequireString("mediaId");
        string? replacementId = args.RequireNullableString("replacementId");
        var payload = new Dictionary<string, object?> { ["mediaId"] = mediaId, ["replacementId"] = replacementId };
        return await ForwardAsync(instanceId, AutomationProtocol.Methods.MediaSetAudioReplacement, payload, ct).ConfigureAwait(false);
    }

    private async Task<CallToolResult> JobStatusAsync(ToolArguments args, CancellationToken ct)
    {
        args.RejectUnknown("jobId", "waitSeconds", "instanceId");
        string? instanceId = args.OptionalString("instanceId");
        string jobId = args.RequireString("jobId");
        double? waitSeconds = args.OptionalNumber("waitSeconds", minimum: 0);
        var payload = new Dictionary<string, object?> { ["jobId"] = jobId };
        if (waitSeconds != null) payload["waitSeconds"] = waitSeconds;
        return await ForwardAsync(instanceId, AutomationProtocol.Methods.JobStatus, payload, ct).ConfigureAwait(false);
    }

    private async Task<CallToolResult> JobCancelAsync(ToolArguments args, CancellationToken ct)
    {
        args.RejectUnknown("jobId", "instanceId");
        string? instanceId = args.OptionalString("instanceId");
        string jobId = args.RequireString("jobId");
        var payload = new Dictionary<string, object?> { ["jobId"] = jobId };
        return await ForwardAsync(instanceId, AutomationProtocol.Methods.JobCancel, payload, ct).ConfigureAwait(false);
    }

    private async Task<CallToolResult> ExportStartAsync(ToolArguments args, CancellationToken ct)
    {
        args.RejectUnknown("settings", "base", "outputPath", "range", "snapshot", "overwrite", "waitSeconds", "instanceId");
        string? instanceId = args.OptionalString("instanceId");
        JsonElement? settings = args.OptionalRawObject("settings");
        string? baseMode = args.OptionalString("base");
        string? outputPath = args.OptionalString("outputPath");
        JsonElement? range = args.OptionalRawObject("range");
        bool? snapshot = args.OptionalBool("snapshot");
        bool? overwrite = args.OptionalBool("overwrite");
        double? waitSeconds = args.OptionalNumber("waitSeconds", minimum: 0);
        var payload = new Dictionary<string, object?>();
        if (settings != null) payload["settings"] = settings;
        if (baseMode != null) payload["base"] = baseMode;
        if (outputPath != null) payload["outputPath"] = outputPath;
        if (range != null) payload["range"] = range;
        if (snapshot != null) payload["snapshot"] = snapshot;
        if (overwrite != null) payload["overwrite"] = overwrite;
        if (waitSeconds != null) payload["waitSeconds"] = waitSeconds;
        return await ForwardAsync(instanceId, AutomationProtocol.Methods.ExportStart, payload, ct).ConfigureAwait(false);
    }

    private async Task<CallToolResult> AnalyzeBeatsAsync(ToolArguments args, CancellationToken ct)
    {
        args.RejectUnknown(
            "mediaId", "timelineId", "itemId", "startFrame", "endFrame",
            "minBpm", "maxBpm", "bpmHint", "beatsPerBar", "downbeatOffset", "downbeatsOnly",
            "includeOnsets", "onsetBand", "minOnsetStrength", "includeSections",
            "outputPath", "overwrite", "instanceId");
        string? instanceId = args.OptionalString("instanceId");
        var payload = new Dictionary<string, object?>();
        if (args.OptionalString("mediaId") is { } mediaId) payload["mediaId"] = mediaId;
        if (args.OptionalString("timelineId") is { } timelineId) payload["timelineId"] = timelineId;
        if (args.OptionalString("itemId") is { } itemId) payload["itemId"] = itemId;
        if (args.OptionalInt("startFrame", minimum: 0) is { } startFrame) payload["startFrame"] = startFrame;
        if (args.OptionalInt("endFrame", minimum: 0) is { } endFrame) payload["endFrame"] = endFrame;
        if (args.OptionalNumber("minBpm", minimum: 30) is { } minBpm) payload["minBpm"] = minBpm;
        if (args.OptionalNumber("maxBpm", minimum: 31) is { } maxBpm) payload["maxBpm"] = maxBpm;
        if (args.OptionalNumber("bpmHint", minimum: 30) is { } bpmHint) payload["bpmHint"] = bpmHint;
        if (args.OptionalInt("beatsPerBar", minimum: 1) is { } beatsPerBar) payload["beatsPerBar"] = beatsPerBar;
        if (args.OptionalInt("downbeatOffset", minimum: 0) is { } downbeatOffset) payload["downbeatOffset"] = downbeatOffset;
        if (args.OptionalBool("downbeatsOnly") is { } downbeatsOnly) payload["downbeatsOnly"] = downbeatsOnly;
        if (args.OptionalBool("includeOnsets") is { } includeOnsets) payload["includeOnsets"] = includeOnsets;
        if (args.OptionalString("onsetBand") is { } onsetBand) payload["onsetBand"] = onsetBand;
        if (args.OptionalNumber("minOnsetStrength", minimum: 0.01) is { } minOnsetStrength) payload["minOnsetStrength"] = minOnsetStrength;
        if (args.OptionalBool("includeSections") is { } includeSections) payload["includeSections"] = includeSections;
        if (args.OptionalString("outputPath") is { } outputPath) payload["outputPath"] = outputPath;
        if (args.OptionalBool("overwrite") is { } overwrite) payload["overwrite"] = overwrite;
        return await ForwardAsync(instanceId, AutomationProtocol.Methods.AnalyzeBeats, payload, ct).ConfigureAwait(false);
    }

    private async Task<CallToolResult> GetAudioEnvelopeAsync(ToolArguments args, CancellationToken ct)
    {
        args.RejectUnknown(
            "mediaId", "timelineId", "itemId", "startFrame", "endFrame",
            "bucketFrames", "maxBuckets", "silenceThresholdDb", "minSilenceSeconds", "instanceId");
        string? instanceId = args.OptionalString("instanceId");
        var payload = new Dictionary<string, object?>();
        if (args.OptionalString("mediaId") is { } mediaId) payload["mediaId"] = mediaId;
        if (args.OptionalString("timelineId") is { } timelineId) payload["timelineId"] = timelineId;
        if (args.OptionalString("itemId") is { } itemId) payload["itemId"] = itemId;
        if (args.OptionalInt("startFrame", minimum: 0) is { } startFrame) payload["startFrame"] = startFrame;
        if (args.OptionalInt("endFrame", minimum: 0) is { } endFrame) payload["endFrame"] = endFrame;
        if (args.OptionalInt("bucketFrames", minimum: 1) is { } bucketFrames) payload["bucketFrames"] = bucketFrames;
        if (args.OptionalInt("maxBuckets", minimum: 1) is { } maxBuckets) payload["maxBuckets"] = maxBuckets;
        if (args.OptionalNumber("silenceThresholdDb", minimum: -96) is { } silenceThresholdDb) payload["silenceThresholdDb"] = silenceThresholdDb;
        if (args.OptionalNumber("minSilenceSeconds", minimum: 0.02) is { } minSilenceSeconds) payload["minSilenceSeconds"] = minSilenceSeconds;
        return await ForwardAsync(instanceId, AutomationProtocol.Methods.GetAudioEnvelope, payload, ct).ConfigureAwait(false);
    }

    private async Task<CallToolResult> CaptureFrameAsync(ToolArguments args, CancellationToken ct)
    {
        args.RejectUnknown("frame", "timelineId", "maxWidth", "includeImage", "instanceId");
        string? instanceId = args.OptionalString("instanceId");
        string? timelineId = args.OptionalString("timelineId");
        int? frame = args.OptionalInt("frame", minimum: 0);
        int? maxWidthArg = args.OptionalInt("maxWidth", minimum: 0);
        bool includeImage = args.OptionalBool("includeImage") ?? true;
        int maxWidth = maxWidthArg ?? (includeImage ? 1280 : 0);
        var payload = new Dictionary<string, object?>
        {
            ["maxWidth"] = maxWidth,
        };
        if (frame != null) payload["frame"] = frame;
        if (timelineId != null) payload["timelineId"] = timelineId;

        var response = await SendToAppAsync(instanceId, AutomationProtocol.Methods.CaptureFrame, payload, ct).ConfigureAwait(false);
        if (!response.Ok)
            return ErrorResultFromResponse(response);

        var result = new List<ContentBlock>
        {
            new TextContentBlock { Text = SerializeEnvelope(response) },
        };
        if (includeImage)
        {
            string? path = null;
            try
            {
                if (response.Data is { } data && data.ValueKind == JsonValueKind.Object &&
                    data.TryGetProperty("path", out var p) && p.ValueKind == JsonValueKind.String)
                    path = p.GetString();
            }
            catch { /* handled below */ }
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                return ErrorResult(AutomationProtocol.ErrorCodes.CaptureFailed,
                    $"The app returned a capture but the PNG file was not readable: {path ?? "(no path)"}.",
                    response.Data);
            byte[] bytes;
            try { bytes = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false); }
            catch (Exception ex)
            {
                return ErrorResult(AutomationProtocol.ErrorCodes.CaptureFailed,
                    $"Could not read capture image '{path}': {ex.Message}.", response.Data);
            }
            result.Add(ImageContentBlock.FromBytes(bytes, "image/png"));
        }
        return new CallToolResult
        {
            Content = result,
            StructuredContent = JsonSerializer.SerializeToElement(Envelope(response), AutomationProtocol.Json),
        };
    }

    private async Task<CallToolResult> ForwardSimpleAsync(ToolArguments args, string method,
        Dictionary<string, object?>? payload, CancellationToken ct)
    {
        args.RejectUnknown("instanceId");
        string? instanceId = args.OptionalString("instanceId");
        return await ForwardAsync(instanceId, method, payload ?? new Dictionary<string, object?>(), ct).ConfigureAwait(false);
    }

    private async Task<CallToolResult> ForwardAsync(string? instanceIdOverride, string method,
        Dictionary<string, object?> payload, CancellationToken ct)
    {
        var response = await SendToAppAsync(instanceIdOverride, method, payload, ct).ConfigureAwait(false);
        return response.Ok ? SuccessResultFromResponse(response) : ErrorResultFromResponse(response);
    }

    private async Task<AutomationResponse> SendToAppAsync(string? instanceIdOverride, string method,
        Dictionary<string, object?> payload, CancellationToken ct)
    {
        var live = await GetLiveInstancesAsync(ct).ConfigureAwait(false);
        var target = ResolveTarget(live, instanceIdOverride)
            ?? throw new BridgeTargetException(live);

        try
        {
            using var client = await AutomationClient.ConnectAsync(target.Info, cancellationToken: ct).ConfigureAwait(false);
            return await client.SendRequestAsync(method, payload, ct).ConfigureAwait(false);
        }
        catch (AutomationClientException ex)
        {
            if (!AutomationDiscoveryStore.IsProcessRunning(target.Info.Pid))
                AutomationDiscoveryStore.TryDeleteStaleIfProcessGone(target.Path, target.Info);
            return AutomationResponse.Failure("", ex.Code, ex.Message, ex.Details);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return AutomationResponse.Failure("", AutomationProtocol.ErrorCodes.Unavailable,
                $"Could not reach AvsSplice instance {target.Info.InstanceId}: {ex.Message}");
        }
    }

    // ---- Discovery and selection --------------------------------------------------------

    private sealed record LiveInstance(string Path, AutomationDiscoveryInfo Info);

    private async Task<List<LiveInstance>> GetLiveInstancesAsync(CancellationToken ct)
    {
        var result = new List<LiveInstance>();
        foreach (var (file, info) in AutomationDiscoveryStore.ReadAll(_instancesFolder))
        {
            if (AutomationDiscoveryStore.TryDeleteStaleIfProcessGone(file, info)) continue;
            try
            {
                using var probe = await AutomationClient.ConnectAsync(info, TimeSpan.FromMilliseconds(1200),
                    "AvsSplice.Mcp-discover", ct).ConfigureAwait(false);
                result.Add(new LiveInstance(file, info));
            }
            catch (OperationCanceledException) { throw; }
            catch
            {
                // Process is still alive (or PID was reused): do not delete another live app's
                // record just because its pipe did not answer this probe.
            }
        }
        return result
            .OrderByDescending(i => i.Info.StartedUtc)
            .ThenBy(i => i.Info.InstanceId, StringComparer.Ordinal)
            .ToList();
    }

    private LiveInstance? ResolveTarget(List<LiveInstance> live, string? instanceIdOverride)
    {
        if (instanceIdOverride != null)
        {
            var explicitTarget = live.FirstOrDefault(i => i.Info.InstanceId == instanceIdOverride);
            if (explicitTarget == null)
                throw new BridgeTargetException(live, "instanceNotFound",
                    $"No live AvsSplice instance has instanceId '{instanceIdOverride}'.");
            return explicitTarget;
        }
        string? selected = SelectedInstanceId;
        if (selected != null)
        {
            var sticky = live.FirstOrDefault(i => i.Info.InstanceId == selected);
            if (sticky != null) return sticky;
            lock (_gate) _selectedInstanceId = null;
        }
        if (live.Count == 1) return live[0];
        if (live.Count == 0)
            throw new BridgeTargetException(live, "noInstances",
                "No live AvsSplice instance with the automation endpoint is available. Start AvsSplice with --automation or enable Options → Enable MCP endpoint.");
        throw new BridgeTargetException(live, "ambiguousInstance",
            "Several live AvsSplice instances are available. Pass instanceId or call select_instance first.");
    }

    private string? EffectiveDefaultId(List<LiveInstance> live)
    {
        string? selected = SelectedInstanceId;
        if (selected != null && live.Any(i => i.Info.InstanceId == selected)) return selected;
        return live.Count == 1 ? live[0].Info.InstanceId : null;
    }

    private object InstanceListDetails(List<LiveInstance> live)
    {
        string? defaultId = EffectiveDefaultId(live);
        return new
        {
            instances = live.Select(i => InstanceSummary(i.Info, i.Info.InstanceId == defaultId)).ToList(),
        };
    }

    private static object InstanceSummary(AutomationDiscoveryInfo info, bool DefaultFlag) => new
    {
        instanceId = info.InstanceId,
        pid = info.Pid,
        appVersion = info.AppVersion,
        protocolVersion = info.ProtocolVersion,
        projectPath = info.ProjectPath,
        projectTitle = info.ProjectTitle,
        startedUtc = info.StartedUtc,
        @default = DefaultFlag,
    };

    // ---- Result formatting --------------------------------------------------------------

    private static object Envelope(AutomationResponse response) => response.Ok
        ? new { ok = true, data = response.Data }
        : new
        {
            ok = false,
            error = new
            {
                code = response.Error?.Code ?? AutomationProtocol.ErrorCodes.InternalError,
                message = response.Error?.Message ?? "Automation command failed.",
                details = response.Error?.Details,
            },
        };

    private static string SerializeEnvelope(AutomationResponse response) =>
        JsonSerializer.Serialize(Envelope(response), AutomationProtocol.JsonIndented);

    private static CallToolResult SuccessResult(object data) =>
        SuccessResultFromResponse(AutomationResponse.Success("", data));

    private static CallToolResult SuccessResultFromResponse(AutomationResponse response)
    {
        var json = JsonSerializer.SerializeToElement(Envelope(response), AutomationProtocol.Json);
        return new CallToolResult
        {
            Content = [new TextContentBlock { Text = JsonSerializer.Serialize(Envelope(response), AutomationProtocol.JsonIndented) }],
            StructuredContent = json,
        };
    }

    private static CallToolResult ErrorResult(string code, string message, object? details = null) =>
        ErrorResultFromResponse(AutomationResponse.Failure("", code, message, details));

    private static CallToolResult ErrorResultFromResponse(AutomationResponse response)
    {
        var envelope = Envelope(response);
        return new CallToolResult
        {
            IsError = true,
            Content = [new TextContentBlock { Text = JsonSerializer.Serialize(envelope, AutomationProtocol.JsonIndented) }],
            StructuredContent = JsonSerializer.SerializeToElement(envelope, AutomationProtocol.Json),
        };
    }

    private sealed class ToolArgumentException(string message) : Exception(message);

    private sealed class BridgeTargetException : Exception
    {
        public BridgeTargetException(List<LiveInstance> live, string code = "noInstances", string message = "No live AvsSplice instance is available.")
            : base(message)
        {
            Live = live;
            Code = code;
        }

        public List<LiveInstance> Live { get; }
        public string Code { get; }
    }

    private sealed class ToolArguments(IDictionary<string, JsonElement>? values)
    {
        private readonly IDictionary<string, JsonElement> _values = values ?? new Dictionary<string, JsonElement>();

        public void RejectUnknown(params string[] allowed)
        {
            foreach (string key in _values.Keys)
            {
                if (!allowed.Contains(key, StringComparer.Ordinal))
                    throw new ToolArgumentException($"Unknown argument '{key}'. Expected: {string.Join(", ", allowed)}.");
            }
        }

        private bool TryPresent(string name, out JsonElement value)
        {
            if (_values.TryGetValue(name, out value) && value.ValueKind != JsonValueKind.Null) return true;
            value = default;
            return false;
        }

        public string RequireString(string name)
        {
            if (!TryPresent(name, out var value))
                throw new ToolArgumentException($"{name} is required and must be a string.");
            if (value.ValueKind != JsonValueKind.String)
                throw new ToolArgumentException($"{name} must be a string.");
            return value.GetString()!;
        }

        public string? OptionalString(string name)
        {
            if (!TryPresent(name, out var value)) return null;
            if (value.ValueKind != JsonValueKind.String)
                throw new ToolArgumentException($"{name} must be a string.");
            return value.GetString();
        }

        public int? OptionalInt(string name, int minimum)
        {
            if (!TryPresent(name, out var value)) return null;
            if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int n))
                throw new ToolArgumentException($"{name} must be an integer.");
            if (n < minimum) throw new ToolArgumentException($"{name} must be >= {minimum}.");
            return n;
        }

        public int RequireInt(string name, int minimum)
        {
            return OptionalInt(name, minimum) ?? throw new ToolArgumentException($"{name} is required and must be an integer.");
        }

        public long? OptionalLong(string name, long minimum)
        {
            if (!TryPresent(name, out var value)) return null;
            if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out long n))
                throw new ToolArgumentException($"{name} must be an integer.");
            if (n < minimum) throw new ToolArgumentException($"{name} must be >= {minimum}.");
            return n;
        }

        public double? OptionalNumber(string name, double minimum)
        {
            if (!TryPresent(name, out var value)) return null;
            if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out double n) || !double.IsFinite(n))
                throw new ToolArgumentException($"{name} must be a finite number.");
            if (n < minimum) throw new ToolArgumentException($"{name} must be >= {minimum}.");
            return n;
        }

        public string? RequireNullableString(string name)
        {
            if (!_values.TryGetValue(name, out var value))
                throw new ToolArgumentException($"{name} is required and must be a string or null.");
            if (value.ValueKind == JsonValueKind.Null) return null;
            if (value.ValueKind != JsonValueKind.String)
                throw new ToolArgumentException($"{name} must be a string or null.");
            return value.GetString();
        }

        public JsonElement RequireRawArray(string name)
        {
            if (!TryPresent(name, out var value))
                throw new ToolArgumentException($"{name} is required and must be an array.");
            if (value.ValueKind != JsonValueKind.Array)
                throw new ToolArgumentException($"{name} must be an array.");
            return value.Clone();
        }

        public JsonElement? OptionalRawArray(string name)
        {
            if (!TryPresent(name, out var value)) return null;
            if (value.ValueKind != JsonValueKind.Array)
                throw new ToolArgumentException($"{name} must be an array.");
            return value.Clone();
        }

        public JsonElement? OptionalRawObject(string name)
        {
            if (!TryPresent(name, out var value)) return null;
            if (value.ValueKind != JsonValueKind.Object)
                throw new ToolArgumentException($"{name} must be an object.");
            return value.Clone();
        }

        public bool? OptionalBool(string name)
        {
            if (!TryPresent(name, out var value)) return null;
            if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw new ToolArgumentException($"{name} must be a boolean.");
            return value.GetBoolean();
        }

        public bool TryGetArray(string name, out List<string> list)
        {
            list = [];
            if (!TryPresent(name, out var value)) return false;
            if (value.ValueKind != JsonValueKind.Array)
                throw new ToolArgumentException($"{name} must be an array of strings.");
            foreach (var item in value.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String)
                    throw new ToolArgumentException($"{name} entries must be strings.");
                list.Add(item.GetString()!);
            }
            return true;
        }
    }
}
