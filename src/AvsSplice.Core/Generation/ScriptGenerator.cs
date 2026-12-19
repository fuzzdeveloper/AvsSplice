// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Text;
using AvsSplice.Core.Model;
using static AvsSplice.Core.Generation.AvsSyntax;

namespace AvsSplice.Core.Generation;

public sealed class GeneratorOptions
{
    /// <summary>Full path to ffms2.dll (always loaded when FFMS2 is selected).</summary>
    public string? Ffms2Path { get; set; }
    /// <summary>Full path to LSMASHSource.dll (its dependent FFmpeg DLLs stay beside it).</summary>
    public string? LsmashPath { get; set; }
    /// <summary>Full path to ImageSeq.dll, which provides ImageSource for still images. Always
    /// loaded (before the source plugin) so custom code can use it too, even without image media.</summary>
    public string? ImageSeqPath { get; set; }
    /// <summary>Path of the project, for the header comment.</summary>
    public string? ProjectPath { get; set; }
    /// <summary>
    /// Preview only: build the graph in 4:4:4 instead of the project's subsampled format.
    /// AviSynth resolves chroma placement (and the matrix for RGB/YUV conversions) by fetching
    /// frame 0 of the clip passed to each conversion, and Overlay/Subtitle do the same, so every
    /// trimmed overlay or text position decodes a frame while the script is merely evaluated.
    /// On long-GOP sources that frame can be a whole GOP away from a keyframe, which dominates
    /// preview open time. 4:4:4 has no chroma placement to resolve, so nothing is decoded. Saved
    /// and exported scripts keep the project format; <see cref="ProjectSettings.PreviewInYv24"/>
    /// is the user's switch for it.
    /// </summary>
    public bool Render444 { get; set; }
}

public sealed class GeneratedScript
{
    public string Text { get; init; } = "";
    /// <summary>Problems that make the script unusable (it still renders a placeholder).</summary>
    public IReadOnlyList<ScriptProblem> Errors { get; init; } = [];
    /// <summary>Things that work but may not be what the user wants.</summary>
    public IReadOnlyList<ScriptProblem> Warnings { get; init; } = [];
    /// <summary>Total length of the timeline in frames.</summary>
    public int FrameCount { get; init; }
}

/// <summary>
/// Turns a <see cref="Project"/> into a readable AviSynth script.
/// Main-track media are normalized to the project format (size, fps, pixel type,
/// audio rate/channels; silence added if missing) so that ++ and Dissolve are safe.
/// </summary>
public sealed class ScriptGenerator
{
    private readonly Project _project;
    private readonly ProjectSettings _s;
    private readonly GeneratorOptions _options;
    private readonly List<ScriptProblem> _errors = [];
    private readonly List<ScriptProblem> _warnings = [];
    private readonly StringBuilder _sb = new();
    private bool _emittedDownmix51;

    private ScriptGenerator(Project project, GeneratorOptions options)
    {
        _project = project;
        _s = project.Settings;
        _options = options;
    }

    public static GeneratedScript Generate(Project project, GeneratorOptions? options = null) =>
        new ScriptGenerator(project, options ?? new()).GenerateTimeline();

    /// <summary>
    /// Full-length source preview: normalized video for picking in/out points, or audio over
    /// a blank picture for the player transport.
    /// </summary>
    public static GeneratedScript GenerateMediaPreview(Project project, MediaItem media, FitMode? fit = null, GeneratorOptions? options = null) =>
        new ScriptGenerator(project, options ?? new()).GenerateSingleMedia(media, fit);

    // ---- Timeline --------------------------------------------------------------------

    private readonly List<(string Var, MediaItem Media, FitMode Fit, CropRect? Crop, int Frames)> _sources = [];
    private readonly List<MediaItem> _audioMedia = [];
    private readonly List<(string Var, MediaItem Media, bool AsMask, int Frames)> _overlaySources = [];
    /// <summary>Sanitized unique base stem for each media item (assigned in media-bin order).</summary>
    private readonly Dictionary<MediaItem, string> _mediaStems = [];
    /// <summary>Unique AviSynth function name for each group.</summary>
    private readonly Dictionary<string, string> _groupFuncs = new(StringComparer.Ordinal);
    /// <summary>Media variables each group function takes as parameters (its whole subtree).</summary>
    private readonly Dictionary<string, List<string>> _groupArgs = new(StringComparer.Ordinal);
    private string _indent = "";
    private string _problemGroup = "";
    private string _problemTimelineId = "";
    private string _problemItemId = "";
    /// <summary>First timeline/item that needed each generated media variable, for media-load problem context.</summary>
    private readonly Dictionary<string, (string TimelineId, string ItemId)> _varContext = new(StringComparer.Ordinal);

    /// <summary>Wrapper function for each item with custom code, and the code itself.</summary>
    private readonly Dictionary<object, string> _customNames = new();
    private readonly List<(string Name, string Code)> _customFunctions = [];
    /// <summary>Overlay motion helpers, written while the timelines are emitted and inserted ahead of the group functions.</summary>
    private readonly StringBuilder _motion = new();
    private int _motionCount;
    private int _motionInsertAt = -1;

    /// <summary>Validation result and emission plan for one timeline (the project's or a group's).</summary>
    private sealed class TimelineData
    {
        public Timeline Tl = null!;
        public Group? Group;
        public List<Segment> Valid = [];
        public List<string> Vars = [];
        /// <summary>Source frames used (a group clip's window, clamped to its content).</summary>
        public Dictionary<Segment, int> Sizes = [];
        /// <summary>Timeline frames the segment takes (after speed/loops).</summary>
        public Dictionary<Segment, int> Lengths = [];
        public List<(AudioClip Clip, MediaItem Media)> Audio = [];
        public List<TextItem> Texts = [];
        public List<(OverlayItem Item, MediaItem? Media, MediaItem? MaskMedia)> Overlays = [];
    }

    private GeneratedScript GenerateTimeline()
    {
        AssignMediaStems();
        var groups = CollectGroups(_project.Timeline);
        AssignGroupFuncs(groups);
        var data = new List<TimelineData> { BuildTimeline(_project.Timeline, null) };
        foreach (var g in groups) data.Add(BuildTimeline(g.Content, g));
        return EmitScript(groups, data, data[0]);
    }

    /// <summary>Generates only what is needed to preview one group (its nested groups and media).</summary>
    public static GeneratedScript GenerateGroup(Project project, Group group, GeneratorOptions? options = null) =>
        new ScriptGenerator(project, options ?? new()).GenerateSingleGroup(group);

    private GeneratedScript GenerateSingleGroup(Group group)
    {
        AssignMediaStems();
        var groups = CollectGroups(group.Content);
        groups.Add(group);
        AssignGroupFuncs(groups);
        var data = groups.Select(g => BuildTimeline(g.Content, g)).ToList();
        int frames = GroupOutputLength(group);
        if (HasNoGroupVideo(group))
        {
            _problemGroup = "";
            _problemTimelineId = group.Id;
            _problemItemId = "";
            Error(ScriptProblemKind.Video, "", $"Group \"{_project.GroupLabel(group)}\" has no video clips — add one to fix it.");
        }
        return EmitScript(groups, data, null, group, frames);
    }

    /// <summary>
    /// Assigns a stable, unique sanitized stem to every media item in bin order so variable names
    /// stay readable and don't shift when clips are reordered on the timeline.
    /// </summary>
    private void AssignMediaStems(MediaItem? extra = null)
    {
        _mediaStems.Clear();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Assign(MediaItem m)
        {
            if (_mediaStems.ContainsKey(m)) return;
            string stem = SanitizeIdentifierPart(Path.GetFileNameWithoutExtension(m.Path));
            if (stem.Length == 0) stem = SanitizeIdentifierPart(m.Id);
            if (stem.Length == 0) stem = "media";
            string unique = stem;
            for (int k = 2; !used.Add(unique); k++) unique = $"{stem}_{k}";
            _mediaStems[m] = unique;
        }
        foreach (var m in _project.Media) Assign(m);
        if (extra != null) Assign(extra);
    }

    private string MediaStem(MediaItem m)
    {
        if (_mediaStems.TryGetValue(m, out var stem)) return stem;
        AssignMediaStems(m);
        return _mediaStems[m];
    }

    /// <summary>
    /// Assigns a unique <c>avssplice_group_*</c> function name for each group based on its label,
    /// deduplicating in case a hand-edited project file still has a duplicate or blank label.
    /// </summary>
    private void AssignGroupFuncs(List<Group> groups)
    {
        _groupFuncs.Clear();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in groups)
        {
            string stem = SanitizeIdentifierPart(_project.GroupLabel(g));
            if (stem.Length == 0) stem = "group";
            string name = Prefix + "group_" + stem;
            string unique = name;
            for (int k = 2; !used.Add(unique); k++) unique = $"{name}_{k}";
            _groupFuncs[g.Id] = unique;
        }
    }

    private static bool HasNoGroupVideo(Group group) =>
        group.Content.Main.Count == 0 || group.Content.LayoutMain().Length <= 0;

    // An empty group's stored parent window still reserves time. Include hidden In frames
    // so the parent's normal trim/speed/loop pipeline can keep that exact placement.
    private int GroupOutputLength(Group group) => HasNoGroupVideo(group)
        ? _project.AllTimelines().SelectMany(t => t.Main).Where(s => s.GroupId == group.Id)
            .Select(s => s.Out + 1).DefaultIfEmpty(Math.Max(1, _s.Fps.FramesFor(1))).Max()
        : group.Content.LayoutMain().Length;

    private string GroupFunc(Group g) =>
        _groupFuncs.TryGetValue(g.Id, out var name) ? name : Prefix + "group_" + (SanitizeIdentifierPart(_project.GroupLabel(g)) is { Length: > 0 } s ? s : "group");

    /// <summary>Groups reachable from a timeline, innermost first (so functions are defined before use).</summary>
    private List<Group> CollectGroups(Timeline root)
    {
        var result = new List<Group>();
        var seen = new HashSet<string>();
        void Visit(Timeline tl)
        {
            foreach (var seg in tl.Main)
            {
                if (seg.GroupId is not { } id || !seen.Add(id)) continue;
                if (_project.FindGroup(id) is not { } g) continue;
                Visit(g.Content);
                result.Add(g);
            }
        }
        Visit(root);
        return result;
    }

    private GeneratedScript EmitScript(List<Group> groups, List<TimelineData> data, TimelineData? top,
        Group? previewGroup = null, int previewFrames = 0)
    {
        _problemGroup = "";
        _problemTimelineId = "";
        _problemItemId = "";
        ComputeGroupArgs(groups, data);
        Header();
        EmitSourcePreamble(_sources.Select(x => x.Media).Concat(_audioMedia)
            .Concat(_overlaySources.Select(x => x.Media))
            .Concat(_sources.Select(x => AudioReplacement(x.Media)).OfType<MediaItem>()));
        EmitMediaLoads();
        EmitCustomFunctions();
        _motionInsertAt = _sb.Length;
        foreach (var g in groups)
            EmitGroupFunction(data.First(d => d.Group == g));
        int frames = previewFrames;
        _indent = "";
        if (previewGroup != null) Line($"return {GroupCall(previewGroup)}");
        else if (top != null) frames = EmitTimelineBody(top);
        return Result(frames);
    }

    private void EmitGroupFunction(TimelineData d)
    {
        _indent = "";
        Line($"function {GroupFunc(d.Group!)}({GroupParams(d.Group!)}) {{");
        _indent = "    ";
        EmitTimelineBody(d);
        _indent = "";
        Line("}");
        Line();
    }

    /// <summary>
    /// AviSynth variables at the top of a script are not visible inside a function, and relying
    /// on globals would leak them into scripts that Import() our output. So every group function
    /// takes the media clips used anywhere in its subtree as parameters (untyped `clip`).
    /// </summary>
    private void ComputeGroupArgs(List<Group> groups, List<TimelineData> data)
    {
        _groupArgs.Clear();
        foreach (var g in groups)
        {
            var d = data.First(x => x.Group == g);
            var args = new List<string>();
            void Add(string v) { if (!args.Contains(v)) args.Add(v); }

            foreach (var seg in d.Valid)
            {
                if (seg.IsGroup)
                {
                    if (seg.GroupId is { } id && _groupArgs.TryGetValue(id, out var nested))
                        foreach (var v in nested) Add(v);
                    continue;
                }
                if (seg.IsBlank || _project.FindMedia(seg.MediaId) is not { } media) continue;
                var src = _sources.FirstOrDefault(x => x.Media == media && x.Fit == (seg.Fit ?? _s.Fit) && x.Crop == NormCrop(seg.Crop));
                if (!string.IsNullOrEmpty(src.Var)) Add(src.Var);
            }
            foreach (var (_, media) in d.Audio) Add(AudioVar(media));
            foreach (var (_, media, mask) in d.Overlays)
            {
                if (media != null) Add(OverlayVar(media, false));
                if (mask != null) Add(OverlayVar(mask, true));
            }
            _groupArgs[g.Id] = args;
        }
    }

    private string GroupParams(Group g) =>
        _groupArgs.TryGetValue(g.Id, out var args) ? string.Join(", ", args.Select(v => "clip " + v)) : "";

    private string GroupCall(Group g) =>
        $"{GroupFunc(g)}({(_groupArgs.TryGetValue(g.Id, out var args) ? string.Join(", ", args) : "")})";

    private static bool HasCode(string? code) => !string.IsNullOrWhiteSpace(code);

    /// <summary>
    /// Registers an item's custom code under a unique wrapper function. The wrapper keeps the
    /// user's local variables out of the generated script and gives them <c>last</c>, which a
    /// user-defined AviSynth function does not otherwise have.
    /// </summary>
    private void NeedCustomFunction(object item, string code)
    {
        if (_customNames.ContainsKey(item)) return;
        string name = $"{Prefix}custom_{_customFunctions.Count + 1}";
        _customNames[item] = name;
        _customFunctions.Add((name, code));
    }

    private string CustomName(object item) => _customNames[item];

    /// <summary>
    /// Emits one wrapper function per item that has custom code. They are all at top level and
    /// before the group functions, so item code inside a group can call opening-code helpers
    /// (functions are visible inside functions; ordinary top-level variables are not).
    /// </summary>
    private void EmitCustomFunctions()
    {
        if (_customFunctions.Count == 0) return;
        Line("# ---- per-item custom code ----");
        foreach (var (name, code) in _customFunctions)
        {
            Line($"function {name}(clip {Prefix}custom_input) {{");
            _indent = "    ";
            Line($"last = {Prefix}custom_input");
            EmitUserCode(code, "");
            Line("return last");
            _indent = "";
            Line("}");
            Line();
        }
    }

    /// <summary>Emits trusted user code line by line, preserving its own indentation.</summary>
    private void EmitUserCode(string code, string extraIndent)
    {
        string text = NormalizeNewlines(code).TrimEnd('\n');
        foreach (string raw in text.Split('\n'))
        {
            if (raw.Length == 0) Line();
            else Line(extraIndent + raw);
        }
    }

    private static string NormalizeNewlines(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');

    private void EmitMediaLoads()
    {
        // Emit audio-track media ahead of main-track media so videos that are also used on an
        // audio track (or whose audio is replaced by an audio-track item) can reuse the same
        // decoded audio variable without opening the file twice.
        if (_audioMedia.Count > 0)
        {
            Line("# ---- audio media ----");
            foreach (var m in _audioMedia)
            {
                Line($"# {AudioVar(m)}: {Comment(m.FileName)}{(m.Info != null ? $" ({Comment(m.Info.ToString())})" : "")}");
                EmitAudioLoad(AudioVar(m), m);
            }
            Line();
        }
        if (_sources.Count > 0)
        {
            Line("# ---- video media (normalized to project format) ----");
            foreach (var src in _sources)
            {
                EmitMedia(src.Var, src.Media, src.Fit, src.Frames, src.Crop);
                Line();
            }
        }
        if (_overlaySources.Count > 0)
        {
            Line("# ---- overlay media (native size, not fitted to the project) ----");
            foreach (var src in _overlaySources)
            {
                EmitOverlaySource(src.Var, src.Media, src.AsMask, src.Frames);
                Line();
            }
        }
    }

    private void NeedMainSource(MediaItem media, FitMode fit, CropRect? crop, int frames)
    {
        int idx = _sources.FindIndex(x => x.Media == media && x.Fit == fit && x.Crop == crop);
        if (idx < 0)
        {
            string v = VideoVar(media);
            if (_sources.Any(x => x.Media == media && x.Fit != fit)) v += "_" + fit.ToString().ToLowerInvariant();
            if (crop != null) v += "_crop";
            string unique = v;
            for (int k = 2; _sources.Any(x => x.Var == unique); k++) unique = $"{v}_{k}";
            _sources.Add((unique, media, fit, crop, frames));
            RecordVarContext(unique);
            NeedMainSourceAudio(media);
        }
        else if (_sources[idx].Frames < frames)
        {
            _sources[idx] = _sources[idx] with { Frames = frames };
        }
    }

    private void NeedMainSourceAudio(MediaItem media)
    {
        if (media.Kind != MediaKind.Video) return;
        if (media.AudioReplacementId != null && AudioReplacement(media) is { } rep)
        {
            if (!_audioMedia.Contains(rep)) _audioMedia.Add(rep);
            RecordVarContext(AudioVar(rep));
            return;
        }
        if (media.Info == null || media.Info.HasAudio)
        {
            if (!_audioMedia.Contains(media)) _audioMedia.Add(media);
            RecordVarContext(AudioVar(media));
        }
    }

    private void NeedOverlaySource(MediaItem m, bool asMask, int frames)
    {
        int idx = _overlaySources.FindIndex(x => x.Media == m && x.AsMask == asMask);
        string v = OverlayVar(m, asMask);
        if (idx < 0) _overlaySources.Add((v, m, asMask, frames));
        else if (_overlaySources[idx].Frames < frames) _overlaySources[idx] = _overlaySources[idx] with { Frames = frames };
        RecordVarContext(v);
    }

    private void RecordVarContext(string variable)
    {
        if (variable.Length == 0 || _problemItemId.Length == 0 || _varContext.ContainsKey(variable)) return;
        _varContext[variable] = (_problemTimelineId, _problemItemId);
    }

    private TimelineData BuildTimeline(Timeline tl, Group? group)
    {
        _problemGroup = group == null ? "" : _project.GroupLabel(group);
        _problemTimelineId = group?.Id ?? "root";
        _problemItemId = "";
        var d = new TimelineData { Tl = tl, Group = group };

        foreach (var seg in tl.Main)
        {
            _problemItemId = seg.Id;
            if (seg.IsGroup)
            {
                var g = _project.FindGroup(seg.GroupId);
                if (g == null) { Error(ScriptProblemKind.Video, "", $"Segment {seg.Id} refers to missing group '{seg.GroupId}'."); continue; }
                int contentLength = GroupOutputLength(g);
                string clipName = _project.ClipName(seg);
                if (HasNoGroupVideo(g))
                    Error(ScriptProblemKind.Video, "", $"Group clip \"{clipName}\" has no video clips inside it.");
                if (seg.In < 0 || seg.Out < seg.In)
                { Error(ScriptProblemKind.Video, "", $"Group clip \"{clipName}\" has an invalid trim {seg.In}..{seg.Out}."); continue; }
                if (!(seg.Speed > 0) || double.IsInfinity(seg.Speed))
                { Error(ScriptProblemKind.Video, "", $"Group clip \"{clipName}\" has an invalid speed {seg.Speed}."); continue; }
                if (seg.Loops < 1)
                { Error(ScriptProblemKind.Video, "", $"Group clip \"{clipName}\" has an invalid loop count {seg.Loops}."); continue; }
                int outFrame = seg.Out;
                if (outFrame >= contentLength)
                {
                    Warn(ScriptProblemKind.Video, "", $"Group clip \"{clipName}\" is trimmed past the end of the group ({contentLength} frames); limited.");
                    outFrame = contentLength - 1;
                }
                int inFrame = seg.In;
                if (inFrame > outFrame)
                { Error(ScriptProblemKind.Video, "", $"Group clip \"{clipName}\" starts past the end of the group."); continue; }
                int srcLen = outFrame - inFrame + 1;
                int len = seg.SpeedLength(srcLen) * seg.Loops;
                if (len <= 0) { Error(ScriptProblemKind.Video, "", $"Group clip \"{clipName}\" is too short for speed {Float(seg.Speed)}."); continue; }
                d.Valid.Add(seg);
                d.Sizes[seg] = srcLen;
                d.Lengths[seg] = len;
                if (HasCode(seg.CustomCode)) NeedCustomFunction(seg, seg.CustomCode);
                continue;
            }

            var media = _project.FindMedia(seg.MediaId);
            if (!seg.IsBlank && media == null) { Error(ScriptProblemKind.Video, "", $"Segment {seg.Id} refers to missing media '{seg.MediaId}'."); continue; }
            if (!seg.IsBlank && media!.Kind == MediaKind.Audio) { Error(ScriptProblemKind.Video, "", $"{media.FileName} is audio-only and can't be on the main track."); continue; }
            string name = seg.IsBlank ? "Blank clip" : media!.FileName;
            if (seg.In < 0 || seg.Out < seg.In) { Error(ScriptProblemKind.Video, "", $"Segment {seg.Id} ({name}) has an invalid range {seg.In}..{seg.Out}."); continue; }
            if (!(seg.Speed > 0) || double.IsInfinity(seg.Speed)) { Error(ScriptProblemKind.Video, "", $"Segment {seg.Id} ({name}) has an invalid speed {seg.Speed}."); continue; }
            if (seg.Loops < 1) { Error(ScriptProblemKind.Video, "", $"Segment {seg.Id} ({name}) has an invalid loop count {seg.Loops}."); continue; }
            if (seg.Length <= 0) { Error(ScriptProblemKind.Video, "", $"Segment {seg.Id} ({name}) is too short for speed {Float(seg.Speed)} (no frames left)."); continue; }
            if (seg.Crop is { } c && (c.Left < 0 || c.Top < 0 || c.Right < 0 || c.Bottom < 0)) { Error(ScriptProblemKind.Video, "", $"Segment {seg.Id} ({name}) has a negative crop."); continue; }
            if (seg.BlankColor is < 0 or > 0xFFFFFF) { Error(ScriptProblemKind.Video, "", $"Segment {seg.Id} has an invalid blank-clip colour."); continue; }

            d.Valid.Add(seg);
            d.Sizes[seg] = seg.SourceLength;
            d.Lengths[seg] = seg.Length;
            if (HasCode(seg.CustomCode)) NeedCustomFunction(seg, seg.CustomCode);
            if (seg.IsBlank || media == null) continue;
            NeedMainSource(media, seg.Fit ?? _s.Fit, NormCrop(seg.Crop), seg.Out + 1);
        }

        foreach (var a in tl.Audio)
        {
            _problemItemId = a.Id;
            var media = _project.FindMedia(a.MediaId);
            if (media == null) { Error(ScriptProblemKind.Audio, "", $"Audio clip {a.Id} refers to missing media '{a.MediaId}'."); continue; }
            if (!media.CanProvideAudio) { Error(ScriptProblemKind.Audio, "", $"{media.FileName} has no audio."); continue; }
            if (a.In < 0 || a.Out < a.In || a.Start < 0) { Error(ScriptProblemKind.Audio, "", $"Audio clip {a.Id} ({media.FileName}) has an invalid range."); continue; }
            d.Audio.Add((a, media));
            if (HasCode(a.CustomCode)) NeedCustomFunction(a, a.CustomCode);
            RecordVarContext(AudioVar(media));
            if (!_audioMedia.Contains(media)) _audioMedia.Add(media);
        }

        d.Texts.AddRange(tl.Texts.Where(t => t.Length > 0 && t.Start >= 0 && t.Text.Length > 0));
        foreach (var t in d.Texts)
            if (HasCode(t.CustomCode)) NeedCustomFunction(t, t.CustomCode);

        foreach (var o in tl.Overlays)
        {
            _problemItemId = o.Id;
            if (o.Length <= 0) { Error(ScriptProblemKind.Overlay, "", $"Overlay {OverlayLabel(o)} has no length."); continue; }
            if (o.Start < 0) { Error(ScriptProblemKind.Overlay, "", $"Overlay {OverlayLabel(o)} starts before the start of the timeline."); continue; }
            MediaItem? media = null, maskMedia = null;
            if (o.Kind == OverlayKind.Media)
            {
                media = _project.FindMedia(o.MediaId);
                if (media == null) { Error(ScriptProblemKind.Overlay, "", $"Overlay {OverlayLabel(o)} refers to missing media '{o.MediaId}'."); continue; }
                if (media.Kind == MediaKind.Audio) { Error(ScriptProblemKind.Overlay, "", $"{media.FileName} is audio-only and can't be used as an overlay."); continue; }
            }
            else if (o.Width is not > 0 || o.Height is not > 0)
            {
                Error(ScriptProblemKind.Overlay, "", $"Overlay {OverlayLabel(o)} ({o.Kind.ToString().ToLowerInvariant()}) needs a positive width and height.");
                continue;
            }
            if (o.Mask == OverlayMask.MaskClip && o.Kind != OverlayKind.Blur)
            {
                maskMedia = _project.FindMedia(o.MaskMediaId ?? "");
                if (maskMedia == null) { Error(ScriptProblemKind.Overlay, "", $"Overlay {OverlayLabel(o)} has no mask media (or it is missing)."); continue; }
                if (maskMedia.Kind == MediaKind.Audio) { Error(ScriptProblemKind.Overlay, "", $"{maskMedia.FileName} is audio-only and can't supply a mask."); continue; }
            }
            d.Overlays.Add((o, media, maskMedia));
            if (HasCode(o.CustomCode)) NeedCustomFunction(o, o.CustomCode);
            if (media != null) NeedOverlaySource(media, false, OverlayIn(o, media) + o.Length);
            if (maskMedia != null) NeedOverlaySource(maskMedia, true, OverlayIn(o, maskMedia) + o.Length);
        }
        _problemItemId = "";
        return d;
    }

    /// <summary>Emits the statements that build one timeline (the project's or a group function's body).</summary>
    private int EmitTimelineBody(TimelineData d)
    {
        _problemGroup = d.Group == null ? "" : _project.GroupLabel(d.Group);
        _problemTimelineId = d.Group?.Id ?? "root";
        _problemItemId = "";
        int length;

        if (d.Group is { } group && HasNoGroupVideo(group))
        {
            length = GroupOutputLength(group);
            Line("# ---- empty group: placeholder ----");
            // ColorBars supplies a test tone by default: discard it, then attach project silence.
            // Repeat one frame rather than relying on the source's default duration.
            string picture = $"ColorBars(width={_s.Width}, height={_s.Height}, pixel_type=\"RGB32\").KillAudio()" +
                $".Trim(0, length=1).Loop({length}).AssumeFPS({_s.Fps.Num}, {_s.Fps.Den})";
            if (RenderPixelType != PixelType.RGB32)
                picture += $".ConvertTo{RenderPixelType}(matrix=\"{(_s.Height >= 720 ? "Rec709" : "Rec601")}\")";
            Line(picture);
            Line($"AudioDub(last, BlankClip(last, audio_rate={_s.AudioRate}, channels={_s.AudioChannels}, sample_type=\"float\"))");
            EmitOverlays(length, d.Audio, d.Texts, d.Overlays, d.Tl);
            EmitTimelineEnd(d);
            return length;
        }

        if (d.Valid.Count == 0)
        {
            int end = d.Texts.Select(t => t.End + 1).Concat(d.Audio.Select(x => x.Clip.End + 1))
                .Concat(d.Overlays.Select(x => x.Item.End + 1)).DefaultIfEmpty(0).Max();
            if (end == 0)
            {
                EmitEmpty();
                EmitTimelineEnd(d);
                return 0;
            }
            Line("# ---- main track (empty) ----");
            Line($"BlankClip(length={end}, width={_s.Width}, height={_s.Height}, fps={_s.Fps.Num}, fps_denominator={_s.Fps.Den}, " +
                 $"pixel_type={Quote(RenderPixelType.ToString())}, audio_rate={_s.AudioRate}, channels={_s.AudioChannels}, sample_type=\"float\", color={Color(_s.BorderColor)})");
            length = end;
            EmitOverlays(length, d.Audio, d.Texts, d.Overlays, d.Tl);
            EmitTimelineEnd(d);
            return length;
        }

        Line("# ---- main track ----");
        bool single = d.Valid.Count == 1;
        for (int i = 0; i < d.Valid.Count; i++)
        {
            var seg = d.Valid[i];
            _problemItemId = seg.Id;
            var media = seg.IsGroup ? null : seg.IsBlank ? null : _project.FindMedia(seg.MediaId);
            int srcLen = d.Sizes[seg];
            string sv = $"{Prefix}seg_{i + 1}";
            d.Vars.Add(sv);

            string label = seg.Label is { Length: > 0 } l ? $" \"{Comment(l)}\"" : "";
            string source;
            if (seg.IsGroup)
            {
                var g = _project.FindGroup(seg.GroupId)!;
                source = $"{GroupCall(g)}.Trim({seg.In}, length={srcLen})";
            }
            else if (seg.IsBlank)
            {
                // Uniform colour: generate exactly the frames used instead of trimming a longer clip.
                source = $"BlankClip(length={srcLen}, width={_s.Width}, height={_s.Height}, fps={_s.Fps.Num}, fps_denominator={_s.Fps.Den}, " +
                         $"pixel_type={Quote(RenderPixelType.ToString())}, audio_rate={_s.AudioRate}, channels={_s.AudioChannels}, sample_type=\"float\", color={Color(seg.BlankColor!.Value)})";
            }
            else
            {
                if (media!.FramesAt(_s.Fps) is int total && seg.Out >= total)
                    Warn(ScriptProblemKind.Video, sv, $"{media.FileName} ends at frame {seg.Out}, past the end of the media ({(media.IsMeasured(_s.Fps) ? "" : "~")}{total} frames).");
                var fit = seg.Fit ?? _s.Fit;
                var crop = NormCrop(seg.Crop);
                source = $"{_sources.First(x => x.Media == media && x.Fit == fit && x.Crop == crop).Var}.Trim({seg.In}, length={srcLen})";
            }

            var fx = new List<string>();
            var notes = new List<string>();
            if (seg.HasSpeed)
            {
                var (sn, sd) = seg.SpeedRatio;
                var fast = new Rational(_s.Fps.Num * sn, _s.Fps.Den * sd);
                fx.Add($".AssumeFPS({fast.Num}, {fast.Den}, sync_audio=true).ChangeFPS({_s.Fps.Num}, {_s.Fps.Den}).ResampleAudio({_s.AudioRate}).Trim(0, length={seg.SpeedLength(srcLen)})");
                notes.Add($"speed {Float((double)sn / sd)}x");
            }
            if (seg.Loops > 1)
            {
                fx.Add($".Loop({seg.Loops})");
                notes.Add($"plays {seg.Loops} times");
            }
            if (Math.Abs(seg.Volume - 1) > 1e-9) fx.Add($".Amplify({Float(Math.Max(0, seg.Volume))})");
            int segLen = d.Lengths[seg];
            string extra = notes.Count > 0 ? $" ({string.Join(", ", notes)}: {segLen} frames)" : "";
            string what = seg.IsGroup ? "group" : seg.IsBlank ? "Blank clip" : media!.FileName;
            string expr = source + string.Concat(fx);
            string comment = $"  # seg {i + 1}{label}: {what} [{seg.In}..{seg.In + srcLen - 1}]{extra}";
            if (HasCode(seg.CustomCode))
            {
                expr = $"{CustomName(seg)}({expr})";
                comment += " + custom code";
            }
            // A lone segment is the timeline: write it as a bare statement (it becomes `last`).
            Line(single ? expr + comment : $"{sv} = {expr}{comment}");
        }

        length = d.Lengths[d.Valid[0]];
        if (!single) Line();

        // Joins are written as few statements as possible: cuts chain with ++, consecutive
        // dissolves of the same length share one multi-clip Dissolve (AviSynth applies it pairwise,
        // left to right). A dissolve or fade after a cut starts a new statement from `last`.
        string head = d.Vars[0];
        List<string>? dissolve = null;
        int dissolveFrames = 0;
        var tail = new List<string>();
        void Flush()
        {
            var fragments = new List<string>();
            int pieces = tail.Count + 1;
            if (dissolve != null)
            {
                pieces += dissolve.Count - 1;
                for (int k = 0; k < dissolve.Count; k++)
                    fragments.Add(k == 0 ? $"Dissolve({dissolve[k]},"
                        : k == dissolve.Count - 1 ? $" {dissolve[k]}, {dissolveFrames})" : $" {dissolve[k]},");
            }
            else fragments.Add(head);
            fragments.AddRange(tail.Select(t => " ++ " + t));
            EmitWrapped(fragments, pieces);
            head = "last";
            dissolve = null;
            tail.Clear();
        }
        for (int i = 1; i < d.Valid.Count; i++)
        {
            var prev = d.Valid[i - 1];
            var cur = d.Valid[i];
            _problemItemId = prev.Id;
            var t = prev.TransitionOut;
            string sv = d.Vars[i];
            int prevLen = d.Lengths[prev], curLen = d.Lengths[cur];
            switch (t?.Kind ?? TransitionKind.Cut)
            {
                case TransitionKind.Dissolve when t!.Frames > 0:
                {
                    int n = t.Frames;
                    int max = Math.Min(prevLen, curLen);
                    if (n > max)
                    {
                        Warn(ScriptProblemKind.Video, "", $"Dissolve between segments {i} and {i + 1} shortened from {n} to {max} frames (segments too short).");
                        n = max;
                    }
                    if (tail.Count == 0 && dissolve != null && dissolveFrames == n) dissolve.Add(sv);
                    else
                    {
                        if (tail.Count > 0 || dissolve != null) Flush();
                        dissolve = [head, sv];
                        dissolveFrames = n;
                    }
                    length += curLen - n;
                    break;
                }
                case TransitionKind.FadeOutFadeIn when t!.Frames > 0:
                {
                    int nOut = Math.Min(t.Frames, prevLen);
                    int nIn = Math.Min(t.Frames, curLen);
                    if (nOut < t.Frames || nIn < t.Frames)
                        Warn(ScriptProblemKind.Video, "", $"FadeOut → FadeIn between segments {i} and {i + 1} shortened (segments too short).");
                    // The fade-out covers everything joined so far, so it needs a single clip to apply to.
                    if (tail.Count > 0 || dissolve != null) Flush();
                    head = $"{head}.FadeOut0({nOut}, color={Color(t.Color)})";
                    tail.Add($"{sv}.FadeIn0({nIn}, color={Color(t.Color)})");
                    length += curLen;
                    break;
                }
                case TransitionKind.FadeOutCut when t!.Frames > 0:
                {
                    int nOut = Math.Min(t.Frames, prevLen);
                    if (nOut < t.Frames)
                        Warn(ScriptProblemKind.Video, "", $"FadeOut → Cut between segments {i} and {i + 1} shortened (segment too short).");
                    // The fade-out covers everything joined so far, so it needs a single clip to apply to.
                    if (tail.Count > 0 || dissolve != null) Flush();
                    head = $"{head}.FadeOut0({nOut}, color={Color(t.Color)})";
                    tail.Add(sv);
                    length += curLen;
                    break;
                }
                case TransitionKind.CutFadeIn when t!.Frames > 0:
                {
                    int nIn = Math.Min(t.Frames, curLen);
                    if (nIn < t.Frames)
                        Warn(ScriptProblemKind.Video, "", $"Cut → FadeIn between segments {i} and {i + 1} shortened (segment too short).");
                    tail.Add($"{sv}.FadeIn0({nIn}, color={Color(t.Color)})");
                    length += curLen;
                    break;
                }
                default:
                    tail.Add(sv);
                    length += curLen;
                    break;
            }
        }
        if (!single) Flush();
        _problemItemId = "";

        EmitOverlays(length, d.Audio, d.Texts, d.Overlays, d.Tl);
        EmitTimelineEnd(d);
        return length;
    }

    /// <summary>
    /// Ends one timeline body: the project's end code (only for the top-level project timeline,
    /// not group functions or group previews) and the <c>return last</c> that keeps the body a
    /// valid function when it is emitted as a group.
    /// </summary>
    private void EmitTimelineEnd(TimelineData d)
    {
        if (d.Group == null && HasCode(_project.CustomCodeEnd))
        {
            Line();
            Line("# ---- project end custom code ----");
            EmitUserCode(_project.CustomCodeEnd, "");
        }
        Line();
        Line("return last");
    }

    /// <summary>
    /// Audio levels, audio clips, overlays, text, then this timeline's fades (which therefore
    /// apply to everything on screen). Overlays are drawn above the picture but below the text.
    /// </summary>
    private void EmitOverlays(int length, List<(AudioClip Clip, MediaItem Media)> audioClips, List<TextItem> texts,
        List<(OverlayItem Item, MediaItem? Media, MediaItem? MaskMedia)> overlays, Timeline tl)
    {
        _problemItemId = "";
        EmitMainAudioLevels(length, audioClips.Select(x => x.Clip));
        EmitAudioClips(length, audioClips);
        EmitOverlayItems(length, overlays);
        EmitTexts(length, texts);

        if (tl.FadeInFrames > 0 || tl.FadeOutFrames > 0)
        {
            Line();
            Line("# ---- fades ----");
            if (tl.FadeInFrames > 0) Line($"FadeIn0({Math.Min(tl.FadeInFrames, length)}, color={Color(tl.FadeInColor)})");
            if (tl.FadeOutFrames > 0) Line($"FadeOut0({Math.Min(tl.FadeOutFrames, length)}, color={Color(tl.FadeOutColor)})");
        }
    }

    /// <summary>
    /// Draws the overlay pictures over the main track. Each overlay splits the track into
    /// "before / overlay frames / after" and splices the composited middle piece back in, so the
    /// total length never changes. Lane order is stacking order (lane 0 first, so higher lanes
    /// end up on top). Overlays never contribute audio.
    /// </summary>
    private void EmitOverlayItems(int length, List<(OverlayItem Item, MediaItem? Media, MediaItem? MaskMedia)> overlays)
    {
        // Variables are numbered by position in the overlay list (not by drawing order), so every
        // message about an overlay can name the same variable the script uses – even one that
        // isn't drawn at all because it starts past the end of the video.
        string Var(int index) => $"{Prefix}ov_{index + 1}";
        var shown = overlays.Select((Entry, Index) => (Entry, Index))
            .Where(x => x.Entry.Item.Start < length)
            .OrderBy(x => x.Entry.Item.Lane).ThenBy(x => x.Entry.Item.Start).ThenBy(x => x.Entry.Item.Id).ToList();
        for (int i = 0; i < overlays.Count; i++)
        {
            _problemItemId = overlays[i].Item.Id;
            if (overlays[i].Item.Start >= length)
                Warn(ScriptProblemKind.Overlay, Var(i), "Overlay starts after the end of the video and is not shown.");
        }
        if (shown.Count == 0) { _problemItemId = ""; return; }

        Line();
        Line("# ---- overlays (pictures over the main track; lane 0 first, so higher lanes are on top) ----");
        foreach (var (entry, index) in shown)
        {
            var (o, media, maskMedia) = entry;
            _problemItemId = o.Id;
            int k = index + 1;
            string ov = Var(index);
            int s = o.Start, e = Math.Min(o.End, length - 1), n = e - s + 1;
            if (n < o.Length)
                Warn(ScriptProblemKind.Overlay, ov, $"Overlay is cut off at the end of the video ({o.Length - n} frames).");

            if (o.Kind == OverlayKind.Blur)
            {
                EmitBlur(k, o, s, e, n, length);
                continue;
            }

            string pic = $"{Prefix}ov_pic_{k}";
            bool hasCode = HasCode(o.CustomCode);
            var motion = MotionKeys(o, n);
            bool masked = hasCode || o.Mask != OverlayMask.None || o.FadeIn > 0 || o.FadeOut > 0;
            string what = o.Kind == OverlayKind.Box ? "box" : "picture";
            string label = o.Label is { Length: > 0 } l ? $" \"{Comment(l)}\"" : "";
            string mode = o.Mode.ToString().ToLowerInvariant();
            Line($"# overlay {k}{label}: {what} at frames {s}..{e} ({mode}{(masked ? ", masked" : "")}{(motion != null ? ", animated" : "")})");

            var (pw, ph) = EmitOverlayPicture(pic, o, media, n, ov);
            string? mask;
            if (hasCode)
            {
                if (o.Mask == OverlayMask.None)
                    Line($"{pic} = {CustomName(o)}({pic}.ConvertToRGB32().ResetMask())  # custom code (opaque input alpha)");
                else if (o.Mask == OverlayMask.Alpha)
                    Line($"{pic} = {CustomName(o)}({pic}.ConvertToRGB32())  # custom code (input alpha kept)");
                else
                {
                    string inMask = $"{Prefix}ov_inmask_{k}";
                    EmitOverlayMask(inMask, o, pic, maskMedia, n, pw, ph, applyFades: false);
                    Line($"{pic} = {CustomName(o)}({pic}.ConvertToRGB32().AddAlphaPlane({inMask}))  # custom code (input mask in alpha)");
                }
                mask = $"{Prefix}ov_mask_{k}";
                Line($"{mask} = {pic}.ShowAlpha(pixel_type=\"y\"){MaskFades(o.FadeIn, o.FadeOut, n)}  # custom code output alpha is the mask");
            }
            else
            {
                mask = EmitOverlayMask($"{Prefix}ov_mask_{k}", o, pic, maskMedia, n, pw, ph);
            }

            var (px, py) = o.PositionAt(0);
            var extra = new List<string>();
            if (o.Opacity < 1) extra.Add($"opacity={Float(Math.Clamp(o.Opacity, 0, 1))}");
            if (o.Mode != OverlayMode.Blend) extra.Add($"mode={Quote(o.Mode.ToString().ToLowerInvariant())}");
            bool odd = pw % 2 != 0 || ph % 2 != 0;
            if ((odd || hasCode) && _s.PixelType is PixelType.YV12 or PixelType.YV16) extra.Add("use444=true");

            string under = $"last.Trim({s}, length={n})";
            if (motion != null)
            {
                // The helper places the picture per frame. Animate's only interpolated argument is
                // the frame number (0.0 .. n-1); the clips are passed through unchanged.
                var args = new List<string> { "pic", "x=x", "y=y" };
                if (mask != null) args.Add("mask=mask");
                args.AddRange(extra);
                string fn = EmitMotionFunction(o, k, motion, mask != null ? "clip pic, clip mask" : "clip pic",
                    [$"return Overlay(c, {string.Join(", ", args)})"]);
                string clips = mask != null ? $"{pic}, {mask}" : pic;
                Line($"{ov} = Animate({under}, 0, {n - 1}, \"{fn}\", 0.0, {clips}, {Float(n - 1)}, {clips})");
            }
            else
            {
                var args = new List<string> { pic };
                if (px != 0) args.Add($"x={px}");
                if (py != 0) args.Add($"y={py}");
                if (mask != null) args.Add($"mask={mask}");
                args.AddRange(extra);
                Line($"{ov} = Overlay({under}, {string.Join(", ", args)})");
            }
            EmitSpliceAt(ov, s, e, length);
        }
        _problemItemId = "";
    }

    /// <summary>Puts a processed piece (frames <paramref name="s"/>..<paramref name="e"/>) back into <c>last</c>.</summary>
    private void EmitSpliceAt(string piece, int s, int e, int length)
    {
        var pieces = new List<string>();
        if (s > 0) pieces.Add($"last.Trim(0, length={s})");
        pieces.Add(piece);
        if (e + 1 < length) pieces.Add($"last.Trim({e + 1}, length={length - e - 1})");
        EmitSplice(pieces);
    }

    /// <summary>
    /// A blur box: the region of the picture beneath it (main track and lower lanes, not text) is
    /// scaled down to 2/strength of its size, blurred and scaled back up (as in the user's BlurBox
    /// scripts), then overlaid in place. Opacity and fades work as for other overlays. The region
    /// is clipped to the frame and its size made even so it works on 4:2:0 projects.
    /// </summary>
    private void EmitBlur(int k, OverlayItem o, int s, int e, int n, int length)
    {
        if (MotionKeys(o, n) is { } motion)
        {
            EmitAnimatedBlur(k, o, s, e, n, length, motion);
            return;
        }
        int W = _s.Width, H = _s.Height;
        var (ox, oy) = o.PositionAt(0);
        int x0 = Math.Max(0, ox), y0 = Math.Max(0, oy);
        int x1 = Math.Min(W, ox + (o.Width ?? 0)), y1 = Math.Min(H, oy + (o.Height ?? 0));
        // Even size (grow towards the frame edge when possible) for subsampled formats.
        if ((x1 - x0) % 2 != 0) { if (x1 < W) x1++; else x0 = Math.Max(0, x0 - 1); }
        if ((y1 - y0) % 2 != 0) { if (y1 < H) y1++; else y0 = Math.Max(0, y0 - 1); }
        int w = x1 - x0, h = y1 - y0;
        string ov = $"{Prefix}ov_{k}";
        if (w < 2 || h < 2)
        {
            Warn(ScriptProblemKind.Overlay, ov, "Blur is outside the frame and has no effect.");
            return;
        }
        int strength = Math.Clamp(o.BlurStrength, 2, 100);
        int sw = BlurScaledSize(w, strength), sh = BlurScaledSize(h, strength);

        string pic = $"{Prefix}ov_pic_{k}";
        string label = o.Label is { Length: > 0 } l ? $" \"{Comment(l)}\"" : "";
        Line($"# overlay {k}{label}: blur {w}x{h} at ({x0}, {y0}), frames {s}..{e} (strength {strength})");
        string under = $"last.Trim({s}, length={n})";
        Line($"{pic} = {under}.BilinearResize({sw}, {sh}, {x0}, {y0}, {w}, {h}).Blur(1.0).BilinearResize({w}, {h})");
        bool hasCode = HasCode(o.CustomCode);
        string? mask;
        if (hasCode)
        {
            Line($"{pic} = {CustomName(o)}({pic}.ConvertToRGB32().ResetMask())  # custom code (opaque input alpha)");
            mask = $"{Prefix}ov_mask_{k}";
            Line($"{mask} = {pic}.ShowAlpha(pixel_type=\"y\"){MaskFades(o.FadeIn, o.FadeOut, n)}  # custom code output alpha is the mask");
        }
        else
        {
            mask = EmitOverlayMask($"{Prefix}ov_mask_{k}", o, pic, null, n, w, h, ignoreMaskSetting: true);
        }

        var args = new List<string> { pic, $"x={x0}", $"y={y0}" };
        if (mask != null) args.Add($"mask={mask}");
        if (o.Opacity < 1) args.Add($"opacity={Float(Math.Clamp(o.Opacity, 0, 1))}");
        if (hasCode && _s.PixelType is PixelType.YV12 or PixelType.YV16) args.Add("use444=true");
        Line($"{ov} = Overlay({under}, {string.Join(", ", args)})");
        EmitSpliceAt(ov, s, e, length);
    }

    /// <summary>
    /// The size a blur region is scaled down to: 2/strength of it, even, at least 4 and at most the
    /// region. Halves round to even (.NET's default); the animated blur helper does the same with
    /// integer arithmetic.
    /// </summary>
    private static int BlurScaledSize(int size, int strength) =>
        Math.Clamp((int)Math.Round(size * 2.0 / strength / 2) * 2, 4, Math.Max(4, size));

    /// <summary>
    /// A moving blur box. The region has to be clipped, made even and sampled per frame, so the
    /// whole blur (and the item's custom code and fades) runs inside the motion helper; it returns
    /// the frame unchanged while the region is outside the picture.
    /// </summary>
    private void EmitAnimatedBlur(int k, OverlayItem o, int s, int e, int n, int length, List<OverlayKeyframe> motion)
    {
        int W = _s.Width, H = _s.Height;
        int bw = o.Width ?? 0, bh = o.Height ?? 0;
        int strength = Math.Clamp(o.BlurStrength, 2, 100);
        bool hasCode = HasCode(o.CustomCode);
        var body = new List<string>
        {
            "x0 = Max(0, x)",
            "y0 = Max(0, y)",
            $"x1 = Min({W}, x + {bw})",
            $"y1 = Min({H}, y + {bh})",
            "# even size (grow towards the frame edge when possible) for subsampled formats",
            "odd_x = (x1 - x0) % 2 != 0",
            $"x0 = odd_x && x1 >= {W} ? Max(0, x0 - 1) : x0",
            $"x1 = odd_x && x1 < {W} ? x1 + 1 : x1",
            "odd_y = (y1 - y0) % 2 != 0",
            $"y0 = odd_y && y1 >= {H} ? Max(0, y0 - 1) : y0",
            $"y1 = odd_y && y1 < {H} ? y1 + 1 : y1",
            "w = x1 - x0",
            "h = y1 - y0",
            "if (w < 2 || h < 2) { return c }  # outside the frame: nothing to blur",
            $"# scaled-down size: w/{strength} rounded half to even, times 2, at least 4 and at most the region",
            $"sw = (2 * (w % {strength}) > {strength} || (2 * (w % {strength}) == {strength} && (w / {strength}) % 2 == 1) ? w / {strength} + 1 : w / {strength}) * 2",
            $"sh = (2 * (h % {strength}) > {strength} || (2 * (h % {strength}) == {strength} && (h / {strength}) % 2 == 1) ? h / {strength} + 1 : h / {strength}) * 2",
            "sw = Min(Max(4, sw), Max(4, w))",
            "sh = Min(Max(4, sh), Max(4, h))",
            "pic = c.BilinearResize(sw, sh, x0, y0, w, h).Blur(1.0).BilinearResize(w, h)",
        };
        bool masked = hasCode || o.FadeIn > 0 || o.FadeOut > 0;
        if (hasCode)
        {
            body.Add($"pic = {CustomName(o)}(pic.ConvertToRGB32().ResetMask())  # custom code (opaque input alpha)");
            body.Add("mask = pic.ShowAlpha(pixel_type=\"y\")  # custom code output alpha is the mask");
        }
        else if (masked)
            body.Add("mask = BlankClip(pic, pixel_type=\"Y8\", colors=[255])  # white mask to fade");
        if (o.FadeIn > 0) body.Add($"mask = mask.FadeIn0({Math.Min(o.FadeIn, n)})");
        if (o.FadeOut > 0) body.Add($"mask = mask.FadeOut0({Math.Min(o.FadeOut, n)})");
        var args = new List<string> { "pic", "x=x0", "y=y0" };
        if (masked) args.Add("mask=mask");
        if (o.Opacity < 1) args.Add($"opacity={Float(Math.Clamp(o.Opacity, 0, 1))}");
        if (hasCode && _s.PixelType is PixelType.YV12 or PixelType.YV16) args.Add("use444=true");
        body.Add($"return Overlay(c, {string.Join(", ", args)})");

        string ov = $"{Prefix}ov_{k}";
        string fn = EmitMotionFunction(o, k, motion, "", body);
        string label = o.Label is { Length: > 0 } l ? $" \"{Comment(l)}\"" : "";
        Line($"# overlay {k}{label}: blur {bw}x{bh}, frames {s}..{e} (strength {strength}, animated)");
        Line($"{ov} = Animate(last.Trim({s}, length={n}), 0, {n - 1}, \"{fn}\", 0.0, {Float(n - 1)})");
        EmitSpliceAt(ov, s, e, length);
    }

    /// <summary>
    /// The keyframes that matter for an overlay drawn for <paramref name="n"/> frames, or null when
    /// its position doesn't change over them (not animated, too short, or one position only): then
    /// the static path places it at <see cref="OverlayItem.PositionAt"/>(0). Hidden keyframes
    /// beyond the nearest one on either side of the drawn range are dropped.
    /// </summary>
    private static List<OverlayKeyframe>? MotionKeys(IPositionMotion o, int n)
    {
        if (!o.IsAnimated || o.Keyframes.Count < 2 || n < 2) return null;
        var keys = o.Keyframes;
        int first = Math.Max(0, keys.FindLastIndex(kf => kf.Frame <= 0));
        int last = keys.FindIndex(kf => kf.Frame >= n - 1);
        if (last < 0) last = keys.Count - 1;
        var used = keys.GetRange(first, last - first + 1);
        if (used.All(kf => kf.X == used[0].X && kf.Y == used[0].Y)) return null;
        return used;
    }

    /// <summary>
    /// Writes a per-overlay motion helper for <c>Animate</c>: it gets the overlay's clip, the
    /// frame number within the overlay as <c>t</c> and the extra clips, works out <c>x</c>/<c>y</c>
    /// from the keyframes (with <c>avssplice_ease</c>) and runs <paramref name="body"/>. Helpers are
    /// collected separately and inserted ahead of the group functions. Returns the function name.
    /// </summary>
    private string EmitMotionFunction(IPositionMotion o, int k, List<OverlayKeyframe> keys, string clipParams, IEnumerable<string> body)
    {
        bool textMotion = o is TextItem;
        string kind = textMotion ? "text" : "overlay";
        string name = $"{Prefix}{(textMotion ? "txt" : "ov")}_motion_{++_motionCount}";
        string label = o is OverlayItem { Label.Length: > 0 } overlay ? $" \"{Comment(overlay.Label)}\"" : "";
        string where = _problemGroup.Length > 0 ? $" in group \"{Comment(_problemGroup)}\"" : "";
        var m = _motion;
        void M(string line = "") => m.Append(line).Append("\r\n");
        M($"# {kind} {k}{label}{where}: keyframes (local frame: x, y, easing to the next one)");
        foreach (var kf in keys)
            M($"#   {kf.Frame}: ({kf.X}, {kf.Y}){(kf == keys[^1] ? "" : " " + EasingName(kf.Easing))}");
        M($"function {name}(clip c, float t{(clipParams.Length > 0 ? ", " + clipParams : "")}) {{");
        M("    f = Round(t)");
        M($"    x = {MotionExpr(keys, kf => kf.X)}");
        M($"    y = {MotionExpr(keys, kf => kf.Y)}");
        foreach (var line in body) M("    " + line);
        M("}");
        M();
        return name;
    }

    private static string EasingName(KeyframeEasing e) => e switch
    {
        KeyframeEasing.EaseIn => "ease in",
        KeyframeEasing.EaseOut => "ease out",
        KeyframeEasing.Smooth => "smooth",
        _ => "linear",
    };

    /// <summary>
    /// Piecewise expression for one coordinate, mirroring <see cref="OverlayMotion.At"/>: the first
    /// value up to the first keyframe, eased moves between keyframes, the last value after them.
    /// </summary>
    private static string MotionExpr(List<OverlayKeyframe> keys, Func<OverlayKeyframe, int> v)
    {
        var sb = new StringBuilder();
        if (keys.All(kf => v(kf) == v(keys[0]))) return $"{v(keys[0])}";
        sb.Append($"f <= {keys[0].Frame} ? {v(keys[0])} : ");
        for (int i = 0; i + 1 < keys.Count; i++)
        {
            var (a, b) = (keys[i], keys[i + 1]);
            string value = v(a) == v(b) ? $"{v(a)}"
                : $"{Prefix}ease(f, {a.Frame}, {b.Frame}, {v(a)}, {v(b)}, {OverlayMotion.Code(a.Easing)})";
            sb.Append($"f < {b.Frame} ? {value} : ");
        }
        sb.Append(v(keys[^1]));
        return sb.ToString();
    }

    /// <summary>Inserts the collected motion helpers (and the shared easing function) at their place.</summary>
    private void InsertMotionFunctions()
    {
        if (_motion.Length == 0 || _motionInsertAt < 0) return;
        var h = new StringBuilder();
        void M(string line = "") => h.Append(line).Append("\r\n");
        M("# ---- overlay/text motion (keyframed positions, evaluated per frame by Animate) ----");
        M($"function {Prefix}ease(int f, int f0, int f1, int v0, int v1, int easing) {{");
        M("    # easing 0 linear, 1 ease in, 2 ease out, 3 smooth; the editor's preview uses the same formula");
        M("    p = Double(f - f0) / Double(f1 - f0)");
        M("    e = easing == 1 ? p * p : easing == 2 ? p * (2.0 - p) : easing == 3 ? p * p * (3.0 - 2.0 * p) : p");
        M("    return v0 + Floor(Double(v1 - v0) * e + 0.5)");
        M("}");
        M();
        h.Append(_motion);
        _sb.Insert(_motionInsertAt, h.ToString());
    }

    /// <summary>Emits the overlay picture clip and returns its size in pixels.</summary>
    private (int Width, int Height) EmitOverlayPicture(string pic, OverlayItem o, MediaItem? media, int n, string ovVar)
    {
        if (o.Kind == OverlayKind.Box)
        {
            int bw = o.Width ?? 0, bh = o.Height ?? 0;
            Line($"{pic} = BlankClip(last, length={n}, width={bw}, height={bh}, pixel_type=\"RGB32\", color={Color(o.BoxColor)})");
            return (bw, bh);
        }

        var m = media!;
        string src = OverlayVar(m, false);
        int inFrame = OverlayIn(o, m);
        int avail = n;
        if (m.Kind != MediaKind.Image && m.FramesAt(_s.Fps) is int total)
        {
            int left = total - inFrame;
            if (left <= 0)
            {
                Warn(ScriptProblemKind.Overlay, ovVar, $"Overlay starts past the end of {m.FileName}; its last frame is held.");
                inFrame = Math.Max(0, total - 1);
                avail = 1;
            }
            else if (left < n)
            {
                Warn(ScriptProblemKind.Overlay, ovVar, $"Overlay runs past the end of {m.FileName}; its last frame is held.");
                avail = left;
            }
        }
        var c = new Chain(this, pic, $"{src}.Trim({inFrame}, length={avail})");
        if (avail < n)
            c.Add($".Loop(-1, {avail - 1}, {avail - 1}).Trim(0, length={n})", "hold the last frame");

        int ow = m.Info?.Width ?? 0, oh = m.Info?.Height ?? 0;
        int w = o.Width is int rw && rw > 0 ? rw : 0;
        int h = o.Height is int rh && rh > 0 ? rh : 0;
        if (w == 0 && h == 0) { w = ow; h = oh; }
        else if (w == 0 && ow > 0 && oh > 0) w = Math.Max(1, (int)Math.Round((double)ow * h / oh));
        else if (h == 0 && ow > 0 && oh > 0) h = Math.Max(1, (int)Math.Round((double)oh * w / ow));
        if (w > 0 && h > 0 && (w != ow || h != oh))
        {
            bool rgb = m.Kind == MediaKind.Image || (m.Info?.PixelFormat is { } pf && IsRgbFormat(pf));
            if ((w % 2 != 0 || h % 2 != 0) && !rgb)
                c.Add(".ConvertToRGB32()", "odd size: resized in RGB (subsampled YUV resizers need even sizes)");
            c.Add($".{_s.Resizer}({w}, {h})", $"stretch {ow}x{oh} -> {w}x{h}");
        }
        else if (ow <= 0 || oh <= 0)
        {
            Warn(ScriptProblemKind.Overlay, ovVar, $"{m.FileName} has not been probed; its overlay size is unknown.");
        }
        c.Flush();
        return (w > 0 ? w : ow, h > 0 ? h : oh);
    }

    /// <summary>
    /// Emits the mask clip for an overlay (white = opaque, black = transparent), or null when
    /// none is needed. Fades are implemented by ramping this mask, so an overlay with a fade but
    /// no mask gets a plain white mask.
    /// </summary>
    private string? EmitOverlayMask(string mask, OverlayItem o, string pic, MediaItem? maskMedia, int n, int pw, int ph, bool ignoreMaskSetting = false, bool applyFades = true)
    {
        bool fades = applyFades && (o.FadeIn > 0 || o.FadeOut > 0);
        Chain? c = null;
        switch (ignoreMaskSetting ? OverlayMask.None : o.Mask)
        {
            case OverlayMask.Alpha:
                c = new Chain(this, mask, $"{pic}.ConvertToRGB32().ShowAlpha(pixel_type=\"y\")");
                c.Note("alpha channel as mask");
                break;

            case OverlayMask.ColorKey:
                c = new Chain(this, mask, $"{pic}.ConvertToRGB32().ResetMask().ColorKeyMask({Color(o.KeyColor)}, {Math.Clamp(o.KeyTolerance, 0, 255)}).ShowAlpha(pixel_type=\"y\")");
                c.Note($"colour key {Color(o.KeyColor)}");
                break;

            case OverlayMask.MaskClip:
            {
                var mm = maskMedia!;
                string src = OverlayVar(mm, true);
                int inFrame = OverlayIn(o, mm);
                int avail = n;
                if (mm.Kind != MediaKind.Image && mm.FramesAt(_s.Fps) is int total)
                {
                    int left = total - inFrame;
                    if (left <= 0) { inFrame = Math.Max(0, total - 1); avail = 1; }
                    else if (left < n) avail = left;
                }
                c = new Chain(this, mask, $"{src}.Trim({inFrame}, length={avail})");
                if (avail < n)
                    c.Add($".Loop(-1, {avail - 1}, {avail - 1}).Trim(0, length={n})", "hold the last frame");
                int mw = mm.Info?.Width ?? 0, mh = mm.Info?.Height ?? 0;
                if (mw > 0 && mh > 0 && pw > 0 && ph > 0 && (mw != pw || mh != ph))
                {
                    Warn(ScriptProblemKind.Overlay, mask, $"Mask {mm.FileName} ({mw}x{mh}) is resized to the overlay size ({pw}x{ph}).");
                    c.Add($".{_s.Resizer}({pw}, {ph})");
                }
                break;
            }
        }

        if (c == null)
        {
            if (!fades) return null;
            c = new Chain(this, mask, $"BlankClip({pic}, length={n}, pixel_type=\"Y8\", colors=[255])");
            c.Note("white mask to fade");
        }
        if (applyFades) c.Add(MaskFades(o.FadeIn, o.FadeOut, n));
        c.Flush();
        return mask;
    }

    /// <summary>Ramps an overlay/mask clip in and out (a suffix for the mask's chain).</summary>
    private static string MaskFades(int fadeIn, int fadeOut, int n) =>
        (fadeIn > 0 ? $".FadeIn0({Math.Min(fadeIn, n)})" : "") + (fadeOut > 0 ? $".FadeOut0({Math.Min(fadeOut, n)})" : "");

    /// <summary>
    /// Emits an overlay picture or mask source at its native size and format. Unlike the main
    /// track it is not fitted to the project: Overlay places and scales it.
    /// </summary>
    private void EmitOverlaySource(string v, MediaItem media, bool asMask, int frames)
    {
        var info = media.Info;
        string path = Quote(media.Path);
        string what = asMask ? "mask" : "overlay";
        Line($"# {v}: {what} {Comment(media.FileName)}{(info != null ? $" ({Comment(info.ToString())})" : "")}");
        if (info == null)
            Warn(ScriptProblemKind.Overlay, v, $"{media.FileName} has not been probed; assuming its size and format are usable.");

        if (media.Kind == MediaKind.Image)
        {
            frames = Math.Max(1, frames);
            Line($"{v} = ImageSource({path}, end={frames - 1}, pixel_type=\"{(asMask ? "Y8" : "RGB32")}\").AssumeFPS({_s.Fps.Num}, {_s.Fps.Den})");
            return;
        }

        var c = new Chain(this, v, media.IsScript ? $"{ScriptVideo(media)}.KillAudio()" : VideoSource(path));
        if (!media.IsScript && info is { BitDepth: > 8 }) c.Add(".ConvertBits(8)");
        if (asMask)
        {
            c.Add(".ConvertToY()");
            if (info is not { IsFullRange: true })
                c.Add(".ColorYUV(levels=\"TV->PC\")", "mask: TV range -> full range");
        }
        else if (info is { IsFullRange: true } && info.PixelFormat is { } pf && !IsRgbFormat(pf))
        {
            c.Add(".ColorYUV(levels=\"PC->TV\")", "full-range source");
        }
        c.Flush();
    }

    /// <summary>Source frame an overlay starts at (images ignore <see cref="OverlayItem.In"/>).</summary>
    private static int OverlayIn(OverlayItem o, MediaItem m) => m.Kind == MediaKind.Image ? 0 : o.In;

    private static string OverlayLabel(OverlayItem o) => o.Label is { Length: > 0 } l ? l : o.Id;

    /// <summary>Scales the main track's audio under audio clips whose MainVolume isn't 1 (overlaps: lowest wins).</summary>
    private void EmitMainAudioLevels(int length, IEnumerable<AudioClip> clips)
    {
        var ducking = clips.Where(c => Math.Abs(c.MainVolume - 1) > 1e-9 && c.Start < length).ToList();
        if (ducking.Count == 0) return;

        // Piecewise-constant level: the lowest MainVolume of the clips covering each frame.
        var cuts = new SortedSet<int> { 0, length };
        foreach (var c in ducking) { cuts.Add(c.Start); cuts.Add(Math.Min(length, c.End + 1)); }
        var bounds = cuts.ToList();
        var pieces = new List<(int Start, int Length, double Level)>();
        for (int i = 0; i + 1 < bounds.Count; i++)
        {
            int s = bounds[i], n = bounds[i + 1] - s;
            if (n <= 0) continue;
            double level = ducking.Where(c => c.Start <= s && c.End >= s).Select(c => Math.Max(0, c.MainVolume)).DefaultIfEmpty(1).Min();
            if (pieces.Count > 0 && Math.Abs(pieces[^1].Level - level) < 1e-9)
                pieces[^1] = pieces[^1] with { Length = pieces[^1].Length + n };
            else
                pieces.Add((s, n, level));
        }

        Line();
        Line("# ---- main-track audio levels under audio clips ----");
        // One statement: every `last` in it is still the clip before the levels were applied.
        EmitSplice(pieces.Select(p =>
            $"last.Trim({p.Start}, length={p.Length}){(Math.Abs(p.Level - 1) < 1e-9 ? "" : $".Amplify({Float(p.Level)})")}").ToList());
    }

    private void EmitAudioClips(int length, List<(AudioClip Clip, MediaItem Media)> clips)
    {
        if (clips.Count == 0) return;
        Line();
        Line("# ---- audio tracks ----");
        int k = 0;
        foreach (var (a, media) in clips)
        {
            _problemItemId = a.Id;
            k++;
            string v = $"{Prefix}aud_{k}";
            if (a.Start >= length)
            {
                Warn(ScriptProblemKind.Audio, v, $"Audio clip {media.FileName} starts after the end of the video and is not heard.");
                continue;
            }
            int n = Math.Min(a.Length, length - a.Start);
            if (n < a.Length)
                Warn(ScriptProblemKind.Audio, v, $"Audio clip {media.FileName} is cut off at the end of the video ({a.Length - n} frames).");
            if (media.FramesAt(_s.Fps) is int total && a.Out >= total + 1)
                Warn(ScriptProblemKind.Audio, v, $"Audio clip {media.FileName} runs past the end of the file (silence is added).");

            string label = a.Label is { Length: > 0 } l ? $" \"{Comment(l)}\"" : "";
            Line($"# {v}{label}: {Comment(media.FileName)} [{a.In}..{a.In + n - 1}] at frame {a.Start}");
            string clip = $"AudioDub(BlankClip(last, length={a.In + n}), {AudioVar(media)}).Trim({a.In}, length={n})";
            string note = "";
            if (HasCode(a.CustomCode))
            {
                Line($"{v} = {clip}");
                clip = $"{CustomName(a)}({v})";
                note = "  # custom code";
            }
            if (Math.Abs(a.Volume - 1) > 1e-9) clip += $".Amplify({Float(Math.Max(0, a.Volume))})";
            if (a.FadeIn > 0) clip += $".FadeIn0({Math.Min(a.FadeIn, n)})";
            if (a.FadeOut > 0) clip += $".FadeOut0({Math.Min(a.FadeOut, n)})";
            string before = a.Start > 0 ? $"BlankClip(last, length={a.Start}) ++ " : "";
            int rest = length - a.Start - n;
            string after = rest > 0 ? $" ++ BlankClip(last, length={rest})" : "";
            Line($"{v} = {before}{clip}{after}{note}");
            Line($"MixAudio(last, {v}, 1.0, 1.0)");
        }
        _problemItemId = "";
    }

    private void EmitTexts(int length, List<TextItem> texts)
    {
        if (texts.Count == 0) return;
        Line();
        Line("# ---- text ----");
        int k = 0;
        foreach (var t in texts)
        {
            _problemItemId = t.Id;
            k++;
            string textVar = $"{Prefix}txt_{k}";
            if (t.Start >= length)
            {
                Warn(ScriptProblemKind.Text, textVar, $"Text \"{Shorten(t.Text)}\" starts after the end of the video and is not shown.");
                continue;
            }
            int s = t.Start, e = Math.Min(t.End, length - 1);
            if (e < t.End)
                Warn(ScriptProblemKind.Text, textVar, $"Text \"{Shorten(t.Text)}\" is cut off at the end of the video ({t.End - e} frames).");
            int radius = 0;
            if (HasCode(t.CustomCode))
            {
                var anchor = t.DefaultAnchor(_s.Width, _s.Height);
                try
                {
                    radius = TextCanvas.Radius(t, t.IsAnimated ? 0 : anchor.X - Math.Floor(anchor.X),
                        t.IsAnimated ? 0 : anchor.Y - Math.Floor(anchor.Y));
                }
                catch (Exception ex)
                {
                    Error(ScriptProblemKind.Text, textVar, $"Cannot measure custom-code text: {ex.Message}");
                    continue;
                }
            }
            if (t.IsAnimated)
            {
                EmitAnimatedText(k, t, s, e, length, radius);
                continue;
            }
            if (HasCode(t.CustomCode))
            {
                EmitCustomText(k, t, s, e, length, radius);
                continue;
            }
            string call = SubtitleCall(t, s, e);
            int fi = Math.Min(t.FadeIn, e - s + 1), fo = Math.Min(t.FadeOut, e - s + 1);
            Line($"# text {k}: frames {s}..{e}");
            if (fi <= 0 && fo <= 0)
            {
                Line(call);
                continue;
            }
            // Fades: blend between the clip without and with the text (Merge weight animated).
            string tv = textVar;
            Line($"{tv} = last.{call}");
            if (fi > 0 && fo > 0) Line($"{tv} = Animate(last, {s - 1}, {s + fi - 1}, \"Merge\", {tv}, 0.0, {tv}, 1.0)  # fade in");
            Line(fo > 0
                ? $"Animate({tv}, {e - fo}, {e + 1}, \"Merge\", last, 0.0, last, 1.0)  # fade out"
                : $"Animate(last, {s - 1}, {s + fi - 1}, \"Merge\", {tv}, 0.0, {tv}, 1.0)  # fade in");
        }
        _problemItemId = "";
    }

    /// <summary>
    /// Text with custom code is an isolated contribution: the text is rendered onto a transparent
    /// RGB32 canvas, the item's code processes that picture, and only then is it composited over
    /// the underlying video. The alpha comes from a second white rendering of the same text, so
    /// arbitrary colours (and halo) keep their coverage. No-code text keeps the direct
    /// <c>Subtitle(last, …)</c> path.
    /// </summary>
    private void EmitCustomText(int k, TextItem t, int s, int e, int length, int radius)
    {
        int n = e - s + 1;
        string pic = $"{Prefix}txt_{k}";
        string mask = $"{Prefix}txt_mask_{k}";
        var anchor = t.DefaultAnchor(_s.Width, _s.Height);
        double localX = radius + anchor.X - Math.Floor(anchor.X);
        double localY = radius + anchor.Y - Math.Floor(anchor.Y);
        string blank = $"BlankClip(last, length={n}, width={radius * 2 + 1}, height={radius * 2 + 1}, pixel_type=\"RGB32\", color=$000000)";
        Line($"# text {k}: frames {s}..{e} (custom code, padded anchor-centred canvas)");
        Line($"{mask} = {blank}.{SubtitleCall(t, 0, n - 1, asMask: true, localX: localX, localY: localY)}.ShowRed(pixel_type=\"y\")  # white text rendering = coverage");
        Line($"{pic} = {blank}.{SubtitleCall(t, 0, n - 1, localX: localX, localY: localY, applyOpacity: false)}.ResetMask().AddAlphaPlane({mask})");
        Line($"{pic} = {CustomName(t)}({pic})  # custom code");
        Line($"{mask} = {pic}.ShowAlpha(pixel_type=\"y\"){MaskFades(t.FadeIn, t.FadeOut, n)}  # custom code output alpha is the mask");

        // Keep the returned canvas centre at the anchor even if custom code changes dimensions.
        string args = $"{pic}, mask={mask}, x=Int({Float(Math.Floor(anchor.X))}) - Int(({pic}.Width()-1)/2), y=Int({Float(Math.Floor(anchor.Y))}) - Int(({pic}.Height()-1)/2)";
        args += OpacityArg(t.Opacity);
        if (_s.PixelType is PixelType.YV12 or PixelType.YV16) args += ", use444=true";
        Line($"{pic} = Overlay(last.Trim({s}, length={n}), {args})");
        EmitSpliceAt(pic, s, e, length);
    }

    private void EmitAnimatedText(int k, TextItem t, int s, int e, int length, int radius)
    {
        int n = e - s + 1;
        var keys = MotionKeys(t, n) ?? [new OverlayKeyframe { Frame = 0, X = t.PositionAt(0).X, Y = t.PositionAt(0).Y }];
        var body = new List<string>();
        if (HasCode(t.CustomCode))
        {
            string blank = $"BlankClip(c, length={n}, width={radius * 2 + 1}, height={radius * 2 + 1}, pixel_type=\"RGB32\", color=$000000)";
            body.Add($"pic = {blank}.{SubtitleCall(t, 0, n - 1, localX: radius, localY: radius, applyOpacity: false)}");
            body.Add($"cover = {blank}.{SubtitleCall(t, 0, n - 1, asMask: true, localX: radius, localY: radius)}");
            body.Add("mask = cover.ShowRed(pixel_type=\"y\")");
            body.Add($"pic = {CustomName(t)}(pic.ResetMask().AddAlphaPlane(mask))");
            body.Add("mask = pic.ShowAlpha(pixel_type=\"y\")");
            if (t.FadeIn > 0) body.Add($"mask = mask.FadeIn0({Math.Min(t.FadeIn, n)})");
            if (t.FadeOut > 0) body.Add($"mask = mask.FadeOut0({Math.Min(t.FadeOut, n)})");
            body.Add($"return Overlay(c, pic, x=x - Int((pic.Width()-1)/2), y=y - Int((pic.Height()-1)/2), mask=mask{OpacityArg(t.Opacity)}{(_s.PixelType is PixelType.YV12 or PixelType.YV16 ? ", use444=true" : "")})");
        }
        else
        {
            body.Add($"pic = c.{SubtitleCall(t, 0, n - 1, motion: true)}");
            int fi = Math.Min(t.FadeIn, n), fo = Math.Min(t.FadeOut, n);
            if (fi > 0) body.Add($"pic = Animate(c, -1, {fi - 1}, \"Merge\", pic, 0.0, pic, 1.0)");
            if (fo > 0) body.Add($"pic = Animate(pic, {n - 1 - fo}, {n}, \"Merge\", c, 0.0, c, 1.0)");
            body.Add("return pic");
        }
        string fn = EmitMotionFunction(t, k, keys, "", body);
        string tv = $"{Prefix}txt_{k}";
        Line($"# text {k}: frames {s}..{e} (animated anchor)");
        string under = $"last.Trim({s}, length={n})";
        Line(n > 1 ? $"{tv} = Animate({under}, 0, {n - 1}, \"{fn}\", 0.0, {Float(n - 1)})" : $"{tv} = {fn}({under}, 0.0)");
        EmitSpliceAt(tv, s, e, length);
    }

    /// <summary>
    /// Opacity as an <c>Overlay</c> argument: text with custom code is composited through its canvas
    /// alpha, so the colour's own transparency (used on the direct Subtitle path) can't carry it.
    /// </summary>
    private static string OpacityArg(double opacity) =>
        opacity < 1 ? $", opacity={Float(Math.Clamp(opacity, 0, 1))}" : "";

    /// <param name="applyOpacity">
    /// False for the custom-code canvas, whose transparency comes from its separate mask instead:
    /// blending a semi-transparent colour with that blank canvas would darken the text instead.
    /// </param>
    internal static string SubtitleCall(TextItem t, int first, int last, bool asMask = false, bool motion = false,
        double? localX = null, double? localY = null, bool applyOpacity = true)
    {
        string text = t.Text.Replace("\r\n", "\n").Replace('\r', '\n');
        bool multiline = text.Contains('\n');
        var args = new List<string> { QuoteAny(text.Replace("\n", "\\n")) };
        if (motion) { args.Add("x=x == -1 ? -1.00001 : Float(x)"); args.Add("y=y == -1 ? -1.00001 : Float(y)"); }
        else
        {
            if ((localX ?? t.X) is double x) args.Add($"x={Float(x)}");
            if ((localY ?? t.Y) is double y) args.Add($"y={Float(y)}");
        }
        args.Add($"first_frame={first}");
        args.Add($"last_frame={last}");
        args.Add($"font={QuoteAny(t.Font)}");
        args.Add($"size={Float(t.Size)}");
        double opacity = applyOpacity ? t.Opacity : 1;
        args.Add(asMask ? "text_color=$00FFFFFF" : $"text_color={SubtitleColor(t.Color, opacity)}");
        args.Add(asMask
            ? (t.HaloColor is int ? "halo_color=$00FFFFFF" : "halo_color=$FF000000")
            : (t.HaloColor is int h ? $"halo_color={SubtitleColor(h, opacity)}" : "halo_color=$FF000000"));
        args.Add($"align={Math.Clamp(t.Align, 1, 9)}");
        if (multiline) args.Add("lsp=0");
        if (!t.Bold) args.Add("bold=false");
        if (t.Italic) args.Add("italic=true");
        if (text.Any(c => c > 127) || t.Font.Any(c => c > 127)) args.Add("utf8=true");
        return $"Subtitle({string.Join(", ", args)})";
    }

    private static string Shorten(string s) => s.Length <= 30 ? Comment(s) : Comment(s[..27]) + "...";

    private string VideoVar(MediaItem m) => Prefix + "video_" + MediaStem(m);
    private string AudioVar(MediaItem m) => Prefix + "audio_" + MediaStem(m);
    private string OverlayVar(MediaItem m, bool asMask) => Prefix + (asMask ? "mask_" : "overlay_") + MediaStem(m);

    private GeneratedScript GenerateSingleMedia(MediaItem media, FitMode? fit)
    {
        AssignMediaStems(media);
        Header();
        if (media.Kind == MediaKind.Audio)
        {
            EmitSourcePreamble([media], includeProjectCode: false);
            string a = AudioVar(media);
            string n = Prefix + "frames";
            string v = Prefix + "blank";
            EmitAudioLoad(a, media);
            // Use decoded sample count, not the container estimate. Round up to play the last partial frame.
            Line($"{n} = Max(1, Ceil(AudioLengthF({a}) / AudioRate({a}) * {_s.Fps.Num} / {_s.Fps.Den}))");
            Line($"{v} = BlankClip(length={n}, width=64, height=64, pixel_type=\"RGB32\", fps={_s.Fps.Num}, fps_denominator={_s.Fps.Den}, audio_rate=0, color=$000000)");
            Line($"return AudioDub({v}, {a})");
            return Result(media.Info is { } info ? Math.Max(1, (int)Math.Ceiling(info.DurationSeconds * _s.Fps.Value)) : 0);
        }
        NeedMainSourceAudio(media);
        EmitSourcePreamble(AudioReplacement(media) is { } rep ? [media, rep] : [media], includeProjectCode: false);
        if (_audioMedia.Count > 0)
        {
            foreach (var m in _audioMedia) EmitAudioLoad(AudioVar(m), m);
            Line();
        }
        int frames = media.Kind == MediaKind.Image ? _s.DefaultImageFrames : 0;
        string mv = VideoVar(media);
        EmitMedia(mv, media, fit ?? _s.Fit, frames);
        Line();
        Line($"return {mv}");
        return Result(media.FramesAt(_s.Fps) ?? frames);
    }

    // ---- Pieces ------------------------------------------------------------------------

    private void Header()
    {
        Line("# Generated by AvsSplice – changes here are overwritten when the project is saved.");
        if (_options.ProjectPath != null) Line($"# Project: {Comment(_options.ProjectPath)}");
        Line($"# Format: {_s.Width}x{_s.Height} {_s.PixelType} @ {_s.Fps} fps, {_s.AudioRate} Hz {_s.AudioChannels}ch");
        Line();
    }

    private MediaItem? AudioReplacement(MediaItem media) =>
        media.AudioReplacementId is { } id && _project.FindMedia(id) is { CanProvideAudio: true } rep ? rep : null;

    private string ScriptVar(MediaItem media) => Prefix + "script_" + MediaStem(media);

    private string ScriptVideo(MediaItem media) =>
        $"{ScriptVar(media)}.ChangeFPS({_s.Fps.Num}, {_s.Fps.Den}).ConvertBits(8)";

    private bool UseLsmash => _s.SourceLoader == SourceLoader.LSMASHWorks;

    private string VideoSource(string path) =>
        $"ProjectVideoSource({path}, fpsnum={_s.Fps.Num}, fpsden={_s.Fps.Den})";

    private string AudioSource(MediaItem media) =>
        $"ProjectAudioSource({Quote(media.Path)}{(media.Kind == MediaKind.Video ? ", av_sync=true" : "")})";

    private void EmitProjectSourceFunctions()
    {
        // Forward undefined optionals unchanged: the selected plugin retains its native defaults.
        // Shared options in FFMS2 and LWLibav (not LSMASH*Source), with FFMS2 names for aliases.
        string trackArg = UseLsmash ? "stream_index" : "track";
        string colorArg = UseLsmash ? "format" : "colorspace";
        Line("# ---- project source loaders (available to custom code) ----");
        Line("function ProjectVideoSource(string source, int \"track\", bool \"cache\", string \"cachefile\", int \"fpsnum\", int \"fpsden\", int \"threads\", string \"colorspace\") {");
        Line($"    return {(UseLsmash ? "LWLibavVideoSource" : "FFVideoSource")}(source, {trackArg}=track, cache=cache, cachefile=cachefile, fpsnum=fpsnum, fpsden=fpsden, threads=threads, {colorArg}=colorspace)");
        Line("}");
        // av_sync is a portable convenience in addition to the shared audio parameters.
        // FFMS2: -1 aligns to the first video track; -3 disables delay adjustment.
        Line("function ProjectAudioSource(string source, int \"track\", bool \"cache\", string \"cachefile\", float \"drc_scale\", bool \"av_sync\", int \"fill_gaps\") {");
        // FFMS2's automatic (-1) gap policy has no LWLibav equivalent; expose explicit 0/1 only.
        Line("    Assert(!Defined(fill_gaps) || fill_gaps == 0 || fill_gaps == 1, \"ProjectAudioSource: fill_gaps must be 0 (off) or 1 (on)\")");
        if (UseLsmash)
            Line("    return LWLibavAudioSource(source, stream_index=track, cache=cache, cachefile=cachefile, drc_scale=drc_scale, av_sync=av_sync, fill_agaps=fill_gaps)");
        else
        {
            Line("    avssplice_adjustdelay = Defined(av_sync) ? (av_sync ? -1 : -3) : av_sync");
            Line("    return FFAudioSource(source, track=track, cache=cache, cachefile=cachefile, drc_scale=drc_scale, adjustdelay=avssplice_adjustdelay, fill_gaps=fill_gaps)");
        }
        Line("}");
        Line();
    }

    private void EmitSourcePreamble(IEnumerable<MediaItem> media, bool includeProjectCode = true)
    {
        var all = media.Distinct().ToList();
        bool hasProjectCode = includeProjectCode && HasCode(_project.CustomCodeStart);
        // Custom code can decode files even when this timeline only contains images/blank clips.
        // ImageSeq first: it provides ImageSource for still images (may be used in custom code too)
        string? imageSeq = _options.ImageSeqPath;
        Line(string.IsNullOrEmpty(imageSeq)
            ? "# ImageSeq.dll path not configured – relying on plugin autoload"
            : $"LoadPlugin({Quote(imageSeq)})");
        // Now FFMS2/LSMASH and the ProjectSource functions
        string? plugin = UseLsmash ? _options.LsmashPath : _options.Ffms2Path;
        string name = UseLsmash ? "LSMASHSource.dll" : "ffms2.dll";
        Line(string.IsNullOrEmpty(plugin)
            ? $"# {name} path not configured – relying on plugin autoload"
            : $"LoadPlugin({Quote(plugin)})");
        Line();
        EmitProjectSourceFunctions();

        // project start custom code can use the source wrappers; end code runs after the timeline
        // instead and is emitted there.
        if (hasProjectCode) EmitProjectStartCode();

        var scripts = all.Where(m => m.IsScript).ToList();
        if (scripts.Count == 0) return;
        Line("# ---- AviSynth sources (one import per file; local variables stay in the helper scope) ----");
        Line($"function {Prefix}import_source(string avs_path) {{");
        Line("    return Import(avs_path, utf8=true)");
        Line("}");
        foreach (var m in scripts)
            Line($"{ScriptVar(m)} = {Prefix}import_source({Quote(m.Path)})");
        Line();
    }

    /// <summary>Project-wide code emitted once near the top of the generated script.</summary>
    private void EmitProjectStartCode()
    {
        Line("# ---- project start custom code ----");
        EmitUserCode(_project.CustomCodeStart, "");
        Line();
    }

    private void EmitEmpty()
    {
        int len = Math.Max(1, _s.Fps.FramesFor(1));
        Line("# (timeline is empty)");
        Line($"BlankClip(length={len}, width={_s.Width}, height={_s.Height}, fps={_s.Fps.Num}, fps_denominator={_s.Fps.Den}, " +
             $"pixel_type={Quote(RenderPixelType.ToString())}, audio_rate={_s.AudioRate}, channels={_s.AudioChannels}, sample_type=\"float\")");
    }

    /// <summary>
    /// Emits <c>v = …</c> lines that load a media item and normalize it to the project format.
    /// <paramref name="frames"/> is the length needed (only used for still images).
    /// </summary>
    private void EmitMedia(string v, MediaItem media, FitMode fit, int frames, CropRect? crop = null)
    {
        var info = media.Info;
        string path = Quote(media.Path);
        Line($"# {v}: {Comment(media.FileName)}{(info != null ? $" ({Comment(info.ToString())})" : "")}");
        if (info == null)
            Warn(ScriptProblemKind.Video, v, $"{media.FileName} has not been probed; assuming it matches the project format.");

        bool isRgb;
        Chain c;
        switch (media.Kind)
        {
            case MediaKind.Image:
                frames = Math.Max(1, frames);
                c = new Chain(this, v, $"ImageSource({path}, end={frames - 1}, pixel_type=\"RGB32\").AssumeFPS({_s.Fps.Num}, {_s.Fps.Den})");
                isRgb = true;
                break;

            case MediaKind.Video when media.IsScript:
                c = new Chain(this, v, ScriptVideo(media));
                // Work in RGB or 4:4:4 when changing geometry, so odd crop offsets are valid.
                if (crop != null || (info != null && (info.Width != _s.Width || info.Height != _s.Height)))
                {
                    c.Flush();
                    Line($"{v} = IsRGB({v}) ? {v} : {v}.ConvertToYUV444()");
                }
                isRgb = false; // actual color family is queried by the script; no ffprobe format to infer
                break;

            default:
                if (info?.IsVariableFrameRate == true)
                    Line($"# variable frame rate source: {(UseLsmash ? "L-SMASH Works" : "FFMS2")} converts to constant rate by timestamp");
                else if (info != null && info.Fps.IsValid && info.Fps != _s.Fps)
                    Line($"# {info.Fps.Value:0.###} fps -> {_s.Fps.Value:0.###} fps (frames duplicated/dropped by timestamp)");
                c = new Chain(this, v, VideoSource(path));
                isRgb = info?.PixelFormat is { } pf && IsRgbFormat(pf);
                if (info is { BitDepth: > 8 }) c.Add(".ConvertBits(8)");
                if (info is { IsFullRange: true } && !isRgb)
                    c.Add(".ColorYUV(levels=\"PC->TV\")", "full-range source");
                break;
        }

        var (w, h) = EmitCrop(c, media, info, crop, isRgb);
        EmitFit(c, w, h, fit);
        EmitPixelType(c, media, info, isRgb);
        c.Flush();
        EmitAudio(v, media, info);
    }

    private static CropRect? NormCrop(CropRect? c) => c == null || c.IsEmpty ? null : c;

    /// <summary>
    /// Emits <c>Crop</c> (in source pixels, before fitting) and returns the size left. Subsampled
    /// YUV sources can only be cropped by whole chroma samples (even values for 4:2:0), so odd
    /// values are rounded down to fit, with a warning.
    /// </summary>
    private (int Width, int Height) EmitCrop(Chain c, MediaItem media, MediaInfo? info, CropRect? crop, bool isRgb)
    {
        string v = c.Var;
        int w = info?.Width ?? 0, h = info?.Height ?? 0;
        if (crop == null) return (w, h);

        int mx = 1, my = 1;
        if (!isRgb && media.Kind != MediaKind.Image && !media.IsScript)
        {
            string pf = info?.PixelFormat ?? "yuv420p";
            if (pf.StartsWith("yuv411") || pf.StartsWith("yuvj411")) mx = 4;
            else if (pf.StartsWith("yuv422") || pf.StartsWith("yuvj422")) mx = 2;
            else if (!(pf.StartsWith("yuv444") || pf.StartsWith("yuvj444") || pf.StartsWith("gray") || pf.StartsWith("y8"))) (mx, my) = (2, 2);
        }
        int l = crop.Left / mx * mx, r = crop.Right / mx * mx, t = crop.Top / my * my, b = crop.Bottom / my * my;
        if (l != crop.Left || r != crop.Right || t != crop.Top || b != crop.Bottom)
            Warn(ScriptProblemKind.Video, v, $"Crop of {media.FileName} rounded to multiples of {mx}x{my} pixels for its chroma subsampling ({l}, {t}, {r}, {b}).");
        if (w > 0 && h > 0 && (l + r >= w || t + b >= h))
        {
            Error(ScriptProblemKind.Video, v, $"Crop of {media.FileName} ({l}, {t}, {r}, {b}) removes the whole {w}x{h} picture; ignored.");
            return (w, h);
        }
        if (l + r + t + b == 0) return (w, h);
        string size = w > 0 && h > 0 ? $" -> {w - l - r}x{h - t - b}" : "";
        c.Add($".Crop({l}, {t}, {-r}, {-b})", $"crop left/top/right/bottom{size}");
        return w > 0 && h > 0 ? (w - l - r, h - t - b) : (w, h);
    }

    private void EmitFit(Chain c, int w, int h, FitMode fit)
    {
        if (w <= 0 || h <= 0) return;
        int W = _s.Width, H = _s.Height;
        if (w == W && h == H) return;
        string r = _s.Resizer;

        switch (fit)
        {
            case FitMode.Stretch:
                c.Add($".{r}({W}, {H})");
                break;

            case FitMode.Fill:
            {
                double scale = Math.Max((double)W / w, (double)H / h);
                double cw = W / scale, ch = H / scale;
                double left = (w - cw) / 2, top = (h - ch) / 2;
                if (left < 0.01 && top < 0.01)
                    c.Add($".{r}({W}, {H})");
                else
                    c.Add($".{r}({W}, {H}, {Float(left)}, {Float(top)}, {Float(cw)}, {Float(ch)})", "fill (crop overflow)");
                break;
            }

            default: // Fit
            {
                double scale = Math.Min((double)W / w, (double)H / h);
                int nw = Even(w * scale), nh = Even(h * scale);
                nw = Math.Min(nw, W);
                nh = Math.Min(nh, H);
                if (Math.Abs(nw - W) <= 2) nw = W;
                if (Math.Abs(nh - H) <= 2) nh = H;
                int left = (W - nw) / 2 / 2 * 2, top = (H - nh) / 2 / 2 * 2;
                int right = W - nw - left, bottom = H - nh - top;
                string resize = nw == w && nh == h ? "" : $".{r}({nw}, {nh})";
                string pad = left + right + top + bottom == 0 ? ""
                    : $".AddBorders({left}, {top}, {right}, {bottom}, color={Color(_s.BorderColor)})";
                c.Add($"{resize}{pad}", $"fit {w}x{h} into {W}x{H}");
                break;
            }
        }
    }

    /// <summary>
    /// Format emitted for blank/template clips and for media normalization. In preview 4:4:4 mode
    /// this is YV24, which keeps subsampled sources from needing a chroma-placement lookup.
    /// </summary>
    private PixelType RenderPixelType =>
        _options.Render444 && _s.PixelType is PixelType.YV12 or PixelType.YV16 ? PixelType.YV24 : _s.PixelType;

    private void EmitPixelType(Chain c, MediaItem media, MediaInfo? info, bool isRgb)
    {
        string target = RenderPixelType.ToString();
        string? current = media.IsScript ? null
            : isRgb ? (media.Kind == MediaKind.Image ? "RGB32" : null) : YuvFamily(info?.PixelFormat);
        if (current == target) return;
        string matrix = _s.Height >= 720 ? "Rec709" : "Rec601";
        bool involvesRgb = isRgb || RenderPixelType == PixelType.RGB32 || current == null;
        c.Add(involvesRgb
            ? $".ConvertTo{target}(matrix=\"{matrix}\")"
            : $".ConvertTo{target}()");
    }

    private void EmitAudio(string v, MediaItem media, MediaInfo? info)
    {
        if (media.Kind == MediaKind.Video && media.AudioReplacementId != null)
        {
            if (AudioReplacement(media) is { } rep)
            {
                string a = AudioVar(rep);
                Line($"{v} = AudioDub({v}, {a})  # audio replaced by {Comment(rep.FileName)}");
                if (rep.Info != null && info != null && info.DurationSeconds > 0 &&
                    Math.Abs(rep.Info.DurationSeconds - info.DurationSeconds) > 1.0)
                    Warn(ScriptProblemKind.Audio, a, $"Replacement audio {rep.FileName} ({rep.Info.DurationSeconds:0.0} s) differs in length from {media.FileName} ({info.DurationSeconds:0.0} s).");
                return;
            }
            Error(ScriptProblemKind.Audio, "", $"Replacement audio for {media.FileName} is missing or has no audio; using the original.");
        }

        if (media.Kind == MediaKind.Video && (info == null || info.HasAudio))
        {
            string a = AudioVar(media);
            Line($"{v} = AudioDub({v}, {a})");
        }
        else
        {
            Line($"{v} = AudioDub({v}, BlankClip({v}, audio_rate={_s.AudioRate}, channels={_s.AudioChannels}, sample_type=\"float\"))  # silence");
        }
    }

    /// <summary>Loads audio and converts it to the project's sample type, rate and channels.</summary>
    private void EmitAudioLoad(string a, MediaItem media)
    {
        var info = media.Info;
        string resample = info != null && info.AudioRate > 0 && info.AudioRate != _s.AudioRate ? $".ResampleAudio({_s.AudioRate})" : "";
        string source = media.IsScript ? $"{ScriptVar(media)}.KillVideo()" : AudioSource(media);
        var c = new Chain(this, a, $"{source}.ConvertAudioToFloat(){resample}");
        // KillVideo drops the channel mask in AviSynth+ 3.7.4; read it from the original clip.
        if (info != null) EmitChannelFix(c, info.AudioChannels, media.IsScript ? ScriptVar(media) : a);
        c.Flush();
    }

    /// <summary>Channel-count fix: chained onto the load when it only needs the clip itself.</summary>
    private void EmitChannelFix(Chain c, int channels, string layoutSource)
    {
        string a = c.Var;
        int want = _s.AudioChannels;
        if (channels == want || channels <= 0) return;
        if (want == 1)
        {
            c.Add(".ConvertToMono()");
        }
        else if (channels > want && !(channels == 6 && want == 2))
        {
            Warn(ScriptProblemKind.Audio, a, $"{channels}-channel audio is reduced to its first {want} channels (no downmix).");
            c.Add($".GetChannel({string.Join(", ", Enumerable.Range(1, want))})", $"first {want} of {channels} channels");
        }
        else if (channels == 1)
        {
            c.Flush();
            string args = string.Join(", ", Enumerable.Repeat(a, want));
            Line($"{a} = MergeChannels({args})  # mono -> {want}ch");
        }
        else if (channels == 6 && want == 2)
        {
            c.Flush();
            EmitDownmix51();
            Line($"{a} = {Prefix}downmix51({a}, {layoutSource}.GetChannelMask())");
        }
        else
        {
            // Fewer channels than wanted (e.g. stereo into 5.1): pad with silence.
            c.Flush();
            string silent = $"BlankClip({a}, channels={want - channels})";
            Line($"{a} = MergeChannels({a}, {silent})");
        }
    }

    private void EmitDownmix51()
    {
        if (_emittedDownmix51) return;
        _emittedDownmix51 = true;
        Line($"function {Prefix}downmix51(clip a, int mask) {{");
        Line("    # Match the decoded 5.1 (back or side) speaker layout, not just the channel count.");
        Line("    if (a.AudioChannels() != 6 || (mask != $3F && mask != $60F)) {");
        Line("        return a.GetChannel(1, 2)  # unknown/other layout: no speaker positions assumed");
        Line("    }");
        Line("    # FL, FR, FC, LFE, SL, SR: centre and surrounds at -3 dB relative to fronts.");
        Line("    # Omit LFE and scale the weights so each side sums to 1 (headroom).");
        Line("    fc = a.GetChannel(3)");
        Line("    l = MixAudio(MixAudio(a.GetChannel(1), fc, 0.41421356, 0.29289322), a.GetChannel(5), 1.0, 0.29289322)");
        Line("    r = MixAudio(MixAudio(a.GetChannel(2), fc, 0.41421356, 0.29289322), a.GetChannel(6), 1.0, 0.29289322)");
        Line("    return MonoToStereo(l, r).SetChannelMask(true, 3)");
        Line("}");
        Line();
    }

    // ---- Helpers ----------------------------------------------------------------------

    private static int Even(double x) => Math.Max(2, (int)Math.Round(x / 2) * 2);

    private static bool IsRgbFormat(string pf) =>
        pf.StartsWith("rgb") || pf.StartsWith("bgr") || pf.StartsWith("argb") || pf.StartsWith("abgr") ||
        pf.StartsWith("gbr") || pf.StartsWith("0rgb") || pf.StartsWith("0bgr") || pf == "pal8";

    /// <summary>What FFMS2 delivers for an ffmpeg YUV pixel format, after ConvertBits(8).</summary>
    private static string? YuvFamily(string? pf)
    {
        if (pf == null) return null;
        if (pf.StartsWith("yuv420") || pf.StartsWith("yuvj420") || pf.StartsWith("nv12") || pf.StartsWith("nv21") ||
            pf.StartsWith("p010") || pf.StartsWith("p016")) return "YV12";
        if (pf.StartsWith("yuv422") || pf.StartsWith("yuvj422")) return "YV16";
        if (pf.StartsWith("yuv444") || pf.StartsWith("yuvj444")) return "YV24";
        return null;
    }

    private void Line(string s = "") => (s.Length == 0 ? _sb : _sb.Append(_indent).Append(s)).Append("\r\n");

    /// <summary>Statements with more pieces than this are wrapped onto continuation lines.</summary>
    private const int WrapPieces = 4;
    private const int WrapWidth = 100;

    /// <summary>
    /// Emits one statement made of <paramref name="fragments"/> (a line break is allowed before each
    /// fragment but the first). Up to <see cref="WrapPieces"/> pieces stay on one line; longer ones are
    /// wrapped at about <see cref="WrapWidth"/> columns with AviSynth's trailing <c>\</c> continuation.
    /// </summary>
    private void EmitWrapped(List<string> fragments, int pieces)
    {
        if (pieces <= WrapPieces)
        {
            Line(string.Concat(fragments));
            return;
        }
        var line = new StringBuilder();
        string lead = "";
        foreach (var f in fragments)
        {
            if (line.Length > 0 && lead.Length + line.Length + f.Length > WrapWidth)
            {
                Line(lead + line.ToString().TrimEnd() + " \\");
                lead = "    ";
                line.Clear();
                line.Append(f.TrimStart());
                continue;
            }
            line.Append(f);
        }
        Line(lead + line);
    }

    /// <summary>Emits <c>a ++ b ++ c</c> as one statement (wrapped when long).</summary>
    private void EmitSplice(IReadOnlyList<string> pieces) =>
        EmitWrapped(pieces.Select((p, i) => i == 0 ? p : " ++ " + p).ToList(), pieces.Count);

    /// <summary>
    /// One variable built as a single chained expression (<c>v = source.A().B()  # notes</c>) instead
    /// of a line per step. <see cref="Flush"/> writes it; later steps then continue from the variable.
    /// </summary>
    private sealed class Chain(ScriptGenerator g, string variable, string source)
    {
        private string _expr = source;
        private readonly List<string> _notes = [];
        public string Var => variable;
        public void Add(string suffix, string? note = null)
        {
            _expr += suffix;
            if (note != null) _notes.Add(note);
        }
        public void Note(string note) => _notes.Add(note);
        public void Flush()
        {
            if (_expr == variable && _notes.Count == 0) return;
            g.Line($"{variable} = {_expr}{(_notes.Count > 0 ? "  # " + string.Join("; ", _notes) : "")}");
            _expr = variable;
            _notes.Clear();
        }
    }

    // Problems carry the thing they are about, the group that contains it (if any), structured
    // timeline/item ids when they are known, the script variable (if any) and a plain sentence, so
    // the timeline bar can show the sentence and the Script tab the variable too.
    private ScriptProblem MakeProblem(bool isError, ScriptProblemKind kind, string variable, string text)
    {
        string timelineId = _problemTimelineId;
        string itemId = _problemItemId;
        if (itemId.Length == 0 && variable.Length > 0 && _varContext.TryGetValue(variable, out var context))
        {
            timelineId = context.TimelineId;
            itemId = context.ItemId;
        }
        return new ScriptProblem
        {
            IsError = isError, Kind = kind, Group = _problemGroup, Variable = variable, Text = text,
            TimelineId = timelineId.Length > 0 ? timelineId : null,
            ItemId = itemId.Length > 0 ? itemId : null,
        };
    }

    private void Error(ScriptProblemKind kind, string variable, string text) =>
        _errors.Add(MakeProblem(true, kind, variable, text));

    private void Warn(ScriptProblemKind kind, string variable, string text) =>
        _warnings.Add(MakeProblem(false, kind, variable, text));

    private GeneratedScript Result(int frames)
    {
        InsertMotionFunctions();
        return ResultText(frames);
    }

    private GeneratedScript ResultText(int frames) => new()
    {
        Text = _sb.ToString(),
        Errors = _errors,
        Warnings = _warnings,
        FrameCount = frames,
    };
}
