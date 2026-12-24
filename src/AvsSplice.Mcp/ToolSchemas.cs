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
        "Target live instance id from list_instances (resolution order: this value, sticky select_instance target, then sole live instance; else ambiguousInstance/noInstances). Call mutating tools sequentially.";

    public static List<Tool> All() =>
    [
        Tool("list_instances",
            "List live AvsSplice instances whose discovery record has a running process and answers the automation pipe. " +
            "Removes discovery records of dead processes as a side effect; does not change editor state. " +
            "Returns instances [{ instanceId, pid, appVersion, protocolVersion, projectPath, projectTitle, startedUtc, default }], selectedInstanceId, defaultInstanceId. " +
            "projectPath is null until the project has been saved or opened as an .avsproj on disk (untitled projects show projectTitle \"Untitled\"). " +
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
            "Read compact live editor state: revisions, project { path, title, dirty, formatPending }, settings, media summary, all timelines/items with computed main-track layout, " +
            "current timeline and group path, selection, playhead, view tab/mode, undo/redo labels, script problems, jobs, blocking dialog. " +
            "project.path is null while the project is untitled (no .avsproj exists on disk yet, e.g. after project_new or before the first project_save_as) and non-null after open/save. " +
            "Relative-path tools (media_import, media_relink, export_start, analyze_beats outputPath) resolve against the folder containing project.path when it is set; while project.path is null they resolve against the first media-bin item's folder if the bin is non-empty, otherwise the app process current directory (never the MCP client's working directory). The untitled base can therefore change after the first media import; prefer absolute paths while untitled. " +
            "The JSON field currentTimeline is the active timeline; problems are for that active timeline. Flushes pending regeneration before answering. " +
            "media.items[].id are the mediaId values accepted by apply_operations (file paths are not accepted as mediaId). " +
            "dirty is conservative: it is true after edits, undo or redo since the last open/new/save and is not recomputed by comparing content to the save point. " +
            "Frame coordinates in timelines[] (items, keyframes[].frame) are timeline frames, the same base used by motion.* and item Start/End from get_state; get_project returns the raw stored model where keyframe frames are item-local (timeline frame - item Start). " +
            "timelines[] includes root and group timelines; addressable timelineId values are \"root\" or a reachable group definition id. Group clips in main[] have isGroup=true, mediaId=\"\", groupId set, and in/out/sourceLength in the group content's local frames; those in/out/sourceLength are not parent-timeline coordinates (use start/end/length for timeline placement). Blank clips have isBlank=true and blankColor. " +
            "media.items[] fields: id/path/fileName/kind are the bin item identity; exists reports whether the file currently exists on disk (checked live); isScript is true for a video bin item whose path is an .avs script; container, durationSeconds, hasVideo, hasAudio, width, height, fps, pixelFormat, bitDepth, isVariableFrameRate, audioRate and audioChannels are source probe info (video-only fields including bitDepth are null unless hasVideo is true; audio fields are null unless hasAudio is true; durationSeconds is the source probe duration in seconds from ffprobe, independent of project fps and frameCount, and is null when not probed/zero); frameCount is the exact measured normalized video length in project frames (stored at the fps it was measured at, normally settings.fps; ordinary video loads at project fps by timestamp, so a 25 fps source in a 60 fps project counts 60 fps frames and NOT the source file's native-fps frame count—use fps and durationSeconds for source timing; null for audio/images or when unmeasured, and after an fps change it may still hold a previous-fps measurement while measured is false); frames is the projected clip length in project frames at the current settings.fps (equal to frameCount when measured is true at that fps, otherwise a duration-based estimate; null for images); measured is true when frames is exact (or always true for images); status/statusIsError are the latest probe/load status text and whether it is an error (get_state has no item error field; job result items additionally carry error? when measurement/status failed and their info uses the same null rules); audioReplacementId is the replacement media id or null. " +
            "selection is { kind: segment|overlay|text|audio|none, index, id, timelineId, multi[] }; empty selection is kind=\"none\", index=-1, id=null, multi=[]; multi entries use the same shape and primary fields describe the primary selection (or none for multi-only). view.previewMode is \"timeline\" or \"source\". jobs[] lists currently active (queued/running) jobs only; query completed/failed/cancelled jobs with job_status. Each active job uses { jobId, kind, state, progress?, step?, warnings?, result?, error? } (progress is 0..1; terminal jobs use progress 1 and step Done/Failed/Cancelled; active jobs omit result/error; get_state does not list retained terminal jobs). blockingDialog is null unless a modal dialog currently blocks the main window, in which case it is { kind, title } where kind is wpfDialog, nativeDialog, window or modal and title is the dialog caption (no message/button list is exposed; non-modal windows such as Export are not blocking dialogs and no tool can dismiss a blocking dialog). problems is { errors, warnings, errorCount, warningCount } where each entry in errors/warnings is { severity, message, description, kind, variable?, group?, timelineId?, itemId? }: message is plain text, description is the script-style prefix including a group label/variable when present, group is the optional group label (not group id), and timelineId/itemId are canonical ids. " +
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
            "Return { project, revisions } containing the full read-only in-memory project model JSON for detailed inspection (keyframes, custom code, group definitions, every item). This is the raw stored model: keyframes[].frame values are relative to their item Start (get_state reports the same keyframes as timeline frames including Start), and CustomCodeStart/CustomCodeEnd and per-item CustomCode are raw strings. Media paths are absolute in-memory paths, so this can differ from saved .avsproj serialization (which stores portable/relative paths); it is not a round-trip input (no tool accepts project JSON for writing). May be large; prefer get_state for compact summaries and media ids.",
            Schema(new Dictionary<string, object?>
            {
                ["instanceId"] = InstanceId(),
            })),
        Tool("describe_operations",
            "Return reference catalog data for the apply_operations operation format; this tool does not execute changes. " +
            "Full mode returns exact schemas, field types, nested object properties (for patch, transition, crop), effective defaults, descriptions, enum values and returns. It also returns the shared common conventions block (aliases/outcome ids, composition/layering order, case-insensitive enum matching, time, fps, colors, patch/default rules, timeline targeting, audio level semantics, error reason shape, dry-run semantics, custom code scoping, keyframe frame base, category scopes) for catalog/all and category queries, but a single-operation query omits common by default because it is identical every time; pass includeCommon:true to force it or includeCommon:false to omit it from category/all queries. " +
            "Optional category limits to project, main, overlay, text, audio or motion; optional operation selects one exact operation name (e.g. main.add_group). " +
            "compact=true omits the common block and omits fields and notes properties entirely (keys absent), returning only operation name, category, summary and returns—use it to list the catalog cheaply before requesting a specific operation. Full mode always includes fields for every operation. " +
            "To inspect one operation in full mode, pass operation:'<name>' (e.g. operation \"main.add_group\" with default includeCommon omits common and returns that operation's complete field schema and notes only). " +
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
                ["includeCommon"] = new Dictionary<string, object?>
                {
                    ["type"] = "boolean",
                    ["description"] = "Full mode only: include/omit the shared common conventions block while keeping fields and notes. Default true for catalog/all and category queries, false when operation is specified. Ignored when compact=true.",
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
            "Return generated AviSynth script text with line-based pagination. Returns { text, frameCount, scope, timelineId, offset, limit, totalLines, truncated, problems: { errors, warnings, errorCount, warningCount }, revisions }. " +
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
            "main.split_by_scene runs an ffmpeg scene-change scan over the clip's trimmed source range and blocks the call until scanning and the split complete (no job to poll); threshold defaults to 0.3 (lower = more sensitive). " +
            "Optional timelineId sets the default target timeline for timeline-targeted operations that omit per-op timelineId; omitted = active timeline at call time. project.update_settings and project.update_custom_code are project-wide and reject timelineId; timelineId (batch or per-operation) is literal only and a value starting with '$' fails with invalidParams (alias not resolved). " +
            "Aliases: create operations only (main.add_media, main.add_blank, main.add_group, main.split, overlay.add_media, overlay.add_box, overlay.add_blur, text.add, audio.add) may set as: \"name\"; unique identifier, batch-scoped; later operations resolve \"$name\" only in timeline item id reference fields (segmentId, overlayId, textId, audioId, itemId, segmentIds, overlayIds, textIds, audioIds), never timelineId or mediaId/maskMediaId. Updates/deletes cannot define aliases. An alias binds to the created primary item id: main.add_group binds the new group clip segment id (not the group definition id, returned as operations[].groupId). " +
            "mediaId values are bin ids from get_state.media.items[].id, not file paths. " +
            "On success returns { revisions, dryRun, label, createdIds, changedIds, deletedIds, operations, warnings, problems } where problems is for the active timeline. Empty/whitespace label fails invalidParams. " +
            "atomic defaults to true: any failure rolls back the whole batch, leaves the project and undo history unchanged, and returns operationFailed with details { index, op, reason, message, partial: false, outcomes }. " +
            "atomic=false stops at the first failure and commits operations already completed as one undo step, returning operationFailed with partial: true and outcomes (updated revisions are not included in the error details; call get_state if needed). " +
            "dryRun defaults to false; true executes against a throwaway clone and returns predicted ids/outcomes/warnings/problems with dryRun=true without changing the project or undo history. Predicted ids are not committed. " +
            "ifRevision is an optional projectRevision guard: if it differs from the current projectRevision the call fails with revisionMismatch and details { ifRevision, projectRevision, viewRevision }. " +
            "Error precedence: envelope errors cover bad tool params (including an empty operations array), missing batch default timeline, blocked dialog and revision mismatch; errors while executing an individual operation are wrapped as operationFailed with details.index, details.op and details.reason (always present: invalidParams for bad/missing/unknown fields, out-of-range frames and missing referenced ids; invalidState for unmet preconditions such as ungroup refusal, static motion item or duplicate keyframe; also timelineNotFound, formatPending, unknownOperation). " +
            "Fails with blockedByDialog while a modal dialog is open, and with timelineNotFound, invalidParams or operationFailed.",
            Schema(new Dictionary<string, object?>
            {
                ["operations"] = new Dictionary<string, object?>
                {
                    ["type"] = "array",
                    ["items"] = new Dictionary<string, object?> { ["type"] = "object" },
                    ["minItems"] = 1,
                    ["description"] = "Non-empty ordered list of operations; each object has op (required) plus optional as (create operations only) and timelineId (not project.update_settings or project.update_custom_code) and operation-specific fields from describe_operations.",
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
            "items entries are { kind, index } or { kind, id } where kind is segment, overlay, text or audio; provide exactly one of index (0-based in timelines[].main/overlays/texts/audio) or id. " +
            "clear and additive combine: clear=true first clears the existing selection (and omitted/empty items with clear=true leaves everything cleared), additive=true keeps the existing selection and adds the requested items (empty/omitted items with additive=true is a no-op), while clear=true plus additive=true clears first and then builds a selection from items (clear wins over additive). Both false/omitted replace selection with items; empty/omitted items with both false/omitted fails invalidParams (pass clear=true to clear selection). " +
            "Navigation side effect details: when timelineId differs from the active timeline, the editor switches to that path (for a group referenced by multiple clips, the first reachable path from root), resets the playhead to frame 0 and fits the view (unlike open_group, it does NOT map the playhead through group clips); selecting on the current timeline does not move the playhead. " +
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
            "Set the active timeline's playhead frame (clamped to 0..max(0, timelineLength - 1) like user navigation) and switch to the preview tab if script or source is currently shown. Acts only on the active timeline and does not accept timelineId; call open_group or select_items with timelineId first to navigate to a group timeline. Does not create undo history. " +
            "Returns { playhead: { frame, timelineId, timelineLength }, revisions }. A no-op (same clamped frame while the preview tab is already active) leaves viewRevision unchanged; changing the frame or switching from script/source tab to preview bumps viewRevision. Fails with invalidParams or blockedByDialog.",
            Schema(new Dictionary<string, object?>
            {
                ["frame"] = new Dictionary<string, object?>
                {
                    ["type"] = "integer",
                    ["minimum"] = 0,
                    ["description"] = "Zero-based frame on the current timeline; clamped to 0..max(0, timelineLength - 1).",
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
            "Replace the live project with a new empty project and clear undo history; the new project is untitled (project.path and scriptPath are null) until saved with project_save_as. If the current project has unsaved changes it fails with projectDirty unless discardUnsaved=true. " +
            "Optional settings is a ProjectSettings patch (width, height, fps, pixelType, previewInYv24, sourceLoader, audioRate, audioChannels, fit, borderColor, resizer, defaultImageFrames; see describe_operations(operation:\"project.update_settings\") for field formats, ranges and enum values); omitted uses built-in app defaults plus the remembered source-loader preference when that plugin is available, NOT the current project's settings. " +
            "The jobs registry is app-session-wide, not per project: a running export continues against its composition snapshot after project replacement and remains listed by get_state.jobs/job_status/job_cancel; active media jobs fail with invalidState because their project/item no longer exists. " +
            "Optional matchFirstClip=true enables the same 'Match the first clip' pending-format mode as the UI New Project checkbox: the returned project has formatPending:true (settings may still be supplied to seed initial defaults until matched), timeline-mutating operations fail with formatPending until a video establishes the format or project.update_settings is called, and the first successfully imported video in media_import sets width/height (rounded down to even), fps (when valid and not VFR), audioRate (44.1/48 kHz) and audioChannels (mono/stereo), leaving pixel type unchanged. Default matchFirstClip=false returns formatPending:false: built-in defaults apply unless settings supplies overrides, and importing a video later will NOT auto-change the project format. If matchFirstClip is false and you want a project to match a clip, pass known format fields in settings here, or after media_import read the completed job's items[].info and call project.update_settings with that same match-first-clip transform before adding timeline items. " +
            "Returns { project, scriptPath, warnings, revisions }; check project.formatPending. Fails with invalidParams, projectDirty or blockedByDialog.",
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
                ["matchFirstClip"] = new Dictionary<string, object?>
                {
                    ["type"] = "boolean",
                    ["description"] = "Enable the app's Match the first clip pending-format mode (formatPending:true); the first imported video sets project size/fps/audio format. Default false.",
                },
                ["instanceId"] = InstanceId(),
            })),
        Tool("project_open",
            "Open an .avsproj file by absolute path. If the current project has unsaved changes it fails with projectDirty unless discardUnsaved=true. " +
            "A running export continues against its old composition snapshot after project replacement (app-session-wide jobs registry); active media jobs fail with invalidState. " +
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
            "Save the current project to path (must end with .avsproj; not auto-appended) and write its sibling .avs script; clears dirty and updates the save point. Prefer an absolute path (a relative path resolves against the app process current directory, not the project/media working directory). " +
            "Refuses an existing .avsproj target unless overwrite=true (targetExists). The sibling .avs is overwritten when saving unless it is an imported script source in this project, which both project_save and project_save_as refuse with invalidState even when overwrite=true (overwrite only authorizes replacing the .avsproj target). " +
            "Returns { project, scriptPath, warnings, revisions }. Fails with invalidParams, targetExists, invalidState, operationFailed or blockedByDialog.",
            Schema(new Dictionary<string, object?>
            {
                ["path"] = new Dictionary<string, object?>
                {
                    ["type"] = "string",
                    ["description"] = "Destination .avsproj path (prefer absolute; must end with .avsproj).",
                },
                ["overwrite"] = new Dictionary<string, object?>
                {
                    ["type"] = "boolean",
                    ["description"] = "Allow replacing an existing .avsproj file. Default false.",
                },
                ["instanceId"] = InstanceId(),
            }, ["path"])),
        Tool("media_import",
            "Import one or more media files into the media bin by path, matching the normal Import media behaviour. Asynchronous job tool: a normal call returns ok:true with a job object { jobId, kind:mediaImport, state, progress?, step?, warnings?, result?, error? }. ok:true is only envelope success and isError is not set for job failures: always inspect job.state and, when state is failed, job.error.code/message/details; state failed or cancelled means the import did not succeed even though ok is true. Envelope errors (ok:false) are only argument/setup failures (invalidParams, blockedByDialog, revisionMismatch, itemNotFound) or invalidState when the project is replaced while the job runs; per-path/import failures are job states. Optional waitSeconds (default 15) waits up to that many seconds for completion; 0 returns immediately and callers must poll job_status until state is terminal. " +
            "Relative paths resolve against the project working directory: the folder containing project.path when the project has an .avsproj on disk; when untitled (project.path null) the first media-bin item's folder if the bin is non-empty, otherwise the app process current directory—never the MCP client's working directory. The untitled base can change after the first media import, so prefer absolute paths while untitled. Paths already in the bin are reused without adding a duplicate (normalized absolute path compared case-insensitively); re-importing an unmeasured existing item also measures it. Empty/whitespace paths or an empty paths array fail invalidParams; a directory path is treated as a missing file (warning, omitted). An .avsi script library is refused with a warning (not added). An .avs script is executed through AviSynth as a video item (isScript:true, kind video, container AviSynth, exact measured normalized frame count; import returns its video frames and audio if present); this project's own generated script is refused. " +
            "When formatPending is true (enabled by project_new(matchFirstClip:true), or in a user-created UI project with Match the first clip selected), the first successfully probed/added item whose kind is video (including an .avs script; missing/audio/image entries and probe failures are skipped) sets the project format via the app's match-first-clip rule (project width/height rounded down to even, fps when valid and not VFR, audio rate for 44.1/48 kHz and channels for mono/stereo; pixel type unchanged) and clears formatPending. IMPORTANT: a default project_new (matchFirstClip omitted/false) has formatPending:false and media_import never changes its format. If you did not enable matchFirstClip and want the project to match its first imported clip, read the completed job's items[].info and call project.update_settings with width, height, fps (when not VFR), audioRate and audioChannels following that same match-first-clip rule before adding timeline clips; otherwise the built-in/requested project format stays in place. " +
            "The job runs ffprobe and media measurement so a completed result has { mediaIds, items, warnings } where items are { mediaId, path, fileName, kind, frameCount, frames, measured, status?, statusIsError, error?, info? } and info is { container, durationSeconds, hasVideo, hasAudio, videoCodec, audioCodec, width, height, fps, pixelFormat, bitDepth, isVariableFrameRate, hasAlpha, isFullRange, colorMatrix, audioRate, audioChannels } with null for fields not applicable to the kind. Newly added items create undo steps (\"Import media\" per added item). Item frameCount/frames/measured use the same semantics as get_state.media.items[]: frameCount is the exact measured normalized project-frame length (not the source file's native-fps frame count; info.fps and info.durationSeconds are source probe values), frames is the projected clip length in project frames and equals frameCount when measured is true, otherwise it is estimated. Per-path refusals or failures become warnings and item status/error fields instead of dialogs: missing files are omitted from items (not added to the bin), while a file ffprobe can parse but AviSynth cannot load/measure is still added with its guessed kind (e.g. video for a text file), measured:false, statusIsError:true, status/error describing the failure and a warning; mixed valid+missing completes with the valid items. If no item could be added/returned the job fails with state failed, error.code operationFailed, error.message naming the first warning and error.details.warnings listing all warnings. LSMASHSource/FFMS-style index files (e.g. .lwi) may be created beside media during probing/measurement and are not removed by media_remove. " +
            "Use get_state for bin state after completion; ok:true on the tool call does not mean the job succeeded (state failed or cancelled is a failed import).",
            Schema(new Dictionary<string, object?>
            {
                ["paths"] = new Dictionary<string, object?>
                {
                    ["type"] = "array",
                    ["items"] = new Dictionary<string, object?> { ["type"] = "string" },
                    ["minItems"] = 1,
                    ["description"] = "Media file paths to import (absolute, or relative to the project working directory; see the tool description for the untitled fallback).",
                },
                ["waitSeconds"] = new Dictionary<string, object?>
                {
                    ["type"] = "number",
                    ["minimum"] = 0,
                    ["description"] = "Seconds to wait for the job to finish before returning its state. Default 15; 0 returns immediately.",
                },
                ["instanceId"] = InstanceId(),
            }, ["paths"])),
        Tool("media_refresh",
            "Asynchronous job tool: re-probe and re-measure an existing media item at its current path, matching Reload media info. Returns ok:true with job kind mediaRefresh (default waitSeconds 15; 0 returns immediately); ok:true/isError do not indicate work success, so inspect job.state and job.error.code when state is failed or cancelled. " +
            "When the file's probe/metadata or timing changed (or it was unmeasured), the refresh is one undoable step labeled \"Refresh media\" (normal undo/redo restores the previous media metadata/ranges); when nothing changed no undo entry is added and revisions are unchanged. Range-preserving when timing is unchanged; when timing/frame count changed, main-track segments using the item on any timeline are clamped to the new length (Out becomes max(In, frameCount - 1), same rule as measuring). Clamped segments are reported in the job result's warnings array and top-level job warnings as \"<file>: clamped segment <segmentId> on timeline <timelineId>: out <old> -> <new> (frameCount <n>).\"; overlays/text/audio/group items are not range-clamped by this operation. " +
            "The job performs ffprobe and media measurement inside the job, so a completed result has exact frameCount/frames/measured where measurable (waitSeconds only controls how long the call waits; with 0 poll job_status until terminal); frameCount is the normalized project-frame length at settings.fps, not the source file's native-fps frame count (info.fps/info.durationSeconds are source probe values), and frames equals frameCount when measured is true. If measurement fails the job still completes with warnings and the item's measured=false/status/error fields. Job result is { mediaIds, items[], warnings } in the same shape and field semantics as media_import. Missing or unreadable files fail the job (state failed) with fileNotFound or operationFailed and update the item's status; envelope failures before job creation are itemNotFound, invalidParams or blockedByDialog.",
            Schema(new Dictionary<string, object?>
            {
                ["mediaId"] = new Dictionary<string, object?> { ["type"] = "string", ["description"] = "Media bin id from get_state.media.items[].id." },
                ["waitSeconds"] = new Dictionary<string, object?>
                {
                    ["type"] = "number",
                    ["minimum"] = 0,
                    ["description"] = "Seconds to wait for the job to finish before returning its state. Default 15; 0 returns immediately.",
                },
                ["instanceId"] = InstanceId(),
            }, ["mediaId"])),
        Tool("media_relink",
            "Asynchronous job tool: point mediaId at path while preserving the media id and every reference to it, matching Locate/Replace file. Returns ok:true with job kind mediaRelink (default waitSeconds 15; 0 returns immediately); ok:true/isError do not indicate work success, so inspect job.state and job.error.code when state is failed or cancelled. Relative paths resolve against the project working directory: the folder containing project.path when saved, otherwise (untitled, project.path null) the first media-bin item's folder if non-empty, else the app process current directory—never the MCP client's working directory; the untitled base can change after the first import, so prefer absolute paths while untitled (same rule as media_import). " +
            "Unlike media_import (which reuses an existing bin path), relink refuses a path already used by another bin item. Refusals are returned as a failed job (never a dialog), with these job.error.code values: missing file -> fileNotFound; same current file -> invalidState (use media_refresh); different media kind, path already used by another bin item, .avsi script library, this project's own generated script, or unreadable/unloadable replacement media -> operationFailed; project or media item changed while the job ran -> invalidState. A replacement .avs script must return a video clip with frames and is measured like other script media. " +
            "On success the item keeps its id/references, creates an undo step (\"Locate media\" or \"Replace media\"), replaces old probe metadata with the new file's info (same shape as media_import items[].info), and re-measures the file (clamping shorter main-track segments silently without clamp warnings, unlike media_refresh). The job result is { mediaIds, items[], warnings } with updated probe info and measured normalized project-frame frameCount (same frameCount/frames/measured semantics as media_import; not the source file's native-fps frame count; result.warnings for measurement warnings). Envelope failures before job creation are itemNotFound, invalidParams or blockedByDialog.",
            Schema(new Dictionary<string, object?>
            {
                ["mediaId"] = new Dictionary<string, object?> { ["type"] = "string", ["description"] = "Media bin id to relink." },
                ["path"] = new Dictionary<string, object?> { ["type"] = "string", ["description"] = "New file path (absolute, or relative to the project working directory; see the tool description for the untitled fallback)." },
                ["waitSeconds"] = new Dictionary<string, object?>
                {
                    ["type"] = "number",
                    ["minimum"] = 0,
                    ["description"] = "Seconds to wait for the job to finish before returning its state. Default 15; 0 returns immediately.",
                },
                ["instanceId"] = InstanceId(),
            }, ["mediaId", "path"])),
        Tool("media_remove",
            "Synchronously remove a media item from the bin. First reports all uses across root/group timelines and audio replacements: if used, fails with invalidState and details { mediaId, uses, affected } unless removeUses=true. uses is an integer count of affected entries (not a list); affected is repeated in the success result. Each affected entry is { timelineId?, kind, itemId } where kind is segment, audio, overlay, overlayMask or audioReplacement. For timeline kinds (segment/audio/overlay/overlayMask), timelineId is \"root\" or a group id and itemId is the timeline item id. For audioReplacement, timelineId is omitted and itemId is the media bin id of the video media item whose audioReplacementId points at the removed item (one entry per such media item, regardless of how many timeline uses that video has). " +
            "On success removes the item and all its uses as one undoable step labeled \"Remove media\" and returns { mediaId, uses, affected, removed: true, revisions }. Timeline ripple: main-track segments using the item are removed from all timelines and the remaining main segments close up (later main segments shift left; transitions belonging to removed segments disappear with them and transitions on remaining segments are unchanged; group definitions no longer referenced by any group clip are pruned, while a group whose contents become empty keeps its group clip and yields an empty-group problem); audio clips, overlays and text items on other lanes keep their absolute frames (audio/text positions are not shifted). Overlays removed with the media disappear; an overlay using the media only as a mask clears its mask (kind becomes None, maskMediaId null); video media items using the removed item as audio replacement have audioReplacementId cleared to null. Never shows a dialog. Fails with itemNotFound, invalidParams or blockedByDialog.",
            Schema(new Dictionary<string, object?>
            {
                ["mediaId"] = new Dictionary<string, object?> { ["type"] = "string", ["description"] = "Media bin id to remove." },
                ["removeUses"] = new Dictionary<string, object?>
                {
                    ["type"] = "boolean",
                    ["description"] = "Allow removing timeline/overlay/audio uses of the media. Default false.",
                },
                ["instanceId"] = InstanceId(),
            }, ["mediaId"])),
        Tool("media_set_audio_replacement",
            "Synchronously set mediaId's replacement audio source (target must be a video media-bin item) to replacementId, or clear it with replacementId=null so the video uses its own/silent audio. replacementId is required (explicit null clears). Returns { mediaId, audioReplacementId, revisions }; audioReplacementId is always present in the result and is null when cleared. A no-op make/clear preserves revisions; a change is one undo step labeled \"Replace audio\". " +
            "Replacement may be an audio item or any video/script media item that can provide audio (kind audio, or kind video whose probed info has audio); a video with no audio track is refused with invalidParams (details.replacementId); non-video target, self-reference and unknown/missing replacement are invalidParams/itemNotFound with details keyed by the offending field (mediaId or replacementId). " +
            "Audio replacement changes generated audio only: the video clip's frame count/length is preserved; the script uses AudioDub(video, replacement) (replacement audio is converted to project audio format and not looped or stretched; AudioDub applies its own shorter/longer stream handling). For a script replacement, audio is sourced with KillVideo().ConvertAudioToFloat(). When probed replacement and source durations differ by more than 1 second, generator warnings (kind audio, variable of the replacement audio, timelineId/itemId on each timeline use) are emitted and appear in get_state.problems/get_script; capture/render still works. Fails with itemNotFound, invalidParams or blockedByDialog.",
            Schema(new Dictionary<string, object?>
            {
                ["mediaId"] = new Dictionary<string, object?> { ["type"] = "string", ["description"] = "Video media bin id whose audio is replaced." },
                ["replacementId"] = new Dictionary<string, object?>
                {
                    ["type"] = new[] { "string", "null" },
                    ["description"] = "Media bin id providing the replacement audio, or null to clear. Required field.",
                },
                ["instanceId"] = InstanceId(),
            }, ["mediaId", "replacementId"])),
        Tool("job_status",
            "Return a job's state { jobId, kind, state: queued|running|completed|failed|cancelled, progress?, step?, warnings?, result?, error? }. This tool call itself returns ok:true with that object even when the job state is failed or cancelled; authority is the returned state/error, not the envelope ok flag. Job kinds are mediaImport, mediaRefresh, mediaRelink and export. Absent optional fields are omitted from JSON. progress is a number in 0..1; step is opaque free-form UI stage text that changes as the job proceeds. Terminal jobs have progress 1 and step Done (completed), Failed (failed) or Cancelled (cancelled). warnings is a string array when present. " +
            "waitSeconds semantics: 0/omitted returns the current state immediately; >0 waits up to that many seconds for the next job change (progress/state change) OR the deadline, NOT necessarily completion, and returns the state then. Callers waiting for completion must loop: call job_status with waitSeconds > 0 and re-poll while state is queued/running. " +
            "Job ids are process-wide sequential strings j1, j2, … in an in-memory app-session registry (not persisted, not reset or scoped per project): up to 100 entries are retained and the oldest terminal jobs are evicted; active jobs remain queryable across project_new/project_open. get_state.jobs[] lists active jobs only and omits their result/error; job_status is the authoritative shape. Unknown or evicted ids fail itemNotFound. Fails with itemNotFound or invalidParams.",
            Schema(new Dictionary<string, object?>
            {
                ["jobId"] = new Dictionary<string, object?> { ["type"] = "string", ["description"] = "Job id returned by a job-creating tool." },
                ["waitSeconds"] = new Dictionary<string, object?>
                {
                    ["type"] = "number",
                    ["minimum"] = 0,
                    ["description"] = "Seconds to wait for a job state change. Default 0.",
                },
                ["instanceId"] = InstanceId(),
            }, ["jobId"])),
        Tool("job_cancel",
            "Best-effort request to cancel a queued or running job using the same cancellation and cleanup path as the UI (media probing/measurement stops; an export kills its ffmpeg/qaac processes and deletes partial output and temporary files). Waits up to 5 seconds for a terminal state and returns the resulting job state. A job that finishes during the call may return state completed (or failed) instead of cancelled, so callers must branch on the returned state and verify/clean up output themselves; a normal successful cancel returns state cancelled. Cancelling an already terminal job returns its current state unchanged. Fails with itemNotFound, invalidParams, blockedByDialog or internalError.",
            Schema(new Dictionary<string, object?>
            {
                ["jobId"] = new Dictionary<string, object?> { ["type"] = "string", ["description"] = "Job id to cancel." },
                ["instanceId"] = InstanceId(),
            }, ["jobId"])),
        Tool("export_options",
            "Return read-only export metadata for this editor. defaults is clean built-in ExportSettings; remembered is the user's remembered last UI export choices (outputPath empty); both use the literal export_start.settings schema (26 flat keys: outputPath, type, mp3BitrateKbps, wavBits, video, container, extraArguments, x265Crf, x265Preset, vp9Crf, vp9Speed, vp9TwoPass, svtAv1Crf, svtAv1Preset, aomAv1Crf, aomAv1Speed, opusBitrateKbps, vorbisQuality, crf, preset, tune, audio, fdkVbr, qaacTvbr, aacBitrateKbps), and export_start.settings patches use the same strict field names. " +
            "Field applicability: generic crf (0..51), preset and tune apply only to video \"x264\"; \"x265\" uses x265Crf (0..51) and x265Preset; \"vp9\" uses vp9Crf (0..63), vp9Speed (0..8) and vp9TwoPass; \"svtAv1\" uses svtAv1Crf (0..63) and svtAv1Preset (0..13); \"aomAv1\" uses aomAv1Crf (0..63) and aomAv1Speed (0..8). Audio: \"ffmpegAac\" uses aacBitrateKbps (32..512), \"fdkAac\" uses fdkVbr (1..5), \"qaac\" uses qaacTvbr (0..127), \"opus\" uses opusBitrateKbps (6..512), \"vorbis\" uses vorbisQuality (-1..10), \"mp3\" uses one of mp3Bitrates, \"flac\" is lossless (no bitrate/quality field), \"wav\" uses wavBits (16 or 24). All fields accept their current values/type and are validated even when not selected; outputPath is a path string (empty in defaults/remembered), extraArguments is passed to ffmpeg and parsed/validated. " +
            "tools values are absolute executable paths when found (ffmpeg, ffprobe, qaac; unavailable keys are omitted). videoEncoders [{ encoder, name, available, minCrf, maxCrf, speeds }] and audioEncoders [{ encoder, name, available, wavBitDepths? }] list encoder ids usable as settings.video/settings.audio (encoder is the id like x264/x265/vp9/svtAv1/aomAv1 or ffmpegAac/fdkAac/qaac/opus/vorbis/mp3/flac/wav; name is the underlying library/encoder such as libx264). availability reflects the installed ffmpeg build and qaac; minCrf/maxCrf/speeds/wavBitDepths list allowed values (speeds[] are strings even for numeric fields like vp9Speed, svtAv1Preset and aomAv1Speed, which take integers in settings). containers [mp4, mkv], types [video, audioOnly, videoOnly], presets, tunes (\"\" for none) and mp3Bitrates are the accepted enum/value sets. For video/videoOnly exports, VP9 or included Vorbis/FLAC/WAV automatically forces the MKV container (overriding container:\"mp4\"); for audioOnly exports, container is unused and standalone audio extensions apply (.m4a for ffmpegAac/fdkAac/qaac, .opus, .ogg for vorbis, .mp3, .flac, .wav). Does not start an export or modify settings.",
            Schema(new Dictionary<string, object?>
            {
                ["instanceId"] = InstanceId(),
            })),
        Tool("export_start",
            "Start an export as an async job in a visible, non-modal Export window using the app's single-export gate and export runner. Always exports the root project timeline composition (no timelineId argument; an open group timeline does not change the target). Optional range is inclusive { start, end } in root project frames and must be within 0..frameCount-1 with end>=start; omitted exports the whole root timeline. " +
            "settings is a strict patch merged onto base: base=\"defaults\" (default) starts from clean built-in ExportSettings so leftover UI choices never affect the export; base=\"remembered\" starts from the editor's remembered choices. Use export_options for exact field names, enum values, ranges and encoder-specific field mapping (generic crf/preset/tune apply only to x264). outputPath (or settings.outputPath) is required; relative output paths resolve against the project working directory (the folder containing project.path when saved; when untitled, project.path is null and the base is the first media-bin item's folder if non-empty, otherwise the app process current directory—never the MCP client's working directory; prefer absolute paths while untitled); missing parent directories are created automatically; a directory path fails invalidParams; the extension is normalized by REPLACING whatever trailing .ext segment was supplied (including version dots like clip.v2, or appending if extensionless) with the chosen format's extension (silently, no warning), and result.settings.outputPath is the resolved absolute normalized path. For type:\"audioOnly\", timelines with no main audio still export silence because absent main audio is normalized to silence. Temporary .avssplice-export-*.avs snapshot scripts are written in the project folder/base folder and removed on completion/failure/cancel. " +
            "snapshot=true is the default and only supported value, capturing the composition when export_start is called (like the Export dialog); snapshot:false fails invalidParams. overwrite=true allows replacing an existing output file; otherwise targetExists is returned. Before closing any previous terminal Export window or creating a job/window, the snapshot script is compiled/loaded through the preview host so AviSynth syntax/parse errors in custom code return envelope scriptError (not a failed audio-extraction job). " +
            "Gate/refusals: fails with invalidState while another export job is running (details.jobId) or while a non-terminal Export window is open (e.g. a UI-opened window that has not finished; details.exportWindowOpen=true). A prior completed/failed/cancelled Export window is terminal and is closed automatically before starting; note get_state.jobs lists active jobs only and get_state.blockingDialog is null for non-modal Export windows. Also refused with scriptError/noFrames when the snapshot has generator errors or is empty (envelope errors with details/problems), invalidState when ffmpeg/qaac or a required encoder is unavailable, blockedByDialog while a modal dialog is open. Envelope errors also include invalidParams for bad settings/range/outputPath. " +
            "A normal call returns ok:true with the job (kind export; optional waitSeconds default 0 starts and returns immediately; >0 waits up to that long for completion). ok:true/isError do not mean the export succeeded: inspect job.state and job.error.code; state failed or cancelled is a failed export (runtime failures are job state failed with error.code operationFailed (or scriptError when an AviSynth script error is detected in the output log) and error.details { outputPath, log }; cancellation is state cancelled and deletes the partial output). Progress/progress step in the job matches the Export window (0..1, opaque step). The window remains open on terminal completion/failure/cancellation for inspection; starting a new export auto-closes it. A running export is an app-session-wide job and continues against its old snapshot if the project is replaced by project_new/project_open. A completed job result is { outputPath, fileName, bytes, startFrame, endFrame, frameCount, durationSeconds, elapsedSeconds, settings }. Cancel with job_cancel.",
            Schema(new Dictionary<string, object?>
            {
                ["settings"] = new Dictionary<string, object?>
                {
                    ["type"] = "object",
                    ["description"] = "Strict ExportSettings patch (fields listed in export_options: outputPath, type, mp3BitrateKbps, wavBits, video, container, extraArguments, x265Crf, x265Preset, vp9Crf, vp9Speed, vp9TwoPass, svtAv1Crf, svtAv1Preset, aomAv1Crf, aomAv1Speed, opusBitrateKbps, vorbisQuality, crf, preset, tune, audio, fdkVbr, qaacTvbr, aacBitrateKbps). Unknown fields and out-of-range values fail invalidParams. Omitted fields come from base.",
                },
                ["base"] = new Dictionary<string, object?>
                {
                    ["type"] = "string",
                    ["enum"] = new[] { "defaults", "remembered" },
                    ["description"] = "Base settings before applying settings patch. Default \"defaults\" (clean built-in defaults).",
                },
                ["outputPath"] = new Dictionary<string, object?>
                {
                    ["type"] = "string",
                    ["description"] = "Destination file path override (absolute, or relative to the project working directory; see the tool description for the untitled fallback). Extension is replaced with the chosen format's extension; missing parent directories are created automatically; a directory path fails invalidParams.",
                },
                ["range"] = new Dictionary<string, object?>
                {
                    ["type"] = "object",
                    ["properties"] = new Dictionary<string, object?>
                    {
                        ["start"] = new Dictionary<string, object?> { ["type"] = "integer", ["minimum"] = 0 },
                        ["end"] = new Dictionary<string, object?> { ["type"] = "integer", ["minimum"] = 0 },
                    },
                    ["required"] = new[] { "start", "end" },
                    ["additionalProperties"] = false,
                    ["description"] = "Inclusive frame range; end must be >= start and within the timeline.",
                },
                ["snapshot"] = new Dictionary<string, object?>
                {
                    ["type"] = "boolean",
                    ["description"] = "Capture the composition snapshot at call time. Default true and only supported value.",
                },
                ["overwrite"] = new Dictionary<string, object?>
                {
                    ["type"] = "boolean",
                    ["description"] = "Allow replacing an existing output file. Default false (targetExists).",
                },
                ["waitSeconds"] = new Dictionary<string, object?>
                {
                    ["type"] = "number",
                    ["minimum"] = 0,
                    ["description"] = "Seconds to wait for completion before returning the job state. Default 0.",
                },
                ["instanceId"] = InstanceId(),
            })),
        Tool("analyze_beats",
            "Analyze audio rhythm using multi-band spectral flux and dynamic-programming beat tracking to return exact project frame coordinates for syncing edits to musical beats. " +
            "Works reliably even on heavily compressed/limited music where raw amplitude waveforms look flat. Results are cached per file or generated timeline script so re-querying ranges or parameters does not re-run ffmpeg. " +
            "Output size: this tool is almost always large — 3 minutes of audio typically produces 400+ beats and can easily reach ~50k tokens, especially with includeOnsets/includeSections. Prefer outputPath (full result JSON written to disk; response returns a compact summary with the resolved absolute outputPath, byte size, top-level keys and counts, not the arrays) when you intend to script against the data, and downbeatsOnly=true or a narrow startFrame..endFrame range for inline use. " +
            "Detection types (one cached analysis; re-querying with different flags or ranges is cheap and does not re-run ffmpeg): beats[] is the default periodic grid — use beat.frame for cuts, keyframes, overlay/text timing and motion; downbeatsOnly=true returns only the first beat of each bar (the bar anchors), which is what most music-synced edits need and is roughly beatsPerBar times smaller. includeOnsets=true is OPT-IN and only useful for transient impacts (SFX hits, off-beat accents, snare fills, claps, flashes on drum hits): onsets are independent transient events, NOT a subset of beats, and onsets[] is often as large as or larger than beats[] (hundreds to 1000+ entries for a few minutes of music) — do not request it for ordinary beat-grid edits. includeSections=true is OPT-IN for coarse energy/novelty regions (intro, verse, drop/chorus, breakdown, outro) snapped to beats, useful for choosing which regions to use rather than for exact frame timing. " +
            "Target selection (mutually exclusive): pass mediaId to analyze a media bin item (respects audioReplacementId; returns source-relative frames at settings.fps), OR pass timelineId (\"root\" or a group id; omitted defaults to the active timeline) with optional itemId. " +
            "When itemId is omitted, analyzes the rendered audio mix of timelineId via AviSynth; when itemId names an audio clip or main-track segment on that timeline, analyzes that clip's audio in isolation and maps beats directly into timeline frames (accounting for clip Start, In/Out trim, Speed and Loops; effective BPM scales with Speed; group clips render and analyze the group composition; blank segments return hasSignal=false). Overlay/text itemIds and image mediaIds fail invalidParams; silent clips/videos return hasSignal=false with empty beats. " +
            "Returns { target: { kind: media|timeline|audio|segment, mediaId?, timelineId?, itemId? }, fps, durationSeconds, totalFrames, rangeStartFrame, rangeEndFrame, hasSignal, bpm, bpmConfidence (0..1), alternateBpms (number[]), beatsPerBar, beats[], onsets?, sections?, revisions }. " +
            "Each beat is { index, bar, beatInBar, frame, time, strength, isDownbeat }: index is 0-based within the returned beats[] array, bar is 1-based from the source track (0 for pickup beats before bar 1), beatInBar is 1..beatsPerBar, frame is the exact integer project frame at settings.fps (avoids cumulative rounding drift across long tracks), and strength is 0..1. " +
            "When includeOnsets=true, onsets[] entries are { frame, time, strength (normalized 0..1, same scale as beats), band }. When includeSections=true, sections[] entries are { startFrame, endFrame, startTime, endTime, avgEnergy, peakEnergy, avgRmsDb, changeScore }. If bpmHint falls outside minBpm..maxBpm, the search window expands to include it. " +
            "When outputPath is set the response is a summary only: { outputPath (resolved absolute), bytes, keys[] (top-level keys present in the file), counts { beats, downbeats, onsets, sections }, target, fps, durationSeconds, totalFrames, rangeStartFrame, rangeEndFrame, hasSignal, bpm, bpmConfidence, alternateBpms, beatsPerBar, revisions } — the file contains the full result object in the same shape as the inline result. " +
            "Editing alignment note: hard cuts, overlays, text and motion keyframes align directly on beat.frame; in AvsSplice dissolves overlap neighbouring main segments, so centre a dissolve around beat.frame if you want its midpoint on the beat. " +
            "Fails with invalidParams, itemNotFound, timelineNotFound, fileNotFound, scriptError, noFrames, invalidState (missing ffmpeg), targetExists or operationFailed.",
            Schema(new Dictionary<string, object?>
            {
                ["mediaId"] = new Dictionary<string, object?>
                {
                    ["type"] = "string",
                    ["description"] = "Media bin id to analyze in source-relative project frames (cannot be combined with timelineId or itemId).",
                },
                ["timelineId"] = new Dictionary<string, object?>
                {
                    ["type"] = "string",
                    ["description"] = "\"root\" or a group id; omitted (when mediaId is omitted) defaults to the active timeline.",
                },
                ["itemId"] = new Dictionary<string, object?>
                {
                    ["type"] = "string",
                    ["description"] = "Optional audio clip id or main-track segment id inside timelineId to analyze in isolation with results mapped to timeline frames.",
                },
                ["startFrame"] = new Dictionary<string, object?>
                {
                    ["type"] = "integer",
                    ["minimum"] = 0,
                    ["description"] = "Optional inclusive start frame filter (source-relative for mediaId, timeline frames for timelineId/itemId).",
                },
                ["endFrame"] = new Dictionary<string, object?>
                {
                    ["type"] = "integer",
                    ["minimum"] = 0,
                    ["description"] = "Optional inclusive end frame filter (must be >= startFrame).",
                },
                ["minBpm"] = new Dictionary<string, object?>
                {
                    ["type"] = "number",
                    ["minimum"] = 30,
                    ["maximum"] = 290,
                    ["description"] = "Minimum tempo search bound in BPM. Default 60.",
                },
                ["maxBpm"] = new Dictionary<string, object?>
                {
                    ["type"] = "number",
                    ["minimum"] = 31,
                    ["maximum"] = 300,
                    ["description"] = "Maximum tempo search bound in BPM (must be > minBpm). Default 180.",
                },
                ["bpmHint"] = new Dictionary<string, object?>
                {
                    ["type"] = "number",
                    ["minimum"] = 30,
                    ["maximum"] = 300,
                    ["description"] = "Optional expected BPM to bias tempo tracking and disambiguate half-time vs double-time (e.g. 70 vs 140 BPM).",
                },
                ["beatsPerBar"] = new Dictionary<string, object?>
                {
                    ["type"] = "integer",
                    ["minimum"] = 1,
                    ["maximum"] = 16,
                    ["description"] = "Beats per musical bar for downbeat grouping (1..16). Default 4.",
                },
                ["downbeatOffset"] = new Dictionary<string, object?>
                {
                    ["type"] = "integer",
                    ["minimum"] = 0,
                    ["description"] = "Optional explicit beat index offset (0..beatsPerBar-1) to override automatic bar-1 downbeat detection.",
                },
                ["downbeatsOnly"] = new Dictionary<string, object?>
                {
                    ["type"] = "boolean",
                    ["description"] = "When true return only bar downbeats (isDownbeat=true, one per bar; bar >= 1), excluding pickup beats (bar = 0) and all non-downbeat beats. beats[] is roughly beatsPerBar times smaller and beats[].index is renumbered 0..n-1 within the returned array; bar/beatInBar/frame/strength/isDownbeat are unchanged. Default false. Recommended for most music-synced edits.",
                },
                ["includeOnsets"] = new Dictionary<string, object?>
                {
                    ["type"] = "boolean",
                    ["description"] = "Opt-in; not needed for beat-grid edits (beat.frame already gives cut/keyframe timing). Adds onsets[] (independent transient events, not a subset of beats), which is usually the dominant part of the output: expect hundreds to 1000+ entries for a few minutes of music. Use only for transient-impact work (SFX hits, off-beat accents, snare fills, claps, flashes on hits); narrow with onsetBand/minOnsetStrength or write with outputPath. Default false.",
                },
                ["onsetBand"] = new Dictionary<string, object?>
                {
                    ["type"] = "string",
                    ["enum"] = new[] { "all", "low", "mid", "high" },
                    ["description"] = "Frequency band for onsets when includeOnsets=true: all (broadband), low (kick/bass ~22-150 Hz), mid (snare/vocals ~170-2500 Hz), high (hi-hats/percussion ~2500-10000 Hz). Has no effect unless includeOnsets=true. Default \"all\".",
                },
                ["minOnsetStrength"] = new Dictionary<string, object?>
                {
                    ["type"] = "number",
                    ["minimum"] = 0.01,
                    ["maximum"] = 1.0,
                    ["description"] = "Minimum normalized onset strength (0.01..1.0) when includeOnsets=true. Has no effect unless includeOnsets=true. Default 0.30.",
                },
                ["includeSections"] = new Dictionary<string, object?>
                {
                    ["type"] = "boolean",
                    ["description"] = "Opt-in. Include coarse energy/novelty section boundaries (intro, verse, drop/chorus, breakdown, outro) snapped to beats for choosing which regions to cut/highlight; not for exact frame timing. Default false.",
                },
                ["outputPath"] = new Dictionary<string, object?>
                {
                    ["type"] = "string",
                    ["description"] = "Optional path to write the full result JSON to (same shape as the inline result). Absolute, or relative to the project working directory (folder containing project.path when saved; while untitled the first media-bin item's folder if non-empty, else the app process current directory — never the MCP client's working directory; prefer absolute while untitled). Missing parent directories are created automatically. A directory path fails invalidParams. Fails targetExists if the file exists and overwrite is not true. When set, the response returns a compact summary instead of the arrays.",
                },
                ["overwrite"] = new Dictionary<string, object?>
                {
                    ["type"] = "boolean",
                    ["description"] = "Allow outputPath to replace an existing file. Default false (targetExists).",
                },
                ["instanceId"] = InstanceId(),
            })),
        Tool("get_audio_envelope",
            "Return a bounded peak/RMS loudness envelope and detected silence intervals in project frame coordinates for a media bin item, a timeline/group audio mix, or a single audio/main clip. " +
            "Shares the same target rules and feature cache as analyze_beats: pass mediaId (source-relative frames) OR timelineId (default active timeline) with optional itemId (timeline frames, accounting for Start, In/Out, Speed and Loops; group clips render the group composition; blank/silent clips return hasSignal=false). " +
            "Buckets are automatically bounded to at most maxBuckets (default 200, max 1000) so long tracks never flood context; pass startFrame/endFrame and bucketFrames=1 to inspect a short window at exact per-frame resolution. " +
            "Returns { target: { kind: media|timeline|audio|segment, mediaId?, timelineId?, itemId? }, fps, durationSeconds, totalFrames, rangeStartFrame, rangeEndFrame, hasSignal, bucketFrames, overallPeak, overallRmsDb, buckets[{ startFrame, endFrame, startTime, peak, rms, rmsDb }], silences[{ startFrame, endFrame, startTime, endTime, durationSeconds }], revisions }. " +
            "overallPeak, peak and rms are linear 0..1 amplitude; rmsDb/overallRmsDb are in dBFS floored at -96 for silence. startFrame/endFrame are inclusive on both buckets and silences (silences[].endTime is the end of endFrame, i.e. frame endFrame + 1). When a source has no audio track or is blank, hasSignal is false and buckets/silences are empty; an audio track containing digital silence also sets hasSignal=false and may report a full-range silence interval when its duration meets minSilenceSeconds. " +
            "Useful for cutting dialogue pauses, finding exact music fade-in/out frames, verifying audio ducking levels, or spotting isolated impacts. " +
            "Fails with invalidParams, itemNotFound, timelineNotFound, fileNotFound, scriptError, noFrames, invalidState (missing ffmpeg) or operationFailed.",
            Schema(new Dictionary<string, object?>
            {
                ["mediaId"] = new Dictionary<string, object?>
                {
                    ["type"] = "string",
                    ["description"] = "Media bin id to inspect in source-relative project frames (cannot be combined with timelineId or itemId).",
                },
                ["timelineId"] = new Dictionary<string, object?>
                {
                    ["type"] = "string",
                    ["description"] = "\"root\" or a group id; omitted (when mediaId is omitted) defaults to the active timeline.",
                },
                ["itemId"] = new Dictionary<string, object?>
                {
                    ["type"] = "string",
                    ["description"] = "Optional audio clip id or main-track segment id inside timelineId to inspect in timeline frame coordinates.",
                },
                ["startFrame"] = new Dictionary<string, object?>
                {
                    ["type"] = "integer",
                    ["minimum"] = 0,
                    ["description"] = "Optional inclusive start frame.",
                },
                ["endFrame"] = new Dictionary<string, object?>
                {
                    ["type"] = "integer",
                    ["minimum"] = 0,
                    ["description"] = "Optional inclusive end frame (must be >= startFrame).",
                },
                ["bucketFrames"] = new Dictionary<string, object?>
                {
                    ["type"] = "integer",
                    ["minimum"] = 1,
                    ["description"] = "Optional desired bucket width in project frames (>= 1); automatically widened if needed to stay within maxBuckets.",
                },
                ["maxBuckets"] = new Dictionary<string, object?>
                {
                    ["type"] = "integer",
                    ["minimum"] = 1,
                    ["maximum"] = 1000,
                    ["description"] = "Maximum number of envelope buckets to return (1..1000). Default 200.",
                },
                ["silenceThresholdDb"] = new Dictionary<string, object?>
                {
                    ["type"] = "number",
                    ["minimum"] = -96,
                    ["maximum"] = 0,
                    ["description"] = "RMS loudness threshold in dBFS below which audio counts as silent (-96..0). Default -45.",
                },
                ["minSilenceSeconds"] = new Dictionary<string, object?>
                {
                    ["type"] = "number",
                    ["minimum"] = 0.02,
                    ["maximum"] = 600,
                    ["description"] = "Minimum continuous silent duration in seconds to report in silences[]. Default 0.25.",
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
