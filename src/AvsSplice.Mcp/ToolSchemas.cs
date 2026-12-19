// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Text.Json;
using AvsSplice.Automation.Contracts;
using ModelContextProtocol.Protocol;

namespace AvsSplice.Mcp;

/// <summary>MCP tool definitions for the inspection, presentation, editing and project-control surface.</summary>
public static class AutomationTools
{
    private const string InstanceIdDescription =
        "Target live instance id from list_instances. Resolution order: this per-call instanceId, then the sticky select_instance target, then the sole live instance; " +
        "otherwise calls fail with ambiguousInstance (several live, none selected) or noInstances (none live). " +
        "Sticky selection is kept only in this bridge process and is cleared if that instance disappears. " +
        "Concurrent calls have no client-visible ordering guarantee: call mutating tools sequentially and wait for each result.";

    public static List<Tool> All() =>
    [
        Tool("list_instances",
            "List live AvsSplice instances whose discovery record has a running process and answers the automation pipe. " +
            "Removes discovery records of dead processes as a side effect; does not change editor state. " +
            "Returns instances [{ instanceId, pid, appVersion, protocolVersion, projectPath, projectTitle, startedUtc, default }], selectedInstanceId, defaultInstanceId. " +
            "Per-item default is true only for the bridge's effective target: the live sticky selection, otherwise the sole live instance; with several live and none selected, none is default and defaultInstanceId is null. " +
            "defaultInstanceId is null whenever the bridge has no single effective target, so callers must pass instanceId or call select_instance in that case.",
            Schema()),
        Tool("select_instance",
            "Choose a sticky target app instance for subsequent tool calls in this bridge process. A per-call instanceId still overrides it. " +
            "This is unrelated to timeline item selection (select_items). " +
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
            "The JSON field currentTimeline is the active timeline; problems are for that active timeline. Flushes pending regeneration before answering. " +
            "media.items[].id are the mediaId values accepted by apply_operations (file paths are not accepted as mediaId). " +
            "dirty is conservative: it is true after edits, undo or redo since the last open/new/save and is not recomputed by comparing content to the save point. " +
            "Frame coordinates in timelines[] (items, keyframes[].frame) are timeline frames, the same base used by motion.* and item Start/End from get_state; get_project returns the raw stored model where keyframe frames are item-local (timeline frame - item Start). " +
            "timelines[] includes root and group timelines; addressable timelineId values are \"root\" or a reachable group definition id. Group clips in main[] have isGroup=true, mediaId=\"\", groupId set, and in/out/sourceLength in the group content's local frames; those in/out/sourceLength are not parent-timeline coordinates (use start/end/length for timeline placement). Blank clips have isBlank=true and blankColor. " +
            "media.items[] fields: frameCount is the exact measured intrinsic video frame count (null for audio/images or when unmeasured); frames is the projected clip length in project frames at settings.fps (exact if measured at that fps, otherwise estimated; null for images); measured is true when frames is exact (or always true for images); bitDepth is the probed video bit depth and stays 8 as a placeholder for audio-only files; status/statusIsError are the latest probe/load status text and whether it is an error; audioReplacementId is the replacement media id or null. " +
            "selection is { kind: segment|overlay|text|audio|none, index, id, timelineId, multi[] }; empty selection is kind=\"none\", index=-1, id=null, multi=[]; multi entries use the same shape and primary fields describe the primary selection (or none for multi-only). view.previewMode is \"timeline\" or \"source\". jobs entries (empty until media/export jobs exist) use { jobId, kind, state, progress?, step?, warnings?, result?, error? }. problems entries are { severity, message, description, kind, variable?, group?, timelineId?, itemId? }: message is plain text, description is the script-style prefix including a group label/variable when present, group is the optional group label (not group id), and timelineId/itemId are canonical ids. " +
            "revisions = { projectRevision, viewRevision }: projectRevision bumps on project/history changes, viewRevision on navigation/selection/playhead/view changes (unchanged by no-op view calls). " +
            "Returns { revisions, project, settings, media, timelines, currentTimeline, groupPath, selection, playhead, view, undo, problems, jobs, blockingDialog }.",
            Schema(new Dictionary<string, object?>
            {
                ["include"] = new Dictionary<string, object?>
                {
                    ["type"] = "array",
                    ["items"] = new Dictionary<string, object?> { ["type"] = "string" },
                    ["description"] = "Optional section names to limit payload: revisions, project, settings, media, timelines, currentTimeline, groupPath, selection, playhead, view, undo, problems, jobs, blockingDialog. Names are matched case-insensitively on input only; returned keys are always the canonical lowercase/camelCase names shown here. Omitted or [] returns all sections; revisions is always included; an unknown name fails with invalidParams.",
                },
                ["instanceId"] = InstanceId(),
            })),
        Tool("get_project",
            "Return the full read-only in-memory project model JSON for detailed inspection (keyframes, custom code, group definitions, every item). This is the raw stored model: keyframes[].frame values are relative to their item Start (get_state reports the same keyframes as timeline frames including Start), and CustomCodeStart/CustomCodeEnd and per-item CustomCode are raw strings. Media paths are absolute in-memory paths, so this can differ from saved .avsproj serialization (which stores portable/relative paths); it is not a round-trip input (no tool accepts project JSON for writing). May be large; prefer get_state for compact summaries and media ids.",
            Schema(new Dictionary<string, object?>
            {
                ["instanceId"] = InstanceId(),
            })),
        Tool("describe_operations",
            "Return reference catalog data for the apply_operations operation format; this tool does not execute changes. " +
            "Full mode returns exact schemas, field types, effective defaults, descriptions, enum values and returns plus shared conventions (aliases/outcome ids, time, fps, colors, patch/default rules, timeline targeting, error reason shape, dry-run semantics, custom code scoping, keyframe frame base, category scopes). " +
            "Optional category limits to project, main, overlay, text, audio or motion; optional operation selects one exact operation name (e.g. main.add_group). " +
            "compact=true omits the common block and omits fields and notes properties entirely (keys absent), returning only operation name, category, summary and returns—use it to list the catalog cheaply before requesting a specific operation. Full mode always includes fields for every operation. " +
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
                ["compact"] = new Dictionary<string, object?>
                {
                    ["type"] = "boolean",
                    ["description"] = "If true, omit common conventions and field lists; keep only names, categories, summaries and returns. Default false.",
                },
                ["instanceId"] = InstanceId(),
            })),
        Tool("validate_script",
            "Run structural validation by generating the AviSynth script synchronously without returning its text; this checks generator rules/configuration (missing media, empty group timelines, invalid item ranges, etc.) and does NOT compile or execute AviSynth or custom code—an AviSynth parse/runtime error in custom code only surfaces when capture/render/export actually loads the script. " +
            "IMPORTANT: a successful tool call can still report valid=false with script problems in problems.errors; check valid, not only whether the call succeeded. Envelope errors are reserved for bad params or missing timelines. " +
            "valid is true iff problems.errorCount is 0; frameCount is the validated timeline's length. An empty root timeline validates as valid=true with frameCount=0 (an empty group timeline with group content length 0 reports an empty-group problem). Returns { valid, frameCount, scope, timelineId, problems: { errors, warnings, errorCount, warningCount }, revisions }; problems carry timelineId/itemId when known. " +
            "timelineId is \"root\" (project timeline) or a group id; omitted ALWAYS defaults to \"root\" and does not follow the active group—pass timelineId explicitly for a group. scope is \"project\" for root and \"timeline\" for a group. Fails with invalidParams or timelineNotFound.",
            Schema(new Dictionary<string, object?>
            {
                ["timelineId"] = new Dictionary<string, object?>
                {
                    ["type"] = "string",
                    ["description"] = "\"root\" (project timeline) or a group id. Omitted = \"root\" (not the active timeline).",
                },
                ["instanceId"] = InstanceId(),
            })),
        Tool("get_script",
            "Return generated AviSynth script text with line-based pagination. Returns { text, frameCount, scope, timelineId, offset, limit, totalLines, truncated, problems, revisions }. " +
            "limit in the result is the effective page size: the requested positive limit, or totalLines when unbounded (0/omitted request), even when offset is at EOF. " +
            "timelineId is \"root\" (project timeline) or a group id; omitted ALWAYS defaults to \"root\" and does not follow the active group—pass timelineId explicitly for a group. scope is \"project\" for root and \"timeline\" for a group. " +
            "Group timeline scripts contain project start custom code but not project end custom code; root scripts contain both. Custom code is included verbatim (not compiled). " +
            "An offset at or past totalLines returns empty text with offset clamped to totalLines, limit preserved and truncated=false. Fails with invalidParams or timelineNotFound.",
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
            "If frame is omitted: the default fallback chain is (a) the frame currently displayed in the user's timeline preview when the target is the active timeline and the timeline preview view is open (result fromPresentedPreview=true), else (b) the active timeline's current playhead, else (c) frame 0 for a non-active timeline. 'Presented preview' means the frame already rendered on screen in the preview tab, so capture does not disturb playback/playhead. " +
            "Returns { path, width, height, sourceWidth, sourceHeight, frame, timelineId, fromPresentedPreview, revisions } where width/height are the saved PNG size and sourceWidth/sourceHeight are the native render size. " +
            "maxWidth > 0 downscales the saved PNG (and image) preserving aspect ratio; 0 = native. MCP bridge defaults: 1280 when includeImage=true (to bound image payload), 0/native when includeImage=false (path-only full-resolution artifact); raw protocol default is 0/native. " +
            "includeImage is an MCP-bridge-only transport flag: the raw app protocol has no such parameter and always returns the PNG path; the bridge adds an image content block of the same saved PNG when includeImage=true (default true). " +
            "Fails with timelineNotFound, scriptError, noFrames, invalidParams or captureFailed.",
            Schema(new Dictionary<string, object?>
            {
                ["frame"] = new Dictionary<string, object?>
                {
                    ["type"] = "integer",
                    ["minimum"] = 0,
                    ["description"] = "Zero-based frame index in the target timeline (group-local for groups); omit for presented-preview/playhead/frame-0 fallback chain described above. Out-of-range fails.",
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
                    ["description"] = "Maximum saved PNG width (aspect preserved); 0 = native. Bridge defaults: 1280 with includeImage=true, 0/native with includeImage=false; pass explicitly to decouple from transport.",
                },
                ["includeImage"] = new Dictionary<string, object?>
                {
                    ["type"] = "boolean",
                    ["description"] = "MCP-bridge-only transport flag: return an MCP image content block of the saved PNG as well as the JSON result. Default true. Not part of the raw app protocol.",
                },
                ["instanceId"] = InstanceId(),
            })),
        Tool("set_view",
            "Switch presentation only: tab (preview/script/source) and/or simpleMode boolean; does not edit the project or create undo history. At least one of tab or simpleMode is required (neither fails with invalidParams). " +
            "Returns { tab, simpleMode, revisions } after applying changes. Effective simple mode is simpleMode when supplied, otherwise the current Simple mode. " +
            "Side effects: simpleMode=true while Script is shown switches to preview; changing simpleMode may therefore change the resulting tab, reported in the returned tab. " +
            "tab=script fails with invalidState while effective simple mode is true (pass simpleMode=false in the same call). " +
            "tab=source reveals the source viewer for the media currently selected in the media bin, or the already-open source if none is selected; set_view does not open/select media itself, so it fails with invalidState when neither exists. It is allowed in Simple mode. " +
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
        Tool("apply_operations",
            "Apply an ordered list of operations as one transaction/undo step and refresh UI, preview and script like a user edit. Call mutating tools sequentially and wait for each result; parallel calls have no ordering guarantee. " +
            "Each operation is a flat object { op, as?, timelineId?, ...fields } using the catalog returned by describe_operations. " +
            "Optional timelineId sets the default target timeline for timeline-targeted operations that omit per-op timelineId; omitted = active timeline at call time. project.update_settings and project.update_custom_code are project-wide and reject timelineId; timelineId (batch or per-operation) is literal only and a value starting with '$' fails with invalidParams (alias not resolved). " +
            "Aliases: create operations only (main.add_media, main.add_blank, main.add_group, main.split, overlay.add_media, overlay.add_box, overlay.add_blur, text.add, audio.add) may set as: \"name\"; unique identifier, batch-scoped; later operations resolve \"$name\" only in id reference fields (segmentId, overlayId, textId, audioId, mediaId, maskMediaId, segmentIds, overlayIds, textIds, audioIds), never timelineId. Updates/deletes cannot define aliases. An alias binds to the created primary item id: main.add_group binds the new group clip segment id (not the group definition id, returned as operations[].groupId). " +
            "mediaId values are bin ids from get_state.media.items[].id, not file paths. " +
            "On success returns { revisions, dryRun, label, createdIds, changedIds, deletedIds, operations, warnings, problems }. " +
            "atomic defaults to true: any failure rolls back the whole batch, leaves the project and undo history unchanged, and returns operationFailed with details { index, op, reason, message, partial: false, outcomes }. " +
            "atomic=false stops at the first failure and commits operations already completed as one undo step, returning operationFailed with partial: true and outcomes. " +
            "dryRun defaults to false; true executes against a throwaway clone and returns predicted ids/outcomes/warnings/problems with dryRun=true without changing the project or undo history. Predicted ids are not committed. " +
            "ifRevision is an optional projectRevision guard: if it differs from the current projectRevision the call fails with revisionMismatch and details { ifRevision, projectRevision, viewRevision }. " +
            "Error precedence: envelope errors cover bad tool params, missing batch default timeline, blocked dialog and revision mismatch; errors while executing an individual operation are wrapped as operationFailed with details.index, details.op and details.reason (always present: invalidParams for bad/missing/unknown fields, out-of-range frames and missing referenced ids; invalidState for unmet preconditions such as ungroup refusal, static motion item or duplicate keyframe; also timelineNotFound, formatPending, unknownOperation). " +
            "Fails with blockedByDialog while a modal dialog is open, and with timelineNotFound, invalidParams or operationFailed.",
            Schema(new Dictionary<string, object?>
            {
                ["operations"] = new Dictionary<string, object?>
                {
                    ["type"] = "array",
                    ["items"] = new Dictionary<string, object?> { ["type"] = "object" },
                    ["description"] = "Ordered operations; each object has op (required) plus optional as (create operations only) and timelineId (not project.update_settings or project.update_custom_code) and operation-specific fields from describe_operations.",
                },
                ["timelineId"] = new Dictionary<string, object?>
                {
                    ["type"] = "string",
                    ["description"] = "Default target timeline for operations that omit timelineId: \"root\" or a group id. Omitted = current active timeline.",
                },
                ["label"] = new Dictionary<string, object?>
                {
                    ["type"] = "string",
                    ["description"] = "Undo history label for the batch; omitted generates a summary label.",
                },
                ["atomic"] = new Dictionary<string, object?>
                {
                    ["type"] = "boolean",
                    ["description"] = "Rollback the whole batch on any failure. Default true.",
                },
                ["dryRun"] = new Dictionary<string, object?>
                {
                    ["type"] = "boolean",
                    ["description"] = "Validate and predict against a clone without changing the project or undo history. Default false.",
                },
                ["ifRevision"] = new Dictionary<string, object?>
                {
                    ["type"] = "integer",
                    ["minimum"] = 0,
                    ["description"] = "Optional projectRevision guard; fail with revisionMismatch if the project changed.",
                },
                ["instanceId"] = InstanceId(),
            }, ["operations"])),
        Tool("undo",
            "Undo one step using normal undo history and restore its saved view context like the app. Restoring view context sets the undo step's timeline/group path, playhead, selection and zoom/scroll, so it can change the active group timeline (currentTimeline/groupPath); viewRevision changes with that restoration while projectRevision changes for the undo itself (a project edit). Does not add an undo step; view-only tools (select_items, set_playhead, set_view, dry runs) never create history. Returns { label, undo: { canUndo, canRedo, undoLabel, redoLabel }, revisions } where label is the label of the undone step and undo is the remaining history state. " +
            "Optional ifRevision is a projectRevision guard like apply_operations: stale revision fails with revisionMismatch and details { ifRevision, projectRevision, viewRevision } without undoing. " +
            "Fails with invalidState when nothing can be undone or blockedByDialog while a modal dialog is open.",
            Schema(new Dictionary<string, object?>
            {
                ["ifRevision"] = new Dictionary<string, object?>
                {
                    ["type"] = "integer",
                    ["minimum"] = 0,
                    ["description"] = "Optional projectRevision guard; fail with revisionMismatch if the project changed.",
                },
                ["instanceId"] = InstanceId(),
            })),
        Tool("redo",
            "Redo one step using normal redo history and restore its saved view context like the app. Restoring view context sets the redo step's timeline/group path, playhead, selection and zoom/scroll, so it can change the active group timeline (currentTimeline/groupPath); viewRevision changes with that restoration while projectRevision changes for the redo itself (a project edit). Does not add an undo step; view-only tools (select_items, set_playhead, set_view, dry runs) never create history. Returns { label, undo: { canUndo, canRedo, undoLabel, redoLabel }, revisions } where label is the label of the redone step and undo is the remaining history state. " +
            "Optional ifRevision is a projectRevision guard like apply_operations: stale revision fails with revisionMismatch and details { ifRevision, projectRevision, viewRevision } without redoing. " +
            "Fails with invalidState when nothing can be redone or blockedByDialog while a modal dialog is open.",
            Schema(new Dictionary<string, object?>
            {
                ["ifRevision"] = new Dictionary<string, object?>
                {
                    ["type"] = "integer",
                    ["minimum"] = 0,
                    ["description"] = "Optional projectRevision guard; fail with revisionMismatch if the project changed.",
                },
                ["instanceId"] = InstanceId(),
            })),
        Tool("select_items",
            "Set timeline item selection on the active timeline or on timelineId. Does NOT change the target app instance (use select_instance) and does NOT select media-bin items. " +
            "IMPORTANT navigation side effect: passing timelineId different from get_state.currentTimeline navigates the editor to that timeline, changing currentTimeline/groupPath/preview for subsequent calls that omit timelineId. " +
            "items entries are { kind, index } or { kind, id } where kind is segment, overlay, text or audio; provide exactly one of index/id. " +
            "clear and additive combine: clear=true first clears the existing selection (and omitted/empty items with clear=true leaves everything cleared), additive=true keeps the existing selection and adds the requested items, while clear=true plus additive=true clears first and then builds a selection from items (clear wins over additive). Both false/omitted replace selection with items (empty items with both false is a no-op). " +
            "Navigation side effect details: when timelineId differs from the active timeline, the editor switches to that path, resets the playhead to frame 0 and fits the view (unlike open_group, it does NOT map the playhead through group clips); selecting on the current timeline does not move the playhead. " +
            "Returns { selection, revisions }. A no-op call that leaves selection and active timeline unchanged does not bump viewRevision. " +
            "Fails with itemNotFound, timelineNotFound, invalidParams or blockedByDialog.",
            Schema(new Dictionary<string, object?>
            {
                ["items"] = new Dictionary<string, object?>
                {
                    ["type"] = "array",
                    ["items"] = new Dictionary<string, object?>
                    {
                        ["type"] = "object",
                        ["properties"] = new Dictionary<string, object?>
                        {
                            ["kind"] = new Dictionary<string, object?>
                            {
                                ["type"] = "string",
                                ["enum"] = new[] { "segment", "overlay", "text", "audio" },
                            },
                            ["index"] = new Dictionary<string, object?> { ["type"] = "integer", ["minimum"] = 0 },
                            ["id"] = new Dictionary<string, object?> { ["type"] = "string" },
                        },
                        ["required"] = new[] { "kind" },
                        ["additionalProperties"] = false,
                    },
                    ["description"] = "Items to select.",
                },
                ["clear"] = new Dictionary<string, object?>
                {
                    ["type"] = "boolean",
                    ["description"] = "Clear existing selection before applying items; true alone clears selection.",
                },
                ["additive"] = new Dictionary<string, object?>
                {
                    ["type"] = "boolean",
                    ["description"] = "Keep existing selection and add items; implies multi-selection when more than one item is selected.",
                },
                ["timelineId"] = new Dictionary<string, object?>
                {
                    ["type"] = "string",
                    ["description"] = "Target timeline (\"root\" or group id); omitted = current active timeline.",
                },
                ["instanceId"] = InstanceId(),
            })),
        Tool("set_playhead",
            "Set the active timeline's playhead frame (clamped to the timeline like user navigation). Acts only on the active timeline and does not accept timelineId; call select_items with timelineId first to navigate to a group timeline. Does not create undo history. " +
            "Returns { playhead: { frame, timelineId, timelineLength }, revisions }. A no-op (same clamped frame while the preview tab is already active) leaves viewRevision unchanged; changing the frame or switching from script/source tab to preview bumps viewRevision. Fails with invalidParams or blockedByDialog.",
            Schema(new Dictionary<string, object?>
            {
                ["frame"] = new Dictionary<string, object?>
                {
                    ["type"] = "integer",
                    ["minimum"] = 0,
                    ["description"] = "Zero-based frame on the current timeline; clamped to the timeline length.",
                },
                ["instanceId"] = InstanceId(),
            }, ["frame"])),
        Tool("open_group",
            "Open a group timeline in the editor. Provide exactly one of groupId or segmentId (providing both or neither fails with invalidParams). " +
            "groupId must identify a group definition reachable from the project timeline by a unique path across nested group clips; it opens that path and maps the playhead through each group clip like the app. Duplicate references (the same group definition used by more than one clip) fail with invalidState, so open by segmentId on the parent timeline instead. Unknown/unreachable groupId fails with timelineNotFound. " +
            "segmentId must be a group clip on the CURRENT active timeline (use get_state.currentTimeline); it opens that clip's group at the mapped local playhead. Non-group clips and missing definitions fail with invalidState; an unknown segment fails with itemNotFound. It is allowed in Simple mode. " +
            "Playhead mapping follows the app: opening maps the parent playhead (clamped into the group clip's timeline span) through the clip's trim, speed and loop into group-local frame coordinates, then clamps to the group content length (empty group -> frame 0). Opening fits the group timeline into the view; closing maps the group playhead back into the loop occurrence last viewed and restores the parent's saved zoom/scroll (or fits parent if no saved view exists). " +
            "Returns { currentTimeline, groupPath, playhead: { frame, timelineId, timelineLength }, revisions }. Opening the already-current path is a no-op and does not bump viewRevision. Fails with blockedByDialog while a modal dialog is open.",
            Schema(new Dictionary<string, object?>
            {
                ["groupId"] = new Dictionary<string, object?>
                {
                    ["type"] = "string",
                    ["description"] = "Group id to open by unique path from the project timeline; mutually exclusive with segmentId.",
                },
                ["segmentId"] = new Dictionary<string, object?>
                {
                    ["type"] = "string",
                    ["description"] = "Group clip id on the current active timeline; mutually exclusive with groupId.",
                },
                ["instanceId"] = InstanceId(),
            })),
        Tool("close_group",
            "Close the currently open group timeline in the editor. all=false (default) closes one level (to the parent); all=true returns to the project timeline (root). Closing when already at root is a no-op. It is allowed in Simple mode. " +
            "Follows the app's playhead mapping for each closed level: local frame maps through the group clip's trim/speed/loop back into the parent clip span (clamped to the clip; fast clips settle on the nearest representable frame, and a parent playhead that was outside the group clip before opening is not restored—it maps the clamp end of that clip). Restores the saved parent zoom/scroll, or fits the parent if no saved view exists. " +
            "Returns { currentTimeline, groupPath, playhead: { frame, timelineId, timelineLength }, revisions }. A no-op at root does not bump viewRevision. Fails with blockedByDialog while a modal dialog is open.",
            Schema(new Dictionary<string, object?>
            {
                ["all"] = new Dictionary<string, object?>
                {
                    ["type"] = "boolean",
                    ["description"] = "True returns to the project timeline; false/omitted closes only the current group level. Default false.",
                },
                ["instanceId"] = InstanceId(),
            })),
        Tool("project_new",
            "Replace the live project with a new empty project and clear undo history. If the current project has unsaved changes it fails with projectDirty unless discardUnsaved=true. " +
            "Optional settings is a ProjectSettings patch (width, height, fps, pixelType, previewInYv24, sourceLoader, audioRate, audioChannels, fit, borderColor, resizer, defaultImageFrames); omitted uses built-in app defaults (Tools.DefaultProjectSettings: built-in width/height/fps/etc plus the remembered source-loader preference when that plugin is available), NOT the current project's settings. " +
            "Returns { project, scriptPath, warnings, revisions }; formatPending is false for the new project. Fails with invalidParams, projectDirty or blockedByDialog.",
            Schema(new Dictionary<string, object?>
            {
                ["settings"] = new Dictionary<string, object?>
                {
                    ["type"] = "object",
                    ["description"] = "Optional ProjectSettings patch; omitted fields use default project settings.",
                },
                ["discardUnsaved"] = new Dictionary<string, object?>
                {
                    ["type"] = "boolean",
                    ["description"] = "Required true when the current project is dirty.",
                },
                ["instanceId"] = InstanceId(),
            })),
        Tool("project_open",
            "Open an .avsproj file by absolute path. If the current project has unsaved changes it fails with projectDirty unless discardUnsaved=true. " +
            "Returns { project, scriptPath, warnings, revisions }; warnings list missing media files; background media measurement continues visibly through state. " +
            "Fails with invalidParams, fileNotFound, projectLoadFailed, projectDirty or blockedByDialog.",
            Schema(new Dictionary<string, object?>
            {
                ["path"] = new Dictionary<string, object?>
                {
                    ["type"] = "string",
                    ["description"] = "Absolute path to the .avsproj file.",
                },
                ["discardUnsaved"] = new Dictionary<string, object?>
                {
                    ["type"] = "boolean",
                    ["description"] = "Required true when the current project is dirty.",
                },
                ["instanceId"] = InstanceId(),
            }, ["path"])),
        Tool("project_save",
            "Save the current project to its existing .avsproj path and write its sibling .avs script like normal Save; clears dirty and updates the save point. Returns { project, scriptPath, warnings, revisions }. " +
            "The imported-source safety guard applies to project_save and project_save_as: refuses (invalidState) when the sibling .avs path is an imported .avs script source in this project. " +
            "Fails with invalidState when untitled (use project_save_as), operationFailed on I/O errors, or blockedByDialog.",
            Schema(new Dictionary<string, object?>
            {
                ["instanceId"] = InstanceId(),
            })),
        Tool("project_save_as",
            "Save the current project to path and write its sibling .avs script; clears dirty and updates the save point. " +
            "Refuses an existing .avsproj target unless overwrite=true (targetExists). The sibling .avs is overwritten when saving unless it is an imported script source in this project, which both project_save and project_save_as refuse with invalidState even when overwrite=true (overwrite only authorizes replacing the .avsproj target). " +
            "Returns { project, scriptPath, warnings, revisions }. Fails with invalidParams, targetExists, invalidState, operationFailed or blockedByDialog.",
            Schema(new Dictionary<string, object?>
            {
                ["path"] = new Dictionary<string, object?>
                {
                    ["type"] = "string",
                    ["description"] = "Destination .avsproj path.",
                },
                ["overwrite"] = new Dictionary<string, object?>
                {
                    ["type"] = "boolean",
                    ["description"] = "Allow replacing an existing .avsproj file. Default false.",
                },
                ["instanceId"] = InstanceId(),
            }, ["path"])),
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
