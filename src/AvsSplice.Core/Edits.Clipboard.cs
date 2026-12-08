// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using AvsSplice.Core.Generation;
using AvsSplice.Core.Model;
using Group = AvsSplice.Core.Model.Group;

namespace AvsSplice.Core;

/// <summary>What a copied timeline item is (the clipboard holds one item at a time).</summary>
public enum TimelineClipKind { Segment, Overlay, Text, Audio }

/// <summary>
/// A media file a copied item uses: the id in the source project and its path, so a paste into a
/// different project can find the same file under another id (or refuse when it is missing).
/// </summary>
public sealed record ClipMediaRef(string Id, string Path);

/// <summary>
/// Copied timeline items, ready to paste. This is an in-process clipboard payload (the app keeps
/// one instance); everything here is plain model JSON so a system clipboard format could store the
/// same shape later. A copied group clip carries the definitions of its whole group subtree.
/// </summary>
public sealed class TimelineClip
{
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;

    /// <summary>Project frame rate at copy time; a paste into a different rate rescales the frames.</summary>
    public Rational SourceFps { get; set; }

    /// <summary>Media files used by <see cref="Segments"/>/<see cref="Overlays"/>/<see cref="Audio"/> and the groups.</summary>
    public List<ClipMediaRef> Media { get; set; } = [];

    /// <summary>Group definitions used by the copied items, including nested groups (deep copied on paste).</summary>
    public List<Group> Groups { get; set; } = [];

    public List<Segment> Segments { get; set; } = [];
    public List<OverlayItem> Overlays { get; set; } = [];
    public List<TextItem> Texts { get; set; } = [];
    public List<AudioClip> Audio { get; set; } = [];

    [JsonIgnore]
    public int Count => Segments.Count + Overlays.Count + Texts.Count + Audio.Count;

    /// <summary>The single kind in this payload, or null when it is empty.</summary>
    [JsonIgnore]
    public TimelineClipKind? Kind =>
        Segments.Count > 0 ? TimelineClipKind.Segment
        : Overlays.Count > 0 ? TimelineClipKind.Overlay
        : Texts.Count > 0 ? TimelineClipKind.Text
        : Audio.Count > 0 ? TimelineClipKind.Audio
        : null;
}

/// <summary>What a paste/duplicate produced, so the app can select it and move the playhead onto it.</summary>
public sealed record PastedItem(TimelineClipKind Kind, int Index, int Start);

/// <summary>A paste that cannot be done (missing media, broken group definitions). The app shows the message.</summary>
public sealed class ClipboardPasteException(string message) : Exception(message);

public static partial class Edits
{
    private static readonly Regex CopyLabelPattern =
        new(@"^(?<stem>.+?) copy(?<n>\d*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Takes a deep copy of one timeline item (plus the group definitions its group clips use).
    /// Media stays referenced by id and path; nothing is duplicated in the media bin.
    /// </summary>
    public static TimelineClip CopyClip(Project p, Timeline timeline, TimelineClipKind kind, int index)
    {
        var data = new TimelineClip { SourceFps = p.Settings.Fps };
        switch (kind)
        {
            case TimelineClipKind.Segment:
                var seg = timeline.Main[index];
                data.Segments.Add(seg);
                if (seg.GroupId is { } gid) CollectGroups(p, gid, data.Groups);
                break;
            case TimelineClipKind.Overlay:
                data.Overlays.Add(timeline.Overlays[index]);
                break;
            case TimelineClipKind.Text:
                data.Texts.Add(timeline.Texts[index]);
                break;
            case TimelineClipKind.Audio:
                data.Audio.Add(timeline.Audio[index]);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(kind));
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var timelines = new List<Timeline> { new() { Main = data.Segments, Overlays = data.Overlays, Texts = data.Texts, Audio = data.Audio } };
        timelines.AddRange(data.Groups.Select(g => g.Content));
        foreach (var tl in timelines)
        {
            foreach (var s in tl.Main)
                if (!s.IsGroup) AddMedia(s.MediaId);
            foreach (var o in tl.Overlays)
            {
                if (o.Kind == OverlayKind.Media) AddMedia(o.MediaId);
                if (o.Mask == OverlayMask.MaskClip) AddMedia(o.MaskMediaId);
            }
            foreach (var a in tl.Audio) AddMedia(a.MediaId);
        }

        // The clipboard must not follow later edits of the source item.
        return ProjectFile.Clone(data);

        void AddMedia(string? id)
        {
            if (string.IsNullOrEmpty(id) || !seen.Add(id)) return;
            data.Media.Add(new ClipMediaRef(id, p.FindMedia(id)?.Path ?? ""));
        }
    }

    /// <summary>Null when <see cref="Paste"/> can run, otherwise the reason to show the user.</summary>
    public static string? PasteProblem(Project p, TimelineClip clip)
    {
        try
        {
            PrepareClip(p, clip);
            return null;
        }
        catch (ClipboardPasteException ex)
        {
            return ex.Message;
        }
    }

    /// <summary>
    /// Pastes the copied item into <paramref name="timeline"/>. Overlays/text/audio start at the
    /// playhead; video items go immediately after the clip under the playhead (or at the end).
    /// </summary>
    public static PastedItem Paste(Project p, Timeline timeline, TimelineClip clip, int playhead)
    {
        var data = PrepareClip(p, clip);
        return InsertClip(p, timeline, data, Math.Max(0, playhead), null, afterCopiedItem: false);
    }

    /// <summary>
    /// Duplicates the copied item immediately after the item it came from (Ctrl+D). For video
    /// items <paramref name="sourceSegmentIndex"/> is the item's index on the main track.
    /// </summary>
    public static PastedItem Duplicate(Project p, Timeline timeline, TimelineClip clip, int sourceSegmentIndex)
    {
        var data = PrepareClip(p, clip);
        return InsertClip(p, timeline, data, 0, sourceSegmentIndex, afterCopiedItem: true);
    }

    private static void CollectGroups(Project p, string groupId, List<Group> into)
    {
        if (into.Any(g => g.Id == groupId)) return;
        if (p.FindGroup(groupId) is not { } group) return; // paste reports the broken clip
        into.Add(group);
        foreach (var seg in group.Content.Main)
            if (seg.GroupId is { } nested) CollectGroups(p, nested, into);
    }

    /// <summary>Clones the clipboard, resolves its media in the target project, rescales and clamps it.</summary>
    private static TimelineClip PrepareClip(Project p, TimelineClip clip)
    {
        var data = ProjectFile.Clone(clip);
        if (data.Version > TimelineClip.CurrentVersion)
            throw new ClipboardPasteException("The clipboard was created by a newer AvsSplice version.");
        if (data.Count == 0)
            throw new ClipboardPasteException("There is nothing in the clipboard.");
        ValidateGroups(data);
        ResolveMedia(p, data);
        if (data.SourceFps.IsValid && p.Settings.Fps.IsValid && data.SourceFps != p.Settings.Fps)
            ScaleToTargetRate(p, data);
        NormalizeRanges(p, data);
        return data;
    }

    /// <summary>Fails before any mutation when a copied group clip's definition is missing.</summary>
    private static void ValidateGroups(TimelineClip data)
    {
        var ids = new HashSet<string>(data.Groups.Select(g => g.Id), StringComparer.Ordinal);
        var timelines = new List<Timeline> { new() { Main = data.Segments, Overlays = data.Overlays, Texts = data.Texts, Audio = data.Audio } };
        timelines.AddRange(data.Groups.Select(g => g.Content));
        foreach (var tl in timelines)
            foreach (var seg in tl.Main)
                if (seg.IsGroup && (seg.GroupId is not { } gid || !ids.Contains(gid)))
                    throw new ClipboardPasteException("Can't paste: the copied group uses a missing group definition.");
    }

    private static void ResolveMedia(Project p, TimelineClip data)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        var missing = new List<string>();
        foreach (var media in data.Media)
        {
            // The same project has the id; another project may only share the file path.
            var byId = p.FindMedia(media.Id);
            var target = byId != null && SamePath(byId.Path, media.Path)
                ? byId
                : p.Media.FirstOrDefault(m => SamePath(m.Path, media.Path));
            if (target == null)
            {
                missing.Add(string.IsNullOrWhiteSpace(media.Path) ? media.Id : Path.GetFileName(media.Path));
                continue;
            }
            map[media.Id] = target.Id;
        }
        if (missing.Count > 0)
        {
            string files = string.Join(", ", missing.Distinct(StringComparer.OrdinalIgnoreCase).Select(f => $"\"{f}\""));
            throw new ClipboardPasteException(missing.Count == 1
                ? $"Can't paste: media {files} is not in this project's media bin. Import it first."
                : $"Can't paste: these media files are not in this project's media bin: {files}. Import them first.");
        }

        var timelines = new List<Timeline> { new() { Main = data.Segments, Overlays = data.Overlays, Texts = data.Texts, Audio = data.Audio } };
        timelines.AddRange(data.Groups.Select(g => g.Content));
        foreach (var tl in timelines)
        {
            foreach (var s in tl.Main)
                if (!s.IsGroup && s.MediaId.Length > 0) s.MediaId = MapId(s.MediaId);
            foreach (var o in tl.Overlays)
            {
                if (o.Kind == OverlayKind.Media && o.MediaId.Length > 0) o.MediaId = MapId(o.MediaId);
                if (o.Mask == OverlayMask.MaskClip && o.MaskMediaId is { Length: > 0 } mask) o.MaskMediaId = MapId(mask);
            }
            foreach (var a in tl.Audio)
                if (a.MediaId.Length > 0) a.MediaId = MapId(a.MediaId);
        }

        string MapId(string id) => map.TryGetValue(id, out var mapped)
            ? mapped
            : throw new ClipboardPasteException($"Can't paste: the copied item uses unknown media \"{id}\".");
    }

    private static bool SamePath(string a, string b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
        try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException)
        {
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// Rescales every frame value for a paste into a project with another frame rate. A throwaway
    /// project reuses <see cref="ApplySettings"/> so pasted items follow exactly the same rules as
    /// an fps change (group content first, then group clip windows, media clamps).
    /// </summary>
    private static void ScaleToTargetRate(Project p, TimelineClip data)
    {
        var temp = new Project
        {
            Settings = p.Settings.Clone(),
            Media = p.Media,
            Timeline = new Timeline
            {
                Main = data.Segments,
                Overlays = data.Overlays,
                Texts = data.Texts,
                Audio = data.Audio,
            },
            Groups = data.Groups,
        };
        temp.Settings.Fps = data.SourceFps;
        ApplySettings(temp, p.Settings);
        data.Segments = temp.Timeline.Main;
        data.Overlays = temp.Timeline.Overlays;
        data.Texts = temp.Timeline.Texts;
        data.Audio = temp.Timeline.Audio;
        data.Groups = temp.Groups;
    }

    /// <summary>Clamps copied ranges to the target project's media lengths and group content.</summary>
    private static void NormalizeRanges(Project p, TimelineClip data)
    {
        var timelines = new List<Timeline> { new() { Main = data.Segments, Overlays = data.Overlays, Texts = data.Texts, Audio = data.Audio } };
        timelines.AddRange(data.Groups.Select(g => g.Content));

        int ContentLength(string? groupId) =>
            data.Groups.FirstOrDefault(g => g.Id == groupId)?.Content.LayoutMain().Length ?? 0;
        int MediaLength(MediaItem m) => Math.Max(1, m.FramesAt(p.Settings.Fps) ?? p.Settings.DefaultImageFrames);

        foreach (var tl in timelines)
        {
            foreach (var seg in tl.Main)
            {
                if (seg.IsGroup)
                {
                    int content = ContentLength(seg.GroupId);
                    if (content <= 0) continue;
                    seg.In = Math.Clamp(seg.In, 0, content - 1);
                    seg.Out = seg.In + Math.Clamp(seg.SourceLength, 1, content - seg.In) - 1;
                }
                else if (!seg.IsEmpty && p.FindMedia(seg.MediaId) is { } media)
                {
                    int total = MediaLength(media);
                    seg.In = Math.Clamp(seg.In, 0, total - 1);
                    seg.Out = seg.In + Math.Clamp(seg.SourceLength, 1, total - seg.In) - 1;
                }
            }

            foreach (var o in tl.Overlays)
            {
                o.Start = Math.Max(0, o.Start);
                o.Length = Math.Max(1, o.Length);
                if (OverlayHasSource(p, o) && p.FindMedia(o.MediaId) is { } media)
                {
                    int total = MediaLength(media);
                    o.In = Math.Clamp(o.In, 0, total - 1);
                    o.Length = Math.Clamp(o.Length, 1, total - o.In);
                }
            }

            foreach (var t in tl.Texts)
            {
                t.Start = Math.Max(0, t.Start);
                t.Length = Math.Max(1, t.Length);
            }

            foreach (var a in tl.Audio)
            {
                a.Start = Math.Max(0, a.Start);
                if (p.FindMedia(a.MediaId) is not { } media) continue;
                int total = MediaLength(media);
                a.In = Math.Clamp(a.In, 0, total - 1);
                a.Out = a.In + Math.Clamp(a.Length, 1, total - a.In) - 1;
            }
        }
    }

    private static PastedItem InsertClip(Project p, Timeline timeline, TimelineClip data,
        int playhead, int? afterSegmentIndex, bool afterCopiedItem)
    {
        // Ids must stay unique across the whole project, including the group definitions the
        // payload brought along. Keeping the payload's old ids "used" avoids reusing them too.
        var used = new HashSet<string>(StringComparer.Ordinal) { "" };
        foreach (var m in p.Media) used.Add(m.Id);
        foreach (var tl in p.AllTimelines())
        {
            foreach (var s in tl.Main) used.Add(s.Id);
            foreach (var o in tl.Overlays) used.Add(o.Id);
            foreach (var t in tl.Texts) used.Add(t.Id);
            foreach (var a in tl.Audio) used.Add(a.Id);
        }
        foreach (var g in p.Groups) used.Add(g.Id);
        foreach (var g in data.Groups)
        {
            used.Add(g.Id);
            AddItemIds(g.Content);
        }
        AddItemIds(new Timeline { Main = data.Segments, Overlays = data.Overlays, Texts = data.Texts, Audio = data.Audio });

        string NewId(string prefix)
        {
            for (int n = 1; ; n++)
            {
                string id = prefix + n.ToString(CultureInfo.InvariantCulture);
                if (used.Add(id)) return id;
            }
        }

        void AddItemIds(Timeline tl)
        {
            foreach (var s in tl.Main) used.Add(s.Id);
            foreach (var o in tl.Overlays) used.Add(o.Id);
            foreach (var t in tl.Texts) used.Add(t.Id);
            foreach (var a in tl.Audio) used.Add(a.Id);
        }

        // Group clip names must stay unique (they become AviSynth function names). The top-level
        // clip keeps the hierarchy of a copied copy: "Foo" → "Foo copy" → "Foo copy2" → …
        var usedLabels = CollectGroupLabelKeys(p);
        foreach (var seg in data.Segments)
            if (seg.IsGroup) seg.Label = NextCopyLabel(usedLabels, seg.Label);

        var oldGroupIds = data.Groups.Select(g => g.Id).ToList();
        var groupMap = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < data.Groups.Count; i++) groupMap[oldGroupIds[i]] = NewId("g");

        for (int i = 0; i < data.Groups.Count; i++)
        {
            var group = data.Groups[i];
            group.Id = groupMap[oldGroupIds[i]];
            foreach (var seg in group.Content.Main)
            {
                if (seg.GroupId is { } nested)
                    seg.GroupId = groupMap.TryGetValue(nested, out var mapped)
                        ? mapped
                        : throw new ClipboardPasteException("Can't paste: the copied group uses a missing group definition.");
                if (seg.IsGroup) seg.Label = NextCopyLabel(usedLabels, seg.Label);
                seg.Id = NewId("s");
            }
            foreach (var o in group.Content.Overlays) o.Id = NewId("o");
            foreach (var t in group.Content.Texts) t.Id = NewId("t");
            foreach (var a in group.Content.Audio) a.Id = NewId("a");
            p.Groups.Add(group);
        }

        foreach (var seg in data.Segments)
        {
            if (seg.GroupId is { } gid)
                seg.GroupId = groupMap.TryGetValue(gid, out var mapped)
                    ? mapped
                    : throw new ClipboardPasteException("Can't paste: the copied group uses a missing group definition.");
            seg.Id = NewId("s");
        }
        foreach (var o in data.Overlays) o.Id = NewId("o");
        foreach (var t in data.Texts) t.Id = NewId("t");
        foreach (var a in data.Audio) a.Id = NewId("a");

        if (data.Segments.Count > 0)
        {
            int at = afterSegmentIndex is int source
                ? Math.Clamp(source + 1, 0, timeline.Main.Count)
                : HitTest(p, playhead, timeline) is int hit and >= 0 ? hit + 1 : timeline.Main.Count;
            for (int i = 0; i < data.Segments.Count; i++) timeline.Main.Insert(at + i, data.Segments[i]);
            int start = timeline.LayoutMain().Starts[at];
            return new PastedItem(TimelineClipKind.Segment, at, start);
        }

        if (data.Overlays.Count > 0)
        {
            int first = timeline.Overlays.Count;
            foreach (var o in data.Overlays)
            {
                o.Start = afterCopiedItem ? o.End + 1 : playhead;
                o.Lane = FreeLane(timeline.Overlays.Select(x => (x.Lane, x.Start, x.End)),
                    o.Start, o.End, Math.Max(0, o.Lane));
                timeline.Overlays.Add(o);
            }
            return new PastedItem(TimelineClipKind.Overlay, first, timeline.Overlays[first].Start);
        }

        if (data.Texts.Count > 0)
        {
            int first = timeline.Texts.Count;
            foreach (var t in data.Texts)
            {
                t.Start = afterCopiedItem ? t.End + 1 : playhead;
                t.Lane = FreeLane(timeline.Texts.Select(x => (x.Lane, x.Start, x.End)),
                    t.Start, t.End, Math.Max(0, t.Lane));
                timeline.Texts.Add(t);
            }
            return new PastedItem(TimelineClipKind.Text, first, timeline.Texts[first].Start);
        }

        int firstAudio = timeline.Audio.Count;
        foreach (var a in data.Audio)
        {
            a.Start = afterCopiedItem ? a.End + 1 : playhead;
            a.Lane = FreeLane(timeline.Audio.Select(x => (x.Lane, x.Start, x.End)),
                a.Start, a.End, Math.Max(0, a.Lane));
            timeline.Audio.Add(a);
        }
        return new PastedItem(TimelineClipKind.Audio, firstAudio, timeline.Audio[firstAudio].Start);
    }

    private static HashSet<string> CollectGroupLabelKeys(Project p)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tl in p.AllTimelines())
            foreach (var seg in tl.Main)
                if (seg.IsGroup && AvsSyntax.SanitizeIdentifierPart(seg.Label) is { Length: > 0 } key)
                    used.Add(key);
        return used;
    }

    /// <summary>
    /// A name for a pasted group clip: "Foo copy", then "Foo copy2", "Foo copy3", … (duplicating a
    /// copy continues its numbering). Unique by sanitized script function name like any label.
    /// </summary>
    private static string NextCopyLabel(HashSet<string> used, string? sourceLabel)
    {
        string label = (sourceLabel ?? "").Trim();
        if (AvsSyntax.SanitizeIdentifierPart(label).Length == 0) label = "Group";
        string stem = label;
        int first = 1;
        if (CopyLabelPattern.Match(label) is { Success: true } match)
        {
            stem = match.Groups["stem"].Value.TrimEnd();
            string digits = match.Groups["n"].Value;
            first = digits.Length == 0 ? 2
                : int.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && n < int.MaxValue
                    ? n + 1
                    : 2;
        }
        for (int n = first; ; n++)
        {
            string candidate = n == 1 ? stem + " copy" : stem + " copy" + n.ToString(CultureInfo.InvariantCulture);
            if (used.Add(AvsSyntax.SanitizeIdentifierPart(candidate))) return candidate;
        }
    }
}
