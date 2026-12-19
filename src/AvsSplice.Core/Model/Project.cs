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

    // Ids are allocated monotonically for the running process, so removing an item or replacing
    // a project never recycles an id that an agent or undo snapshot may still refer to. The
    // counters are process state, not project data, so serialization stays unchanged.
    private static readonly object IdLock = new();
    private static readonly Dictionary<string, int> NextIds = new(StringComparer.Ordinal);

    private static IEnumerable<string> EnumerateIds(Project p)
    {
        foreach (var m in p.Media) yield return m.Id;
        foreach (var tl in p.AllTimelines())
        {
            foreach (var s in tl.Main) yield return s.Id;
            foreach (var t in tl.Texts) yield return t.Id;
            foreach (var a in tl.Audio) yield return a.Id;
            foreach (var o in tl.Overlays) yield return o.Id;
        }
        foreach (var g in p.Groups) yield return g.Id;
    }

    private static void ReserveLocked(IEnumerable<string> ids)
    {
        foreach (string id in ids)
        {
            int cut = id.Length;
            while (cut > 0 && char.IsDigit(id[cut - 1])) cut--;
            if (cut == 0 || cut == id.Length || !int.TryParse(id.AsSpan(cut), out int number)) continue;
            string prefix = id[..cut];
            if (!NextIds.TryGetValue(prefix, out int max) || number > max) NextIds[prefix] = number;
        }
    }

    /// <summary>
    /// Seeds the process-wide id counters from ids already in a loaded or manually built project,
    /// so the next id cannot reuse one that is about to be deleted from that project.
    /// </summary>
    internal static void ReserveExistingIds(Project project)
    {
        lock (IdLock) ReserveLocked(EnumerateIds(project));
    }

    /// <summary>Creates a short id ("m1", "s3", …) that is not recycled within this app session.</summary>
    public string NewId(string prefix)
    {
        lock (IdLock)
        {
            var used = new HashSet<string>(EnumerateIds(this), StringComparer.Ordinal) { string.Empty };
            ReserveLocked(used);
            NextIds.TryGetValue(prefix, out int next);
            while (true)
            {
                next++;
                string id = prefix + next;
                if (used.Contains(id)) continue;
                NextIds[prefix] = next;
                return id;
            }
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
