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
    public List<OperationField> Fields { get; set; } = [];
    public List<string> Notes { get; set; } = [];
}

public sealed class OperationCatalogResult
{
    public int ProtocolVersion { get; set; }
    public bool Compact { get; set; }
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
    private static readonly HashSet<string> CreateOps = new(StringComparer.Ordinal)
    {
        "main.add_media", "main.add_blank", "main.split",
        "overlay.add_media", "overlay.add_box", "overlay.add_blur",
        "text.add", "audio.add",
    };

    public static OperationCatalogResult Describe(string? category = null, string? operation = null, bool compact = false)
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
            }).ToList();
        }
        return new OperationCatalogResult
        {
            ProtocolVersion = AutomationProtocol.Version,
            Compact = compact,
            Common = compact ? [] : BuildCommon(),
            Operations = ops,
        };
    }

    private static Dictionary<string, object?> BuildCommon() => new()
    {
        ["envelope"] = new Dictionary<string, object?>
        {
            ["op"] = "operation name (required)",
            ["as"] = "optional batch-local alias; only create operations (main.add_media, main.add_blank, main.split, overlay.add_media, overlay.add_box, overlay.add_blur, text.add, audio.add) may set it; later operations reference \"$alias\" in id reference fields",
            ["timelineId"] = "\"root\" or group id; omitted uses the apply_operations timelineId if supplied, otherwise the active timeline at call time. Not accepted by project.update_settings.",
        },
        ["aliases"] = "Aliases are scoped to one apply_operations batch, must be unique identifiers (letters, digits or underscore, not starting with a digit), and resolve only in id reference fields (segmentId, overlayId, textId, audioId, mediaId, maskMediaId) of later operations, never in timelineId or other values. Updates and deletes cannot define an alias.",
        ["timelineTarget"] = "project.update_settings is project-wide and rejects timelineId. Every other operation accepts optional timelineId; omitted uses the apply_operations timelineId argument, or the active timeline if that is also omitted.",
        ["defaults"] = "Omitted optional fields use their documented default. In patch objects, an omitted key leaves the field unchanged while an explicit null clears a nullable field. Fields without a declared default inherit the existing value.",
        ["errors"] = "Top-level argument/timeline errors use envelope error codes (invalidParams, timelineNotFound, revisionMismatch, blockedByDialog). Per-operation failures use operationFailed with details { index, op, reason?, message, partial, outcomes }; details.reason may be timelineNotFound, formatPending, unknownOperation, invalidParams or another operation reason.",
        ["dryRun"] = "dryRun=true executes against a throwaway clone and returns predicted ids, outcomes, warnings and problems. Predicted ids are not committed; they become real only through a non-dry-run call. Dry-run failures never commit partial outcomes.",
        ["time"] = "All command frames are project frames at the project's rational fps. Source In/Out are inclusive. Object geometry is pixels.",
        ["fps"] = "Accepts { \"num\": 30000, \"den\": 1001 }, \"30000/1001\", or an integer (30).",
        ["colors"] = "Accept \"#RRGGBB\" (integer 0xRRGGBB also accepted); returned as \"#RRGGBB\".",
        ["audioMapping"] = "audio.add/update accept in + length and map Out = In + length - 1 (inclusive).",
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
        Op("timeline.update", "project", "Update global timeline fades and colours of the target timeline (default: batch/current timeline).", null,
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
            F("volume", "number", @default: 1.0, desc: "Main-track clip volume >= 0.")),
        Op("main.add_blank", "main", "Add a generated solid-colour clip.", "segmentId",
            F("length", "integer", desc: "Timeline frames >= 1; omitted uses project.settings.defaultImageFrames."),
            F("color", "color", @default: "#000000", desc: "Fill colour."),
            F("index", "integer", desc: "Insertion index 0..segment count; omitted appends.")),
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
            F("blankColor", "color", desc: "Blank clips only; changes the fill colour.")),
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
            F("label", "string", nullable: true, desc: "Optional label; null/omitted means none.")),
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
            F("label", "string", nullable: true, desc: "Optional label; null/omitted means none.")),
        Op("overlay.add_blur", "overlay", "Add a blur-region overlay.", "overlayId",
            F("start", "integer", required: true, desc: "First timeline frame >= 0."),
            F("length", "integer", desc: "Timeline frames >= 1; omitted uses project.settings.defaultImageFrames."),
            F("x", "integer", desc: "Left position in project pixels; omitted centers."),
            F("y", "integer", desc: "Top position in project pixels; omitted centers."),
            F("width", "integer", required: true, desc: "Pixel width >= 1."),
            F("height", "integer", required: true, desc: "Pixel height >= 1."),
            F("blurStrength", "integer", @default: 8, desc: "2..100; higher blurs more."),
            F("lane", "integer", desc: "Requested lane >= 0; default 0; placed on first free lane at or above this value."),
            F("label", "string", nullable: true, desc: "Optional label; null/omitted means none.")),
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
            F("label", "string", nullable: true, desc: "Segment label; null clears.")),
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
            F("fadeOut", "integer", @default: 0, desc: "Fade-out frames >= 0.")),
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
            F("fadeOut", "integer", desc: "Fade-out frames >= 0.")),
        Op("text.delete", "text", "Delete a text item.", "deletedIds",
            F("textId", "string", required: true, desc: "Text id (or $alias) on the target timeline.")),

        // ---- audio ----
        Op("audio.add", "audio", "Add an audio clip; length maps Out = In + length - 1.", "audioId",
            F("mediaId", "string", required: true, desc: "Media bin id from get_state.media.items[].id (not a file path); must provide audio."),
            F("start", "integer", required: true, desc: "First timeline frame >= 0."),
            F("in", "integer", @default: 0, desc: "First source frame >= 0 and within media."),
            F("length", "integer", desc: "Timeline frames >= 1; omitted uses available source frames from in; clamped to available source."),
            F("lane", "integer", desc: "Requested audio lane >= 0; default 0; placed on first free lane at or above this value."),
            F("volume", "number", @default: 1.0, desc: "Clip volume >= 0."),
            F("mainVolume", "number", @default: 1.0, desc: "Main-track volume >= 0 (no-op on root unless main audio exists)."),
            F("fadeIn", "integer", @default: 0, desc: "Fade-in frames >= 0."),
            F("fadeOut", "integer", @default: 0, desc: "Fade-out frames >= 0."),
            F("label", "string", nullable: true, desc: "Optional label; null/omitted means none.")),
        Op("audio.update", "audio", "Update an audio clip; length maps Out = In + length - 1.", "audioId",
            F("audioId", "string", required: true, desc: "Audio clip id (or $alias) on the target timeline."),
            F("patch", "object", required: true, desc: "Fields to change; at least one key required; omitted keys unchanged."),
            F("start", "integer", desc: "First timeline frame >= 0."),
            F("in", "integer", desc: "First source frame >= 0."),
            F("length", "integer", desc: "Timeline frames >= 1; maps Out = In + length - 1."),
            F("lane", "integer", desc: "Audio lane >= 0."),
            F("volume", "number", desc: "Clip volume >= 0."),
            F("mainVolume", "number", desc: "Main-track volume >= 0."),
            F("fadeIn", "integer", desc: "Fade-in frames >= 0."),
            F("fadeOut", "integer", desc: "Fade-out frames >= 0."),
            F("label", "string", nullable: true, desc: "Clip label; null clears.")),
        Op("audio.delete", "audio", "Delete an audio clip.", "deletedIds",
            F("audioId", "string", required: true, desc: "Audio clip id (or $alias) on the target timeline.")),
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
        if (name != "project.update_settings")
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
