// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

namespace AvsSplice.Automation.Contracts;

public sealed class OperationField
{
    public string Name { get; set; } = "";
    public string Type { get; set; } = "";
    public bool Required { get; set; }
    public bool Nullable { get; set; }
    public object? Default { get; set; }
    public string? Description { get; set; }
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
    private static readonly string[] ItemKinds = ["overlay", "text"];

    public static OperationCatalogResult Describe(string? category = null, string? operation = null)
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
        return new OperationCatalogResult
        {
            ProtocolVersion = AutomationProtocol.Version,
            Common = new Dictionary<string, object?>
            {
                ["envelope"] = new Dictionary<string, object?>
                {
                    ["op"] = "operation name (required)",
                    ["as"] = "optional batch alias; later operations reference it as \"$name\" in id fields",
                    ["timelineId"] = "\"root\" or group id; omitted = the batch/current timeline",
                },
                ["time"] = "All command frames are project frames at the project's rational fps. Source In/Out are inclusive. Object geometry is pixels.",
                ["fps"] = "Accepts { \"num\": 30000, \"den\": 1001 }, \"30000/1001\", or an integer (30).",
                ["colors"] = "Accept \"#RRGGBB\" (integer 0xRRGGBB also accepted); returned as \"#RRGGBB\".",
                ["patch"] = "Patch objects distinguish an omitted key (unchanged) from an explicit null (clear nullable field).",
                ["timelineTarget"] = "Operations/views targeting content take optional timelineId; omitted means the current timeline.",
                ["audioMapping"] = "audio.add/update accept in + length and map Out = In + length - 1 (inclusive).",
                ["mainMove"] = "main.move toIndex is the final index after removing the item from its old position.",
            },
            Operations = ops,
        };
    }

    public static List<OperationDescription> All() =>
    [
        // ---- project ----
        Op("project.update_settings", "project", "Update project settings using Edits.ApplySettings rescaling and loader invalidation rules.", null,
            Field("patch", "object", true, description: "Fields to change on ProjectSettings."),
            F("width", "integer", desc: "Frame width in pixels."),
            F("height", "integer", desc: "Frame height in pixels."),
            F("fps", "rational", desc: "Project frame rate: {num,den}, \"30000/1001\", or integer."),
            F("pixelType", "string", enumValues: PixelTypes),
            F("previewInYv24", "boolean"),
            F("sourceLoader", "string", enumValues: SourceLoaders),
            F("audioRate", "integer"),
            F("audioChannels", "integer"),
            F("fit", "string", enumValues: FitModes),
            F("borderColor", "color"),
            F("resizer", "string", desc: "AviSynth resizer name, e.g. BilinearResize, Spline36Resize, LanczosResize."),
            F("defaultImageFrames", "integer")),
        Op("project.update_custom_code", "project", "Update project-level AviSynth code blocks.", null,
            F("start", "string", nullable: true, desc: "Project opening code; null clears."),
            F("end", "string", nullable: true, desc: "Project end code; null clears.")),
        Op("timeline.update", "project", "Update global timeline fades and colours.", null,
            F("patch", "object", true),
            F("fadeInFrames", "integer"),
            F("fadeOutFrames", "integer"),
            F("fadeInColor", "color"),
            F("fadeOutColor", "color")),

        // ---- main ----
        Op("main.add_media", "main", "Add a media range to the main track.", "segmentId",
            F("mediaId", "string", required: true),
            F("in", "integer", desc: "Inclusive source in-frame; defaults from media."),
            F("out", "integer", desc: "Inclusive source out-frame; defaults from media."),
            F("index", "integer", desc: "Insertion index; omitted appends."),
            F("fit", "string", enumValues: FitModes, nullable: true),
            F("label", "string", nullable: true),
            F("volume", "number")),
        Op("main.add_blank", "main", "Add a generated solid-colour clip.", "segmentId",
            F("length", "integer", desc: "Timeline frames; defaults to project content duration."),
            F("color", "color", @default: "#000000"),
            F("index", "integer")),
        Op("main.add_group", "main", "Create an empty group clip, or group a contiguous main-track selection (with optional pinned items).", "segmentId, groupId",
            F("segmentIds", "array<string>", desc: "Main-track selection to group; omitted creates an empty group."),
            F("overlayIds", "array<string>"),
            F("textIds", "array<string>"),
            F("audioIds", "array<string>"),
            F("index", "integer"),
            F("label", "string", nullable: true, desc: "Group clip name; also labels the group."),
            F("length", "integer", desc: "Length for an empty group clip.")),
        Op("main.update_segment", "main", "Update a main-track segment.", null,
            F("segmentId", "string", required: true),
            F("patch", "object", required: true),
            F("in", "integer", desc: "Source in-frame; mutually exclusive with length."),
            F("out", "integer", desc: "Source out-frame; mutually exclusive with length."),
            F("length", "integer", desc: "Timeline length using existing snapping; mutually exclusive with in/out."),
            F("fit", "string", enumValues: FitModes, nullable: true),
            F("label", "string", nullable: true),
            F("volume", "number"),
            F("speed", "number"),
            F("loops", "integer"),
            F("crop", "object", nullable: true, desc: "{left,top,right,bottom} or null."),
            F("blankColor", "color", nullable: true),
            F("customCode", "string")),
        Op("main.set_transition", "main", "Set or remove a segment's outgoing transition.", null,
            F("segmentId", "string", required: true),
            F("transition", "object", required: true, nullable: true, desc: "{kind, frames?, color?} or null."),
            F("kind", "string", enumValues: TransitionKinds, desc: "Inside transition."),
            F("frames", "integer"),
            F("color", "color")),
        Op("main.move", "main", "Reorder a main-track segment (same semantics as timeline drag).", null,
            F("segmentId", "string", desc: "Segment to move; or use fromIndex."),
            F("fromIndex", "integer"),
            F("toIndex", "integer", required: true, desc: "Final index after removing the item from its old position.")),
        Op("main.split", "main", "Split the clip under a frame using Edits.SplitAt.", "splitSegmentIds",
            F("frame", "integer", required: true)),
        Op("main.delete", "main", "Remove a clip from the target timeline (not from media).", null,
            F("segmentId", "string", required: true)),
        Op("main.trim_before", "main", "Non-prompting equivalent of Trim before; requires includeOtherLanes.", "warnings",
            F("frame", "integer", required: true),
            F("includeOtherLanes", "boolean", required: true)),
        Op("main.trim_after", "main", "Non-prompting equivalent of Trim after; requires includeOtherLanes.", "warnings",
            F("frame", "integer", required: true),
            F("includeOtherLanes", "boolean", required: true)),
        Op("main.ungroup", "main", "Ungroup a group clip after CanUngroup validation.", null,
            F("segmentId", "string", required: true)),

        // ---- overlay ----
        Op("overlay.add_media", "overlay", "Add a media picture overlay.", "overlayId",
            F("mediaId", "string", required: true),
            F("start", "integer", required: true),
            F("length", "integer"),
            F("lane", "integer"),
            F("in", "integer"),
            F("x", "integer"), F("y", "integer"),
            F("width", "integer", nullable: true), F("height", "integer", nullable: true),
            F("opacity", "number"), F("fadeIn", "integer"), F("fadeOut", "integer"),
            F("mode", "string", enumValues: OverlayModes), F("mask", "string", enumValues: OverlayMasks),
            F("keyColor", "color"), F("keyTolerance", "integer"),
            F("maskMediaId", "string", nullable: true),
            F("label", "string", nullable: true),
            F("customCode", "string")),
        Op("overlay.add_box", "overlay", "Add a solid-colour box overlay.", "overlayId",
            F("start", "integer", required: true), F("length", "integer"),
            F("x", "integer"), F("y", "integer"), F("width", "integer", required: true), F("height", "integer", required: true),
            F("boxColor", "color"), F("opacity", "number"), F("fadeIn", "integer"), F("fadeOut", "integer"),
            F("lane", "integer"), F("label", "string", nullable: true)),
        Op("overlay.add_blur", "overlay", "Add a blur-region overlay.", "overlayId",
            F("start", "integer", required: true), F("length", "integer"),
            F("x", "integer"), F("y", "integer"), F("width", "integer", required: true), F("height", "integer", required: true),
            F("blurStrength", "integer"), F("lane", "integer"), F("label", "string", nullable: true)),
        Op("overlay.update", "overlay", "Update editable fields of an overlay (kind is not mutated in place).", null,
            F("overlayId", "string", required: true),
            F("patch", "object", required: true),
            F("mediaId", "string"), F("in", "integer"), F("start", "integer"), F("length", "integer"),
            F("lane", "integer"), F("x", "integer"), F("y", "integer"),
            F("width", "integer", nullable: true), F("height", "integer", nullable: true),
            F("boxColor", "color"), F("blurStrength", "integer"), F("opacity", "number"),
            F("fadeIn", "integer"), F("fadeOut", "integer"),
            F("mode", "string", enumValues: OverlayModes), F("mask", "string", enumValues: OverlayMasks),
            F("keyColor", "color"), F("keyTolerance", "integer"),
            F("maskMediaId", "string", nullable: true), F("label", "string", nullable: true),
            F("customCode", "string")),
        Op("overlay.delete", "overlay", "Delete an overlay.", null,
            F("overlayId", "string", required: true)),

        // ---- text ----
        Op("text.add", "text", "Add a text item.", "textId",
            F("start", "integer", required: true), F("length", "integer"),
            F("text", "string", required: true), F("lane", "integer"),
            F("font", "string"), F("size", "number"), F("color", "color"),
            F("haloColor", "color", nullable: true, desc: "null for no outline."),
            F("bold", "boolean"), F("italic", "boolean"), F("align", "integer", desc: "Numpad alignment 1..9."),
            F("opacity", "number"), F("x", "number", nullable: true), F("y", "number", nullable: true),
            F("fadeIn", "integer"), F("fadeOut", "integer"), F("customCode", "string")),
        Op("text.update", "text", "Update a text item.", null,
            F("textId", "string", required: true),
            F("patch", "object", required: true),
            F("start", "integer"), F("length", "integer"),
            F("text", "string"), F("lane", "integer"),
            F("font", "string"), F("size", "number"), F("color", "color"),
            F("haloColor", "color", nullable: true),
            F("bold", "boolean"), F("italic", "boolean"), F("align", "integer"),
            F("opacity", "number"), F("x", "number", nullable: true), F("y", "number", nullable: true),
            F("fadeIn", "integer"), F("fadeOut", "integer"), F("customCode", "string")),
        Op("text.delete", "text", "Delete a text item.", null,
            F("textId", "string", required: true)),

        // ---- audio ----
        Op("audio.add", "audio", "Add an audio clip; length maps Out = In + length - 1.", "audioId",
            F("mediaId", "string", required: true), F("start", "integer", required: true),
            F("in", "integer"), F("length", "integer"), F("lane", "integer"),
            F("volume", "number"), F("mainVolume", "number"),
            F("fadeIn", "integer"), F("fadeOut", "integer"),
            F("label", "string", nullable: true), F("customCode", "string")),
        Op("audio.update", "audio", "Update an audio clip; length maps Out = In + length - 1.", null,
            F("audioId", "string", required: true),
            F("patch", "object", required: true),
            F("start", "integer"), F("in", "integer"), F("length", "integer"), F("lane", "integer"),
            F("volume", "number"), F("mainVolume", "number"),
            F("fadeIn", "integer"), F("fadeOut", "integer"),
            F("label", "string", nullable: true), F("customCode", "string")),
        Op("audio.delete", "audio", "Delete an audio clip.", null,
            F("audioId", "string", required: true)),

        // ---- motion ----
        Op("motion.enable", "motion", "Enable position animation from the current static position.", null,
            F("itemKind", "string", required: true, enumValues: ItemKinds),
            F("itemId", "string", required: true)),
        Op("motion.remove", "motion", "Remove position animation, optionally preserving the shown position at a frame.", null,
            F("itemKind", "string", required: true, enumValues: ItemKinds),
            F("itemId", "string", required: true),
            F("atFrame", "integer", desc: "Timeline frame whose shown position is preserved.")),
        Op("motion.set_position", "motion", "Set a static item's X/Y, or create/update a keyframe at a timeline frame.", null,
            F("itemKind", "string", required: true, enumValues: ItemKinds),
            F("itemId", "string", required: true),
            F("frame", "integer", required: true, desc: "Timeline frame (converted to local keyframe frame)."),
            F("x", "integer", required: true), F("y", "integer", required: true),
            F("easing", "string", enumValues: Easings)),
        Op("motion.set_keyframes", "motion", "Bulk-replace an item's motion keyframes (enables animation, or clears when empty).", null,
            F("itemKind", "string", required: true, enumValues: ItemKinds),
            F("itemId", "string", required: true),
            F("keyframes", "array<object>", required: true, desc: "[{frame,x,y,easing?}] in timeline frames.")),
        Op("motion.add_keyframe", "motion", "Add a hold/interpolated keyframe at a timeline frame like the motion inspector.", null,
            F("itemKind", "string", required: true, enumValues: ItemKinds),
            F("itemId", "string", required: true), F("frame", "integer", required: true)),
        Op("motion.delete_keyframe", "motion", "Delete a motion keyframe at a timeline frame.", null,
            F("itemKind", "string", required: true, enumValues: ItemKinds),
            F("itemId", "string", required: true), F("frame", "integer", required: true)),
        Op("motion.set_easing", "motion", "Set the easing of a motion keyframe at a timeline frame.", null,
            F("itemKind", "string", required: true, enumValues: ItemKinds),
            F("itemId", "string", required: true), F("frame", "integer", required: true),
            F("easing", "string", required: true, enumValues: Easings)),
    ];

    private static OperationDescription Op(string name, string category, string summary, string? returns,
        params OperationField[] fields)
    {
        var list = new List<OperationField>
        {
            new() { Name = "op", Type = "string", Required = true, Enum = [name], Description = "Operation name." },
            new() { Name = "as", Type = "string", Description = "Batch alias; later operations may reference \"$alias\" in id fields." },
            new() { Name = "timelineId", Type = "string", Description = "\"root\" or a group id; omitted uses the current/batch timeline." },
        };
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
