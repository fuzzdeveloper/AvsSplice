// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Text.Json.Serialization;

namespace AvsSplice.Automation.Contracts;

public sealed class OperationField
{
    public string Name { get; set; } = "";
    public string Type { get; set; } = "";
    public bool Required { get; set; }
    public bool Nullable { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public object? Default { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Description { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Enum { get; set; }
}

public sealed class OperationDescription
{
    public string Name { get; set; } = "";
    public string Category { get; set; } = "";
    public string Summary { get; set; } = "";
    public string? Returns { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<OperationField> Fields { get; set; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string> Notes { get; set; } = [];
}

public sealed class OperationCatalogResult
{
    public int ProtocolVersion { get; set; }
    public bool Compact { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, object?> Common { get; set; } = [];
    public List<OperationDescription> Operations { get; set; } = [];
}

/// <summary>Machine-readable catalog for <c>apply_operations</c> and the conventions shared by all operations.</summary>
public static class OperationCatalog
{
    private static readonly string[] PixelTypes = ["yV12", "yV16", "yV24", "rgB32"];
    private static readonly string[] SourceLoaders = ["ffmS2", "lsmashWorks"];
    private static readonly string[] FitModes = ["fit", "fill", "stretch"];
    private static readonly string[] TransitionKinds = ["cut", "dissolve", "fadeOutFadeIn", "fadeOutCut", "cutFadeIn"];
    private static readonly string[] OverlayKinds = ["media", "box", "blur"];
    private static readonly string[] OverlayModes = ["blend", "add", "subtract", "multiply", "darken", "lighten"];
    private static readonly string[] OverlayMasks = ["none", "alpha", "colorKey", "maskClip"];
    private static readonly string[] Easings = ["linear", "easeIn", "easeOut", "smooth"];
    private static readonly string[] MotionItemKinds = ["overlay", "text"];
    private static readonly HashSet<string> CreateOps = new(StringComparer.Ordinal)
    {
        "main.add_media", "main.add_blank", "main.add_group", "main.split",
        "overlay.add_media", "overlay.add_box", "overlay.add_blur",
        "text.add", "audio.add",
    };

    public static OperationCatalogResult Describe(string? category = null, string? operation = null, bool compact = false,
        bool? includeCommon = null)
    {
        var ops = All();
        if (!string.IsNullOrWhiteSpace(category))
        {
            string c = category.Trim().ToLowerInvariant();
            ops = ops.Where(o => o.Category.Equals(c, StringComparison.OrdinalIgnoreCase)).ToList();
        }
        if (!string.IsNullOrWhiteSpace(operation))
        {
            string name = operation.Trim();
            ops = ops.Where(o => o.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
        }
        if (compact)
        {
            ops = ops.Select(o => new OperationDescription
            {
                Name = o.Name,
                Category = o.Category,
                Summary = o.Summary,
                Returns = o.Returns,
                Fields = null!,
                Notes = null!,
            }).ToList();
        }
        // Single-operation queries default to omitting the identical shared conventions block.
        bool withCommon = includeCommon ?? string.IsNullOrWhiteSpace(operation);
        return new OperationCatalogResult
        {
            ProtocolVersion = AutomationProtocol.Version,
            Compact = compact,
            Common = compact || !withCommon ? null! : BuildCommon(),
            Operations = ops,
        };
    }

    private static Dictionary<string, object?> BuildCommon() => new()
    {
        ["envelope"] = new Dictionary<string, object?>
        {
            ["op"] = "operation name (required)",
            ["as"] = "optional batch-local alias; only create operations (main.add_media, main.add_blank, main.add_group, main.split, overlay.add_media, overlay.add_box, overlay.add_blur, text.add, audio.add) may set it; later operations reference \"$alias\" in id reference fields",
            ["timelineId"] = "\"root\" or group id; omitted uses the apply_operations timelineId if supplied, otherwise the active timeline at call time. Aliases are never resolved here; a value starting with '$' is invalidParams. Not accepted by project.update_settings or project.update_custom_code.",
        },
        ["aliases"] = "Aliases are scoped to one apply_operations batch, must be unique identifiers (letters, digits or underscore, not starting with a digit), and resolve only in id reference fields (segmentId, overlayId, textId, audioId, mediaId, maskMediaId, segmentIds, overlayIds, textIds, audioIds) of later operations, never in timelineId or other values. Updates and deletes cannot define an alias. An alias binds to the operation's primary created item id: segmentId for main.add_media/main.add_blank/main.add_group/main.split (the second half for main.split, the new group clip for main.add_group), overlayId for overlay adds, textId for text.add, audioId for audio.add. For main.add_group the group definition id is returned only as operations[].groupId (and as a timeline id in get_state.timelines); it is not an alias target.",
        ["timelineTarget"] = "project.update_settings and project.update_custom_code are project-wide and reject per-op timelineId; a batch-level apply_operations timelineId is accepted for mixed batches but those project-wide operations ignore it. Every other operation accepts optional timelineId; omitted uses the apply_operations timelineId argument, or the active timeline if that is also omitted.",
        ["categories"] = "Categories are catalog groupings, not a scope guarantee: timeline.update is listed under project because it edits project-level timeline fades, but it is timeline-scoped and accepts timelineId like other timeline-targeted operations.",
        ["outcome"] = "operations[] entries contain { index, op, alias?, timelineId?, segmentId?, groupId?, overlayId?, textId?, audioId?, splitSegmentIds, createdIds, changedIds, deletedIds, changedFields, warnings }. Top-level createdIds/changedIds/deletedIds are deduplicated unions of the per-operation lists in operation order. Group definitions are not timeline items: main.add_group puts the new group clip id in segmentId/createdIds and the group definition id in groupId (not createdIds).",
        ["customCode"] = "Per-item custom code runs inside a generated AviSynth wrapper function whose input is the prepared item in 'last' (also the input variable internally); leave the result clip in 'last' (the wrapper returns 'last'). Project start code runs once at top level after ProjectVideoSource/ProjectAudioSource helpers and LoadPlugin lines, before media loads and timeline code; it can declare helper functions/plugins used by item code but cannot reference generated media variables or timeline 'last'. Project end code runs once after the root timeline is built, right before final 'return last'; 'last' is the finished root timeline and may be changed or returned. Group timeline scripts include project start code but not project end code. Custom code is freeform AviSynth and is not parsed or compiled by validate_script/apply_operations; a compile/runtime failure surfaces when a preview/capture/export actually loads the script (capture_frame reports scriptError; export_start preflights the snapshot script and reports compile/load errors as envelope scriptError).",
        ["keyframes"] = "get_state keyframes[].frame and motion.* frame arguments are timeline frames. The raw project model returned by get_project stores each keyframe frame relative to its item start (local = timeline frame - item.start), matching the editor inspector.",
        ["defaults"] = "Omitted optional fields use their documented default. In patch objects, an omitted key leaves the field unchanged while an explicit null clears a nullable field. Fields without a declared default inherit the existing value.",
        ["errors"] = "Top-level argument/timeline errors use envelope error codes (invalidParams, timelineNotFound, revisionMismatch, blockedByDialog). Per-operation failures use operationFailed with details { index, op, reason, message, partial, outcomes }. details.reason is always populated when an operation fails: common values are invalidParams (bad/missing/out-of-range fields, unknown fields, missing referenced ids), invalidState (precondition not met, e.g. ungroup refusal or motion item static/duplicate keyframe), timelineNotFound, formatPending or unknownOperation.",
        ["dryRun"] = "dryRun=true executes against a throwaway clone and returns predicted ids, outcomes, warnings and problems. Predicted ids are not committed; they become real only through a non-dry-run call. Dry-run failures never commit partial outcomes.",
        ["time"] = "All command frames are project frames at the project's rational fps. Source In/Out are inclusive. Object geometry is pixels.",
        ["fps"] = "Accepts { \"num\": 30000, \"den\": 1001 }, \"30000/1001\", or an integer (30).",
        ["colors"] = "Accept \"#RRGGBB\" (integer 0xRRGGBB also accepted); returned as \"#RRGGBB\".",
        ["audioMapping"] = "audio.add/update accept in + length and map Out = In + length - 1 (inclusive).",
        ["audioLevels"] = "Each clip's own gain is its volume field (main.add_media.volume for a main segment; audio.add/update.volume for an audio clip). An audio clip's mainVolume is unrelated to that clip's gain: it sets the main track's own audio level while the audio clip plays (ducking/replacement; 1 unchanged, 0.2 quieter, 0 replaces/mutes; overlapping clips use the lowest level). There is no separate global main-track volume field.",
        ["mainMove"] = "main.move toIndex is the final index after removing the item from its old position.",
    };

    public static List<OperationDescription> All() =>
    [
        // ---- project ----
        Op("project.update_settings", "project", "Update project settings using Edits.ApplySettings rescaling and loader invalidation rules. Project-wide: timelineId is rejected.", null,
            Field("patch", "object", true, description: "ProjectSettings fields to change; at least one key required; omitted keys unchanged."),
            F("width", "integer", desc: "Frame width in pixels (16..16384; even for subsampled pixel types). Rescales layout when size changes."),
            F("height", "integer", desc: "Frame height in pixels (16..16384; even for subsampled pixel types). Rescales layout when size changes."),
            F("fps", "rational", desc: "Project frame rate: {num,den}, \"30000/1001\", or integer. Rescales frame counts when changed."),
            F("pixelType", "string", enumValues: PixelTypes, desc: "Pixel type; omitted inherits current."),
            F("previewInYv24", "boolean", desc: "Preview rendering in 4:4:4; omitted inherits current."),
            F("sourceLoader", "string", enumValues: SourceLoaders, desc: "Source decoder for media; omitted inherits current."),
            F("audioRate", "integer", desc: "Audio sample rate 1..384000; omitted inherits current."),
            F("audioChannels", "integer", desc: "Audio channels 1..8; omitted inherits current."),
            F("fit", "string", enumValues: FitModes, desc: "Default fit mode for new clips; omitted inherits current."),
            F("borderColor", "color", desc: "Project border/background colour; omitted inherits current."),
            F("resizer", "string", desc: "AviSynth resizer name, e.g. BilinearResize, Spline36Resize, LanczosResize. Omitted inherits current."),
            F("defaultImageFrames", "integer", desc: "Default duration in frames (>= 1) for generated clips/text/boxes/blur and whole-file audio; omitted inherits current.")),
        Op("project.update_custom_code", "project", "Update project-level AviSynth code blocks. Project-wide: timelineId is rejected.", null,
            F("start", "string", nullable: true, desc: "Top-level block emitted after source helper functions/plugins and before media loads and timeline code; included in root and group timeline scripts. Use for LoadPlugin/helper functions; generated media variables and timeline last are not defined yet. null clears. At least one of start/end is required."),
            F("end", "string", nullable: true, desc: "Top-level block emitted after the root timeline is built, right before the final return last; included only in the root project script, not group timeline scripts. last is the finished root timeline; change it or return a clip. null clears. At least one of start/end is required.")),
        Op("timeline.update", "project", "Update global timeline fades and colours of the target timeline (default: batch/current timeline). Listed under project but timeline-scoped and accepts timelineId.", null,
            F("patch", "object", true, desc: "Timeline fade patch; at least one key required; omitted keys unchanged."),
            F("fadeInFrames", "integer", desc: "Frames >= 0; omitted inherits current (0 on a new timeline)."),
            F("fadeOutFrames", "integer", desc: "Frames >= 0; omitted inherits current (0 on a new timeline)."),
            F("fadeInColor", "color", desc: "Fade-in colour; omitted inherits current (#000000 on a new timeline)."),
            F("fadeOutColor", "color", desc: "Fade-out colour; omitted inherits current (#000000 on a new timeline).")),

        // ---- main ----
        Op("main.add_media", "main", "Add a media range to the main track.", "segmentId",
            F("mediaId", "string", required: true, desc: "Media bin id from get_state.media.items[].id (not a file path)."),
            F("in", "integer", @default: 0, desc: "Inclusive source in-frame >= 0."),
            F("out", "integer", desc: "Inclusive source out-frame >= in; omitted uses the media's last frame (clamped to available frames)."),
            F("index", "integer", desc: "Insertion index 0..current segment count; omitted appends."),
            F("fit", "string", enumValues: FitModes, nullable: true, desc: "null/omitted uses the project fit setting."),
            F("label", "string", nullable: true, desc: "Optional segment label; null/omitted means none."),
            F("volume", "number", @default: 1.0, desc: "Main-track clip volume >= 0."),
            F("customCode", "string", nullable: true, desc: "Per-clip AviSynth code wrapped with last = prepared clip before transitions; null/omitted means none. See common.customCode.")),
        Op("main.add_blank", "main", "Add a generated solid-colour clip.", "segmentId",
            F("length", "integer", desc: "Timeline frames >= 1; omitted uses project.settings.defaultImageFrames."),
            F("color", "color", @default: "#000000", desc: "Fill colour."),
            F("index", "integer", desc: "Insertion index 0..segment count; omitted appends."),
            F("customCode", "string", nullable: true, desc: "Per-clip AviSynth code wrapped with last = prepared blank clip before transitions; null/omitted means none. See common.customCode.")),
        Op("main.add_group", "main", "Create an empty group clip, or group contiguous main-track clips (and optional pinned items) into a new group clip. Empty groups are allowed and generate an empty-group script error until content is added.", "segmentId (group clip; also alias target), groupId (definition id; not in createdIds/aliases), changedIds, warnings",
            F("segmentIds", "array", nullable: true, desc: "Non-empty array of segment ids (or $alias) to group; order and duplicates are ignored, but the clips must form one contiguous run on the target timeline. Omitted/null creates an empty group; an empty array is invalid. index/length are not allowed with segmentIds."),
            F("overlayIds", "array", nullable: true, desc: "Overlay ids (or $alias values) to pin into the group; requires segmentIds (or array present). Items outside the video range refuse; overhanging items are trimmed with warnings."),
            F("textIds", "array", nullable: true, desc: "Text ids (or $alias values) to pin into the group; requires segmentIds."),
            F("audioIds", "array", nullable: true, desc: "Audio ids (or $alias values) to pin into the group; requires segmentIds."),
            F("index", "integer", desc: "Empty group only (segmentIds omitted/null; invalid with segmentIds): insertion index 0..segment count; omitted appends."),
            F("length", "integer", desc: "Empty group only (segmentIds omitted/null): clip length in frames >= 1; omitted uses project.settings.defaultImageFrames."),
            F("label", "string", nullable: true, desc: "Group clip label; omitted/null uses the next generated group label. Must be valid and unique when provided."),
            F("customCode", "string", nullable: true, desc: "Per-group-clip AviSynth code wrapped with last = group's complete composite after output trim/speed/loop and before parent transition; null/omitted means none. See common.customCode.")),
        Op("main.update_segment", "main", "Update a main-track segment.", "segmentId",
            F("segmentId", "string", required: true, desc: "Segment id (or $alias) on the target timeline."),
            F("patch", "object", required: true, desc: "Fields to change; at least one key required; omitted keys unchanged."),
            F("in", "integer", desc: "Source in-frame (not for blank clips); cannot be combined with length; clamped to out."),
            F("out", "integer", desc: "Source out-frame (not for blank clips); cannot be combined with length; clamped to source limits."),
            F("length", "integer", desc: "Timeline length >= 1 using existing snapping; mutually exclusive with in/out."),
            F("fit", "string", enumValues: FitModes, nullable: true, desc: "Non-blank, non-group clips; null/omitted on patch clears/uses project fit as applicable."),
            F("label", "string", nullable: true, desc: "null clears; group labels must be valid and unique."),
            F("volume", "number", desc: ">= 0; omit to leave unchanged."),
            F("speed", "number", desc: "> 0; clamped to 0.001..1000 like the inspector."),
            F("loops", "integer", desc: "1..100000; omit to leave unchanged."),
            F("crop", "object", nullable: true, desc: "{left,top,right,bottom} or null; non-blank, non-group clips."),
            F("blankColor", "color", desc: "Blank clips only; changes the fill colour."),
            F("customCode", "string", nullable: true, desc: "Per-clip AviSynth code; null/empty clears. Runs on the prepared clip before transitions.")),
        Op("main.set_transition", "main", "Set or remove a segment's outgoing transition.", "segmentId",
            F("segmentId", "string", required: true, desc: "Segment id (or $alias) on the target timeline."),
            F("transition", "object", required: true, nullable: true, desc: "{kind, frames?, color?} or null to remove the outgoing transition."),
            F("kind", "string", enumValues: TransitionKinds, desc: "Required inside transition object; cut removes the transition."),
            F("frames", "integer", desc: ">= 1; omitted uses existing transition frames or 0.5 seconds rounded (min 1)."),
            F("color", "color", desc: "Omitted uses existing transition colour or #000000.")),
        Op("main.move", "main", "Reorder a main-track segment (same semantics as timeline drag).", "segmentId",
            F("segmentId", "string", desc: "Segment id (or $alias) to move; provide exactly one of segmentId/fromIndex."),
            F("fromIndex", "integer", desc: "0..segment count-1; provide exactly one of segmentId/fromIndex."),
            F("toIndex", "integer", required: true, desc: "Final index after removing the item from its old position.")),
        Op("main.split", "main", "Split the clip under a frame using Edits.SplitAt.", "segmentId (second half), splitSegmentIds",
            F("frame", "integer", required: true, desc: "Timeline frame > clip start and inside clip; follows Edits.CanSplitAt rules.")),
        Op("main.delete", "main", "Remove a clip from the target timeline (not from media).", "deletedIds",
            F("segmentId", "string", required: true, desc: "Segment id (or $alias) on the target timeline.")),
        Op("main.trim_before", "main", "Non-prompting equivalent of Trim before; requires includeOtherLanes.", "warnings, createdIds, changedIds, deletedIds",
            F("frame", "integer", required: true, desc: "Timeline frame to trim before; frame 0 is rejected."),
            F("includeOtherLanes", "boolean", required: true, desc: "Explicit true also trims/removes affected overlays, text and audio; false leaves them untouched.")),
        Op("main.trim_after", "main", "Non-prompting equivalent of Trim after; requires includeOtherLanes.", "warnings, createdIds, changedIds, deletedIds",
            F("frame", "integer", required: true, desc: "Timeline frame to trim after (inclusive)."),
            F("includeOtherLanes", "boolean", required: true, desc: "Explicit true also trims/removes affected overlays, text and audio; false leaves them untouched.")),
        Op("main.ungroup", "main", "Flatten one level of a group clip: replace an untrimmed, normal-speed, no-loop group clip that has no custom code with its contents. Pinned overlays/text/audio return to the parent timeline with their existing ids (changedIds); the group clip is removed (deletedIds/segmentId) and its outgoing transition moves to the last restored main clip; group-level fades are discarded. Nested group clips inside are restored as group clips (one level flattened). The group definition is removed when no longer referenced anywhere (so it may disappear from get_state.timelines). Refusals (trimmed/speed/loops/custom code/missing definition) fail operationFailed with reason invalidState and the app's explanation.", "segmentId, groupId, deletedIds, changedIds",
            F("segmentId", "string", required: true, desc: "Group clip id (or $alias) on the target timeline; must reference an untrimmed normal-speed group clip without custom code.")),

        // ---- overlay ----
        Op("overlay.add_media", "overlay", "Add a media picture overlay.", "overlayId",
            F("mediaId", "string", required: true, desc: "Media bin id from get_state.media.items[].id (not a file path)."),
            F("start", "integer", required: true, desc: "First timeline frame >= 0."),
            F("length", "integer", desc: "Timeline frames >= 1; omitted uses media duration clamped to available source from in."),
            F("lane", "integer", desc: "Requested overlay lane >= 0; default 0; placed on first free lane at or above this value."),
            F("in", "integer", @default: 0, desc: "First source frame >= 0; video overlays only (passing it for a still image fails)."),
            F("x", "integer", desc: "Left position in project pixels; omitted centers using effective width."),
            F("y", "integer", desc: "Top position in project pixels; omitted centers using effective height."),
            F("width", "integer", nullable: true, desc: "Positive pixel width or null; default null uses native media width."),
            F("height", "integer", nullable: true, desc: "Positive pixel height or null; default null uses native media height."),
            F("opacity", "number", @default: 1.0, desc: "0..1."),
            F("fadeIn", "integer", @default: 0, desc: "Fade-in frames >= 0."),
            F("fadeOut", "integer", @default: 0, desc: "Fade-out frames >= 0."),
            F("mode", "string", enumValues: OverlayModes, @default: "blend", desc: "Blend mode."),
            F("mask", "string", enumValues: OverlayMasks, desc: "Masking mode; omitted defaults to alpha when the media has an alpha channel, otherwise none."),
            F("keyColor", "color", @default: "#00FF00", desc: "Colour keyed out for colorKey mask."),
            F("keyTolerance", "integer", @default: 100, desc: "0..255 colour-key tolerance."),
            F("maskMediaId", "string", nullable: true, desc: "Media bin id for maskClip; default null; with maskClip and no item it falls back to the overlay's media."),
            F("label", "string", nullable: true, desc: "Optional label; null/omitted means none."),
            F("customCode", "string", nullable: true, desc: "Per-overlay AviSynth code wrapped with last = prepared overlay picture before compositing (input alpha is opaque when mask=none, returned alpha is the mask); null/omitted means none. See common.customCode.")),
        Op("overlay.add_box", "overlay", "Add a solid-colour box overlay.", "overlayId",
            F("start", "integer", required: true, desc: "First timeline frame >= 0."),
            F("length", "integer", desc: "Timeline frames >= 1; omitted uses project.settings.defaultImageFrames."),
            F("x", "integer", desc: "Left position in project pixels; omitted centers."),
            F("y", "integer", desc: "Top position in project pixels; omitted centers."),
            F("width", "integer", required: true, desc: "Pixel width >= 1."),
            F("height", "integer", required: true, desc: "Pixel height >= 1."),
            F("boxColor", "color", @default: "#000000", desc: "Box fill colour."),
            F("opacity", "number", @default: 1.0, desc: "0..1."),
            F("fadeIn", "integer", @default: 0, desc: "Fade-in frames >= 0."),
            F("fadeOut", "integer", @default: 0, desc: "Fade-out frames >= 0."),
            F("lane", "integer", desc: "Requested lane >= 0; default 0; placed on first free lane at or above this value."),
            F("label", "string", nullable: true, desc: "Optional label; null/omitted means none."),
            F("customCode", "string", nullable: true, desc: "Per-overlay AviSynth code wrapped with last = prepared box picture before compositing; null/omitted means none. See common.customCode.")),
        Op("overlay.add_blur", "overlay", "Add a blur-region overlay.", "overlayId",
            F("start", "integer", required: true, desc: "First timeline frame >= 0."),
            F("length", "integer", desc: "Timeline frames >= 1; omitted uses project.settings.defaultImageFrames."),
            F("x", "integer", desc: "Left position in project pixels; omitted centers."),
            F("y", "integer", desc: "Top position in project pixels; omitted centers."),
            F("width", "integer", required: true, desc: "Pixel width >= 1."),
            F("height", "integer", required: true, desc: "Pixel height >= 1."),
            F("blurStrength", "integer", @default: 8, desc: "2..100; higher blurs more."),
            F("lane", "integer", desc: "Requested lane >= 0; default 0; placed on first free lane at or above this value."),
            F("label", "string", nullable: true, desc: "Optional label; null/omitted means none."),
            F("customCode", "string", nullable: true, desc: "Per-overlay AviSynth code wrapped with last = prepared blurred region before compositing; null/omitted means none. See common.customCode.")),
        Op("overlay.update", "overlay", "Update editable fields of an overlay (kind is not mutated in place).", "overlayId",
            F("overlayId", "string", required: true, desc: "Overlay id (or $alias) on the target timeline."),
            F("patch", "object", required: true, desc: "Fields to change; at least one key required; omitted keys unchanged."),
            F("mediaId", "string", desc: "New media bin id; media overlays only."),
            F("in", "integer", desc: "First source frame >= 0; video media overlays only."),
            F("start", "integer", desc: "First timeline frame >= 0."),
            F("length", "integer", desc: "Timeline frames >= 1; clamped to available source length."),
            F("lane", "integer", desc: "Overlay lane >= 0."),
            F("x", "integer", desc: "Left position in project pixels."),
            F("y", "integer", desc: "Top position in project pixels."),
            F("width", "integer", nullable: true, desc: "Positive pixel width; null restores native width."),
            F("height", "integer", nullable: true, desc: "Positive pixel height; null restores native height."),
            F("boxColor", "color", desc: "Box overlays only."),
            F("blurStrength", "integer", desc: "Blur overlays only; 2..100."),
            F("opacity", "number", desc: "0..1."),
            F("fadeIn", "integer", desc: "Fade-in frames >= 0."),
            F("fadeOut", "integer", desc: "Fade-out frames >= 0."),
            F("mode", "string", enumValues: OverlayModes, desc: "Blend mode."),
            F("mask", "string", enumValues: OverlayMasks, desc: "Masking mode."),
            F("keyColor", "color", desc: "Colour keyed out for colorKey mask."),
            F("keyTolerance", "integer", desc: "0..255 colour-key tolerance."),
            F("maskMediaId", "string", nullable: true, desc: "Media bin id for maskClip; null clears."),
            F("label", "string", nullable: true, desc: "Segment label; null clears."),
            F("customCode", "string", nullable: true, desc: "Per-overlay AviSynth code; null/empty clears. Runs on the prepared overlay before compositing.")),
        Op("overlay.delete", "overlay", "Delete an overlay.", "deletedIds",
            F("overlayId", "string", required: true, desc: "Overlay id (or $alias) on the target timeline.")),

        // ---- text ----
        Op("text.add", "text", "Add a text item.", "textId",
            F("start", "integer", required: true, desc: "First timeline frame >= 0."),
            F("length", "integer", desc: "Timeline frames >= 1; omitted uses project.settings.defaultImageFrames."),
            F("text", "string", required: true, desc: "Text content; newlines are normalized to \\n."),
            F("lane", "integer", desc: "Explicit text lane >= 0; omitted picks the first free lane."),
            F("font", "string", @default: "Arial", desc: "Font family name."),
            F("size", "number", @default: 72, desc: "Font size > 0."),
            F("color", "color", @default: "#FFFFFF", desc: "Text colour."),
            F("haloColor", "color", nullable: true, @default: "#000000", desc: "Outline colour; null removes the outline."),
            F("bold", "boolean", @default: true, desc: "Bold text."),
            F("italic", "boolean", @default: false, desc: "Italic text."),
            F("align", "integer", @default: 2, desc: "Numpad alignment 1..9 (7 8 9 / 4 5 6 / 1 2 3)."),
            F("opacity", "number", @default: 1.0, desc: "0..1."),
            F("x", "number", nullable: true, desc: "Anchor X in pixels; null/omitted uses alignment default."),
            F("y", "number", nullable: true, desc: "Anchor Y in pixels; null/omitted uses alignment default."),
            F("fadeIn", "integer", @default: 0, desc: "Fade-in frames >= 0."),
            F("fadeOut", "integer", @default: 0, desc: "Fade-out frames >= 0."),
            F("customCode", "string", nullable: true, desc: "Per-text AviSynth code; null/omitted means none. Runs on the isolated rendered text picture.")),
        Op("text.update", "text", "Update a text item.", "textId",
            F("textId", "string", required: true, desc: "Text id (or $alias) on the target timeline."),
            F("patch", "object", required: true, desc: "Fields to change; at least one key required; omitted keys unchanged."),
            F("start", "integer", desc: "First timeline frame >= 0."),
            F("length", "integer", desc: "Timeline frames >= 1."),
            F("text", "string", desc: "Text content; newlines normalized to \\n."),
            F("lane", "integer", desc: "Text lane >= 0."),
            F("font", "string", desc: "Font family name."),
            F("size", "number", desc: "Font size > 0."),
            F("color", "color", desc: "Text colour."),
            F("haloColor", "color", nullable: true, desc: "Outline colour; null removes the outline."),
            F("bold", "boolean", desc: "Bold text."),
            F("italic", "boolean", desc: "Italic text."),
            F("align", "integer", desc: "Numpad alignment 1..9."),
            F("opacity", "number", desc: "0..1."),
            F("x", "number", nullable: true, desc: "Anchor X in pixels; null clears to alignment default."),
            F("y", "number", nullable: true, desc: "Anchor Y in pixels; null clears to alignment default."),
            F("fadeIn", "integer", desc: "Fade-in frames >= 0."),
            F("fadeOut", "integer", desc: "Fade-out frames >= 0."),
            F("customCode", "string", nullable: true, desc: "Per-text AviSynth code; null/empty clears.")),
        Op("text.delete", "text", "Delete a text item.", "deletedIds",
            F("textId", "string", required: true, desc: "Text id (or $alias) on the target timeline.")),

        // ---- audio ----
        Op("audio.add", "audio", "Add an audio clip; length maps Out = In + length - 1.", "audioId",
            F("mediaId", "string", required: true, desc: "Media bin id from get_state.media.items[].id (not a file path); must provide audio."),
            F("start", "integer", required: true, desc: "First timeline frame >= 0."),
            F("in", "integer", @default: 0, desc: "First source frame >= 0 and within media."),
            F("length", "integer", desc: "Timeline frames >= 1; omitted uses available source frames from in; clamped to available source."),
            F("lane", "integer", desc: "Requested audio lane >= 0; default 0; placed on first free lane at or above this value."),
            F("volume", "number", @default: 1.0, desc: "Gain applied to this audio clip's own signal >= 0 (1 = unchanged, 0.5 = half, 2 = double). This is the clip gain, not main-track level; main-track clip gain is main.add_media.volume."),
            F("mainVolume", "number", @default: 1.0, desc: "Level applied to the main track's own audio while this audio clip plays >= 0 (1 = unchanged, 0.2 = ducked, 0 = replace/mute main audio; overlapping clips use the lowest level). This is a ducking/replacement property of this audio clip, not this clip's gain (use volume) and not a global main-track volume; main-track clip gain is main.add_media.volume. Has no audible effect only when the timeline has no main audio."),
            F("fadeIn", "integer", @default: 0, desc: "Fade-in frames >= 0."),
            F("fadeOut", "integer", @default: 0, desc: "Fade-out frames >= 0."),
            F("label", "string", nullable: true, desc: "Optional label; null/omitted means none."),
            F("customCode", "string", nullable: true, desc: "Per-audio AviSynth code; null/omitted means none. Runs on the trimmed contribution before volume/mix.")),
        Op("audio.update", "audio", "Update an audio clip; length maps Out = In + length - 1.", "audioId",
            F("audioId", "string", required: true, desc: "Audio clip id (or $alias) on the target timeline."),
            F("patch", "object", required: true, desc: "Fields to change; at least one key required; omitted keys unchanged."),
            F("start", "integer", desc: "First timeline frame >= 0."),
            F("in", "integer", desc: "First source frame >= 0."),
            F("length", "integer", desc: "Timeline frames >= 1; maps Out = In + length - 1."),
            F("lane", "integer", desc: "Audio lane >= 0."),
            F("volume", "number", desc: "Gain applied to this audio clip's own signal >= 0; omit to leave unchanged. This is the clip gain, not main-track level (see main.add_media.volume)."),
            F("mainVolume", "number", desc: "Level applied to the main track's own audio while this audio clip plays >= 0 (ducking/replacement; overlapping clips use the lowest level). This is not this clip's gain (use volume) and not a global main-track volume; main-track clip gain is main.add_media.volume."),
            F("fadeIn", "integer", desc: "Fade-in frames >= 0."),
            F("fadeOut", "integer", desc: "Fade-out frames >= 0."),
            F("label", "string", nullable: true, desc: "Clip label; null clears."),
            F("customCode", "string", nullable: true, desc: "Per-audio AviSynth code; null/empty clears.")),
        Op("audio.delete", "audio", "Delete an audio clip.", "deletedIds",
            F("audioId", "string", required: true, desc: "Audio clip id (or $alias) on the target timeline.")),

        // ---- motion ----
        Op("motion.enable", "motion", "Enable position animation from the current static position. Text anchors resolve like Subtitle's default anchor grid before enabling: align columns use x=8/width/2/width-8, rows use y=height-2/height/2/0 (align 2 at 1920x1080 is 960,1078); an explicit X/Y overrides the default and -1 is the centering sentinel. Already-animated items succeed as a no-op with no changed fields.", "overlayId or textId, changedIds",
            F("itemKind", "string", required: true, enumValues: MotionItemKinds, desc: "Position-motion item kind: overlay or text. It must match the actual item; aliases do not carry kind, so always pass it even with $alias."),
            F("itemId", "string", required: true, desc: "Overlay/text id (or $alias) on the target timeline.")),
        Op("motion.remove", "motion", "Remove position animation; with atFrame the static position becomes the position shown there (clamped to the item range). Static items succeed as a no-op with no changed fields; without atFrame static X/Y is left unchanged.", "overlayId or textId, changedIds",
            F("itemKind", "string", required: true, enumValues: MotionItemKinds, desc: "Position-motion item kind: overlay or text."),
            F("itemId", "string", required: true, desc: "Overlay/text id (or $alias) on the target timeline."),
            F("atFrame", "integer", desc: "Optional timeline frame >= 0 whose shown position is preserved (local frame is clamped into the item range); omitted leaves static X/Y unchanged.")),
        Op("motion.set_position", "motion", "Set static X/Y or create/update an animated keyframe at a timeline frame.", "overlayId or textId, changedIds",
            F("itemKind", "string", required: true, enumValues: MotionItemKinds, desc: "Position-motion item kind: overlay or text; must match the item."),
            F("itemId", "string", required: true, desc: "Overlay/text id (or $alias) on the target timeline."),
            F("frame", "integer", required: true, desc: "Required uniformly in the envelope; static items ignore its value, while animated items require a timeline frame inside the item range (Start..End)."),
            F("x", "integer", required: true, desc: "Target X in project pixels (may be negative)."),
            F("y", "integer", required: true, desc: "Target Y in project pixels (may be negative)."),
            F("easing", "string", enumValues: Easings, desc: "Optional easing for the keyframe at frame; animated items only (supplying it for a static item fails invalidParams).")),
        Op("motion.set_keyframes", "motion", "Bulk-replace an item's keyframes in timeline frames (enables animation if static; empty array clears keyframes and leaves static X/Y unchanged).", "overlayId or textId, changedIds",
            F("itemKind", "string", required: true, enumValues: MotionItemKinds, desc: "Position-motion item kind: overlay or text; must match the item."),
            F("itemId", "string", required: true, desc: "Overlay/text id (or $alias) on the target timeline."),
            F("keyframes", "array", required: true, desc: "Array of { frame, x, y, easing? } objects; frame is a timeline frame inside the item range and x/y are integers; easing defaults to linear. Unsorted input is normalized and duplicate frames keep the later entry. Non-empty enables animation if static (text uses DefaultAnchor for X/Y); [] clears keyframes without adopting a shown position (unlike motion.remove with atFrame).")),
        Op("motion.add_keyframe", "motion", "Add a hold/interpolated keyframe at a timeline frame on an animated item.", "overlayId or textId, changedIds",
            F("itemKind", "string", required: true, enumValues: MotionItemKinds, desc: "Position-motion item kind: overlay or text; must match the item."),
            F("itemId", "string", required: true, desc: "Overlay/text id (or $alias) on the target timeline."),
            F("frame", "integer", required: true, desc: "Timeline frame inside the item range; must not already have a keyframe. Inserts the interpolated position shown at that frame (same as PositionAt), with easing inherited from the keyframe at/before frame or linear. Missing/static item or duplicate frame fails invalidState.")),
        Op("motion.delete_keyframe", "motion", "Delete the keyframe at a timeline frame; deleting the last one makes the item static at that position.", "overlayId or textId, changedIds",
            F("itemKind", "string", required: true, enumValues: MotionItemKinds, desc: "Position-motion item kind: overlay or text; must match the item."),
            F("itemId", "string", required: true, desc: "Overlay/text id (or $alias) on the target timeline."),
            F("frame", "integer", required: true, desc: "Timeline frame inside the item range with an existing keyframe; missing item/frame fails invalidState.")),
        Op("motion.set_easing", "motion", "Set the easing of the move starting at the keyframe at or before a timeline frame.", "overlayId or textId, changedIds",
            F("itemKind", "string", required: true, enumValues: MotionItemKinds, desc: "Position-motion item kind: overlay or text; must match the item."),
            F("itemId", "string", required: true, desc: "Overlay/text id (or $alias) on the target timeline."),
            F("frame", "integer", required: true, desc: "Timeline frame inside the item range; selects the keyframe at or before this frame. No such keyframe or a static item fails invalidState."),
            F("easing", "string", required: true, enumValues: Easings, desc: "Easing for the move from that keyframe to the next. Setting it on the last keyframe is accepted and stored like the editor, though no move follows it.")),
    ];

    private static OperationDescription Op(string name, string category, string summary, string? returns,
        params OperationField[] fields)
    {
        var list = new List<OperationField>
        {
            new() { Name = "op", Type = "string", Required = true, Enum = [name], Description = "Operation name." },
        };
        if (CreateOps.Contains(name))
            list.Add(new OperationField
            {
                Name = "as", Type = "string",
                Description = "Batch-local alias identifier; later operations may reference \"$alias\" in id fields.",
            });
        if (name is not ("project.update_settings" or "project.update_custom_code"))
            list.Add(new OperationField
            {
                Name = "timelineId", Type = "string",
                Description = "\"root\" or a group id; omitted uses the apply_operations timelineId, then the active timeline.",
            });
        list.AddRange(fields);
        return new OperationDescription { Name = name, Category = category, Summary = summary, Returns = returns, Fields = list };
    }

    private static OperationField Field(string name, string type, bool required = false, bool nullable = false,
        object? @default = null, string? description = null) =>
        new() { Name = name, Type = type, Required = required, Nullable = nullable, Default = @default, Description = description };

    private static OperationField F(string name, string type, bool required = false, bool nullable = false,
        object? @default = null, string? desc = null, string[]? enumValues = null, string? description = null) =>
        new() { Name = name, Type = type, Required = required, Nullable = nullable, Default = @default, Description = desc ?? description, Enum = enumValues?.ToList() };
}
