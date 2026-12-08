// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Text.Json;
using System.Text.Json.Serialization;
using AvsSplice.Core.Model;

namespace AvsSplice.Core;

/// <summary>Loads/saves <c>.avsproj</c> files. Media paths are stored relative to the project when possible.</summary>
public static class ProjectFile
{
    public const string Extension = ".avsproj";

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>
    /// Deep-clones a model object through the project file's JSON settings. Used by the timeline
    /// clipboard so copied items never follow later edits of their source.
    /// </summary>
    public static T Clone<T>(T value) =>
        JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, Options), Options)
        ?? throw new InvalidDataException("Empty JSON value.");

    public static string Serialize(Project project, string? projectPath = null)
    {
        string? dir = projectPath != null ? Path.GetDirectoryName(Path.GetFullPath(projectPath)) : null;
        var original = project.Media.Select(m => m.Path).ToList();
        try
        {
            if (dir != null)
                foreach (var m in project.Media) m.Path = MakeRelative(dir, m.Path);
            return JsonSerializer.Serialize(project, Options);
        }
        finally
        {
            for (int i = 0; i < project.Media.Count; i++) project.Media[i].Path = original[i];
        }
    }

    public static Project Deserialize(string json, string? projectPath = null)
    {
        var project = JsonSerializer.Deserialize<Project>(json, Options)
                      ?? throw new InvalidDataException("Empty project file.");
        if (project.Version > Project.CurrentVersion)
            throw new InvalidDataException($"Project was saved by a newer version (format {project.Version}).");
        MigrateGroupNames(project, json);
        Edits.EnsureUniqueGroupLabels(project);
        foreach (var tl in project.AllTimelines())
            foreach (var o in tl.Overlays) Edits.NormalizeKeyframes(o);
        foreach (var tl in project.AllTimelines())
            foreach (var t in tl.Texts) Edits.NormalizeKeyframes(t);
        string? dir = projectPath != null ? Path.GetDirectoryName(Path.GetFullPath(projectPath)) : null;
        if (dir != null)
            foreach (var m in project.Media)
                if (!Path.IsPathRooted(m.Path)) m.Path = Path.GetFullPath(Path.Combine(dir, m.Path));
        return project;
    }

    /// <summary>
    /// Groups used to have a name of their own (<c>groups[].name</c>). They don't any more: a
    /// group clip's label is its name. Older files still carry the name, so hand it to the clip
    /// that stands for the group when that clip has no label yet, then forget it.
    /// </summary>
    private static void MigrateGroupNames(Project project, string json)
    {
        if (!json.Contains("\"name\"", StringComparison.Ordinal)) return;
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("groups", out var groups) || groups.ValueKind != JsonValueKind.Array)
                return;
            foreach (var g in groups.EnumerateArray())
                if (g.TryGetProperty("id", out var id) && g.TryGetProperty("name", out var name) &&
                    id.GetString() is { Length: > 0 } gid && name.GetString() is { Length: > 0 } label)
                    names[gid] = label;
        }
        catch (JsonException)
        {
            return; // a malformed file fails to load anyway; don't turn that into a migration error
        }
        if (names.Count == 0) return;
        foreach (var tl in project.AllTimelines())
            foreach (var seg in tl.Main)
                if (seg.GroupId is { } gid && string.IsNullOrWhiteSpace(seg.Label) && names.TryGetValue(gid, out var label))
                    seg.Label = label;
    }

    public static void Save(Project project, string path)
    {
        string json = Serialize(project, path);
        // Write-then-replace so a crash mid-save never leaves a truncated project.
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, json);
        File.Move(tmp, path, overwrite: true);
    }

    public static Project Load(string path) => Deserialize(File.ReadAllText(path), path);

    private static string MakeRelative(string dir, string path)
    {
        if (!Path.IsPathRooted(path)) return path;
        // Only relativize within the same drive; keep "..\" hops to a sane depth.
        if (!string.Equals(Path.GetPathRoot(dir), Path.GetPathRoot(path), StringComparison.OrdinalIgnoreCase)) return path;
        string rel = Path.GetRelativePath(dir, path);
        int ups = 0;
        for (int i = 0; rel.AsSpan(i).StartsWith(@"..\"); i += 3) ups++;
        return ups > 2 ? path : rel;
    }
}
