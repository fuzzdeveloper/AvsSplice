// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Text.Json;
using AvsSplice.Automation.Contracts;
using ModelContextProtocol.Protocol;

namespace AvsSplice.Mcp;

/// <summary>MCP tool definitions for the inspection and view-control surface.</summary>
public static class AutomationTools
{
    private const string InstanceIdDescription =
        "Target live instance id from list_instances. Resolution order: this per-call instanceId, then the sticky select_instance target, then the sole live instance; " +
        "otherwise calls fail with ambiguousInstance (several live, none selected) or noInstances (none live). " +
        "Sticky selection is kept only in this bridge process and is cleared if that instance disappears.";

    public static List<Tool> All() =>
    [
        Tool("list_instances",
            "List live AvsSplice instances whose discovery record has a running process and answers the automation pipe. " +
            "Removes discovery records of dead processes as a side effect; does not change editor state. " +
            "Returns instances [{ instanceId, pid, appVersion, protocolVersion, projectPath, projectTitle, startedUtc, default }], selectedInstanceId, defaultInstanceId. " +
            "default is true only for the bridge's effective target: the live sticky selection, otherwise the sole live instance; with several live and none selected, none is default.",
            Schema()),
        Tool("select_instance",
            "Choose a sticky target instance for subsequent tool calls in this bridge process. A per-call instanceId still overrides it. " +
            "Returns selectedInstanceId, defaultInstanceId and instance (same fields as a list_instances item, including default: true). Fails with instanceNotFound and an instance list.",
            Schema(new Dictionary<string, object?>
            {
                ["instanceId"] = new Dictionary<string, object?>
                {
                    ["type"] = "string",
                    ["description"] = "Live instance id from list_instances.",
                },
            }, ["instanceId"])),
        Tool("get_state",
            "Read compact live editor state: revisions, project path/title/dirty/formatPending, settings, media summary, all timelines/items with computed main-track layout, " +
            "current timeline and group path, selection, playhead, view tab/mode, undo/redo labels, script problems, jobs, blocking dialog. " +
            "CurrentTimeline is the active timeline; problems are for that active timeline. Flushes pending regeneration before answering. " +
            "Returns { revisions, project, settings, media, timelines, currentTimeline, groupPath, selection, playhead, view, undo, problems, jobs, blockingDialog }.",
            Schema(new Dictionary<string, object?>
            {
                ["include"] = new Dictionary<string, object?>
                {
                    ["type"] = "array",
                    ["items"] = new Dictionary<string, object?> { ["type"] = "string" },
                    ["description"] = "Optional section names to limit payload: revisions, project, settings, media, timelines, currentTimeline, groupPath, selection, playhead, view, undo, problems, jobs, blockingDialog. Omitted or [] returns all sections; revisions is always included; names are case-insensitive; an unknown name fails with invalidParams.",
                },
                ["instanceId"] = InstanceId(),
            })),
        Tool("get_project",
            "Return the full read-only project model JSON, same shape as .avsproj serialization with in-memory absolute media paths. May be large; prefer get_state for compact summaries. Use for keyframes, custom code and detailed inspection; never for writes.",
            Schema(new Dictionary<string, object?>
            {
                ["instanceId"] = InstanceId(),
            })),
        Tool("describe_operations",
            "Return reference catalog data for the apply_operations operation format; this tool does not execute changes. " +
            "The apply_operations tool is not available and no mutation tool exists. " +
            "Returns exact schemas, field types, defaults, enum values and notes plus shared conventions (time, fps, colors, patch semantics, timeline targeting). " +
            "Shared conventions are always included regardless of filters. Optional category limits to project, main, overlay, text, audio or motion; optional operation selects one exact operation name (e.g. main.add_media). " +
            "An unknown category or operation fails with invalidParams.",
            Schema(new Dictionary<string, object?>
            {
                ["category"] = new Dictionary<string, object?>
                {
                    ["type"] = "string",
                    ["enum"] = new[] { "project", "main", "overlay", "text", "audio", "motion" },
                    ["description"] = "Optional operation category; when combined with operation, both must match.",
                },
                ["operation"] = new Dictionary<string, object?>
                {
                    ["type"] = "string",
                    ["description"] = "Optional exact operation name (for example \"main.add_media\"); returns only that operation.",
                },
                ["instanceId"] = InstanceId(),
            })),
        Tool("validate",
            "Run synchronous script generation/validation without returning script text. Succeeds with data when the timeline exists even if the script has errors (valid=false); envelope errors are reserved for bad params or missing timelines. " +
            "Returns { valid, frameCount, scope, timelineId, problems: { errors, warnings, errorCount, warningCount }, revisions }; problems carry timelineId/itemId when known. " +
            "timelineId is \"root\" (project timeline) or a group id; omitted = \"root\". scope is \"project\" for root and \"timeline\" for a group. Fails with invalidParams or timelineNotFound.",
            Schema(new Dictionary<string, object?>
            {
                ["timelineId"] = new Dictionary<string, object?>
                {
                    ["type"] = "string",
                    ["description"] = "\"root\" (project timeline) or a group id. Omitted = \"root\".",
                },
                ["instanceId"] = InstanceId(),
            })),
        Tool("get_script",
            "Return generated AviSynth script text with line-based pagination. Returns { text, frameCount, scope, timelineId, offset, limit, totalLines, truncated, problems, revisions }. " +
            "timelineId is \"root\" (project timeline) or a group id; omitted = \"root\". scope is \"project\" for root and \"timeline\" for a group. " +
            "An offset at or past totalLines returns empty text with offset clamped to totalLines and truncated=false. Fails with invalidParams or timelineNotFound.",
            Schema(new Dictionary<string, object?>
            {
                ["timelineId"] = new Dictionary<string, object?>
                {
                    ["type"] = "string",
                    ["description"] = "\"root\" (project timeline) or a group id. Omitted = \"root\".",
                },
                ["offset"] = new Dictionary<string, object?>
                {
                    ["type"] = "integer",
                    ["minimum"] = 0,
                    ["description"] = "Zero-based line offset; clamped to totalLines at EOF (returns empty text).",
                },
                ["limit"] = new Dictionary<string, object?>
                {
                    ["type"] = "integer",
                    ["minimum"] = 0,
                    ["description"] = "Maximum lines; 0 or omitted = to the end.",
                },
                ["instanceId"] = InstanceId(),
            })),
        Tool("capture_frame",
            "Render one composition frame and write a PNG into the editor's session temp folder (deleted on clean exit). " +
            "timelineId is \"root\" (project timeline) or a group id; omitted = the currently active timeline (get_state.currentTimeline). " +
            "If frame is supplied: zero-based frame index within the target timeline (group-local for a group), rendered through a separate preview host without moving the playhead or changing the open preview; out-of-range fails with invalidParams. " +
            "If frame is omitted: captures the presented preview frame when the target is the active timeline and its timeline preview is presented (fromPresentedPreview=true); otherwise renders the active timeline at its current playhead, or frame 0 for a non-active timeline. " +
            "Returns { path, width, height, sourceWidth, sourceHeight, frame, timelineId, fromPresentedPreview, revisions } where width/height are the saved PNG size and sourceWidth/sourceHeight are the native render size. " +
            "maxWidth > 0 downscales the saved PNG (and image) preserving aspect ratio; 0 = native. Bridge default: 1280 when includeImage=true, 0/native when includeImage=false. includeImage is bridge-only and adds an MCP image block of the same PNG (default true). " +
            "Fails with timelineNotFound, scriptError, noFrames, invalidParams or captureFailed.",
            Schema(new Dictionary<string, object?>
            {
                ["frame"] = new Dictionary<string, object?>
                {
                    ["type"] = "integer",
                    ["minimum"] = 0,
                    ["description"] = "Zero-based frame index in the target timeline (group-local for groups); omit for presented preview/fallback (see tool description). Out-of-range fails.",
                },
                ["timelineId"] = new Dictionary<string, object?>
                {
                    ["type"] = "string",
                    ["description"] = "\"root\" (project timeline) or a group id; omitted = currently active timeline.",
                },
                ["maxWidth"] = new Dictionary<string, object?>
                {
                    ["type"] = "integer",
                    ["minimum"] = 0,
                    ["description"] = "Maximum saved PNG width (aspect preserved); 0 = native. Bridge default 1280 with includeImage=true, 0/native with includeImage=false.",
                },
                ["includeImage"] = new Dictionary<string, object?>
                {
                    ["type"] = "boolean",
                    ["description"] = "Bridge-only: return an MCP image content block of the saved PNG as well as the JSON result. Default true.",
                },
                ["instanceId"] = InstanceId(),
            })),
        Tool("set_view",
            "Switch presentation only: tab (preview/script/source) and/or simpleMode boolean; does not edit the project. At least one of tab or simpleMode is required (neither fails with invalidParams). " +
            "Returns { tab, simpleMode, revisions } after applying changes. simpleMode=true while Script is shown switches to preview. " +
            "tab=script fails with invalidState while effective simple mode is true (pass simpleMode=false in the same call); tab=source is allowed in Simple mode but fails with invalidState when no source media is selected/open. " +
            "While an interactive modal dialog is open, fails with blockedByDialog without dismissing it. Invalid tab fails with invalidParams.",
            Schema(new Dictionary<string, object?>
            {
                ["tab"] = new Dictionary<string, object?>
                {
                    ["type"] = "string",
                    ["enum"] = new[] { "preview", "script", "source" },
                    ["description"] = "Tab to show; script is unavailable while effective simpleMode is true.",
                },
                ["simpleMode"] = new Dictionary<string, object?>
                {
                    ["type"] = "boolean",
                    ["description"] = "True for Simple mode, false for Advanced mode.",
                },
                ["instanceId"] = InstanceId(),
            })),
    ];

    private static Tool Tool(string name, string description, JsonElement schema) => new()
    {
        Name = name,
        Description = description,
        InputSchema = schema,
    };

    private static Dictionary<string, object?> InstanceId() => new()
    {
        ["type"] = "string",
        ["description"] = InstanceIdDescription,
    };

    private static JsonElement Schema(Dictionary<string, object?>? properties = null, string[]? required = null)
    {
        var body = new Dictionary<string, object?>
        {
            ["type"] = "object",
            ["properties"] = properties ?? new Dictionary<string, object?>(),
            ["additionalProperties"] = false,
        };
        if (required is { Length: > 0 }) body["required"] = required;
        return JsonSerializer.SerializeToElement(body, AutomationProtocol.Json);
    }
}
