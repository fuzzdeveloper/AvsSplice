// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

namespace AvsSplice.Core.Model;

/// <summary>Root of an <c>.avsproj</c> file.</summary>
public sealed class Project
{
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;
    public ProjectSettings Settings { get; set; } = new();

    /// <summary>
    /// Trusted project-wide AviSynth code emitted near the top of the generated script (after the
    /// source decoder's LoadPlugin and portable source wrappers, before generated
    /// helpers/media/timeline code). Use it for extra plugin loads, helper functions and runtime
    /// setup. Relative paths resolve from the project folder (the first media folder for an
    /// unsaved project).
    /// </summary>
    public string CustomCodeStart { get; set; } = "";

    /// <summary>
    /// Trusted project-wide AviSynth code emitted right before the final <c>return last</c>, after
    /// the whole timeline is built. Use it for a final post-process. Relative paths resolve from
    /// the project folder (the first media folder for an unsaved project).
    /// </summary>
    public string CustomCodeEnd { get; set; } = "";

    public List<MediaItem> Media { get; set; } = [];
    public Timeline Timeline { get; set; } = new();

    /// <summary>Group definitions referenced by group clips on the timelines.</summary>
    public List<Group> Groups { get; set; } = [];

    public MediaItem? FindMedia(string id) => Media.Find(m => m.Id == id);
    public Group? FindGroup(string? id) => id == null ? null : Groups.Find(g => g.Id == id);

    /// <summary>
    /// The user-facing name of a main-track clip: its label, else the media file name, "Blank
    /// clip" or "Group". Group clips carry their name in the label, so this is the one place
    /// that turns a clip into something to show the user.
    /// </summary>
    public string ClipName(Segment seg) =>
        seg.Label is { Length: > 0 } label ? label
        : seg.IsGroup ? "Group"
        : seg.IsBlank ? "Blank clip"
        : FindMedia(seg.MediaId)?.FileName ?? "(missing media)";

    /// <summary>
    /// The user-facing name of a group: the label of a clip that stands for it. Groups have no
    /// name of their own (copy/paste duplicates a group rather than sharing it), so the first
    /// labelled clip that references it wins, and "Group" is the fallback.
    /// </summary>
    public string GroupLabel(Group? group)
    {
        if (group == null) return "Group";
        foreach (var tl in AllTimelines())
            foreach (var seg in tl.Main)
                if (seg.GroupId == group.Id && seg.Label is { Length: > 0 } label) return label;
        return "Group";
    }

    /// <summary>Every timeline in the project: the main one plus each group's contents.</summary>
    public IEnumerable<Timeline> AllTimelines() => new[] { Timeline }.Concat(Groups.Select(g => g.Content));

    /// <summary>
    /// The first real media clip on a main track (the project timeline by default), recursing
    /// into groups: blank clips and nested groups that hold only blank clips are skipped, and
    /// missing media or repeated/cyclic group ids do not count. Used for a group's timeline
    /// colour and for the suggested export name of an unsaved project.
    /// </summary>
    public MediaItem? FirstMedia(Timeline? timeline = null) => FirstMedia(timeline ?? Timeline, []);

    private MediaItem? FirstMedia(Timeline tl, HashSet<string> seen)
    {
        foreach (var seg in tl.Main)
        {
            if (seg.IsBlank) continue;
            if (seg.GroupId is { } id)
            {
                if (!seen.Add(id) || FindGroup(id) is not { } group) continue;
                if (FirstMedia(group.Content, seen) is { } nested) return nested;
                continue;
            }
            if (FindMedia(seg.MediaId) is { } media) return media;
        }
        return null;
    }

    /// <summary>Creates a short id unique within this project ("m1", "s3", …).</summary>
    public string NewId(string prefix)
    {
        var used = new HashSet<string>(Media.Select(m => m.Id));
        used.Add(string.Empty);
        foreach (var tl in AllTimelines())
        {
            foreach (var s in tl.Main) used.Add(s.Id);
            foreach (var t in tl.Texts) used.Add(t.Id);
            foreach (var a in tl.Audio) used.Add(a.Id);
            foreach (var o in tl.Overlays) used.Add(o.Id);
        }
        foreach (var g in Groups) used.Add(g.Id);
        for (int i = 1; ; i++)
        {
            string id = prefix + i;
            if (!used.Contains(id)) return id;
        }
    }
}

public enum PixelType
{
    /// <summary>8-bit 4:2:0 – what x264 wants; the default.</summary>
    YV12,
    YV16,
    YV24,
    RGB32,
}

/// <summary>How a main-track source whose shape differs from the project is fitted.</summary>
public enum FitMode
{
    /// <summary>Scale to fit inside, pad with the border colour (letterbox/pillarbox).</summary>
    Fit,
    /// <summary>Scale to cover the whole frame, cropping the overflow.</summary>
    Fill,
    /// <summary>Scale to exactly the project size, ignoring aspect ratio.</summary>
    Stretch,
}

public enum SourceLoader
{
    FFMS2,
    LSMASHWorks,
}

public sealed class ProjectSettings
{
    /// <summary>Decoder for ordinary video/audio files; scripts and images use their own sources.</summary>
    public SourceLoader SourceLoader { get; set; } = SourceLoader.FFMS2;
    public int Width { get; set; } = 1920;
    public int Height { get; set; } = 1080;
    public Rational Fps { get; set; } = Rational.Fps30;
    public PixelType PixelType { get; set; } = PixelType.YV12;
    /// <summary>
    /// Preview only: build the graph in YV24 instead of a subsampled project format. Saved and
    /// exported scripts keep <see cref="PixelType"/>. See <c>GeneratorOptions.Render444</c>.
    /// </summary>
    public bool PreviewInYv24 { get; set; } = true;
    public int AudioRate { get; set; } = 48000;
    public int AudioChannels { get; set; } = 2;

    /// <summary>Default fit for main-track sources (can be overridden per segment).</summary>
    public FitMode Fit { get; set; } = FitMode.Fit;
    /// <summary>Padding colour as 0xRRGGBB.</summary>
    public int BorderColor { get; set; } = 0x000000;
    /// <summary>AviSynth resizer used for scaling (BilinearResize, Spline36Resize, LanczosResize, …).</summary>
    public string Resizer { get; set; } = "BilinearResize";

    /// <summary>Default length given to still images placed on the main track.</summary>
    public int DefaultImageFrames { get; set; } = 150;

    public ProjectSettings Clone() => (ProjectSettings)MemberwiseClone();
}
