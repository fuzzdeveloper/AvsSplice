using System.Text.Json;
using System.Text.Json.Serialization;
using AvsEditor.Core.Model;

namespace AvsEditor.Core;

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
        string? dir = projectPath != null ? Path.GetDirectoryName(Path.GetFullPath(projectPath)) : null;
        if (dir != null)
            foreach (var m in project.Media)
                if (!Path.IsPathRooted(m.Path)) m.Path = Path.GetFullPath(Path.Combine(dir, m.Path));
        return project;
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
