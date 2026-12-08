// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AvsSplice.Core.Model;

namespace AvsSplice.Core;

/// <summary>An autosaved project found on disk (see <see cref="Autosave"/>).</summary>
public sealed record PendingAutosave(
    string FilePath, string? OriginalPath, string Title, DateTime SavedUtc, Project Project);

/// <summary>
/// Crash-recovery copies of the open project, written by the app's autosave timer.
/// <para>
/// One file per project: the name carries the project's file name plus a hash of its full path
/// (a never-saved project uses the process id instead), so repeated crashes on one project
/// overwrite the same file. The content is a small header — where the project came from and when
/// it was written — followed by the project JSON with <b>absolute</b> media paths, so the file can
/// be read back no matter where it, or the project, ends up. Writes are atomic (temp + move), so a
/// crash mid-write leaves the previous copy intact; <see cref="Prune"/> clears out the rest.
/// </para>
/// </summary>
public static class Autosave
{
    public const string Extension = ".avsautosave";

    private const string TempExtension = ".tmp";

    /// <summary>Recovery copies older than this are no longer offered.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(14);

    /// <summary>How many recovery copies are kept (newest win) when more pile up.</summary>
    public const int MaxFiles = 10;

    private static readonly JsonSerializerOptions Format = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private sealed class Envelope
    {
        public Header Autosave { get; set; } = new();
        public JsonElement Project { get; set; }
    }

    private sealed class Header
    {
        public string? OriginalPath { get; set; }
        public string Title { get; set; } = "Untitled";
        public DateTime SavedUtc { get; set; }
    }

    /// <summary>File name used for a project (same path ⇒ same name; null ⇒ this process's untitled one).</summary>
    public static string FileNameFor(string? projectPath)
    {
        if (projectPath == null) return $"untitled-{Environment.ProcessId}{Extension}";
        string full = Path.GetFullPath(projectPath);
        return $"{Sanitize(Path.GetFileNameWithoutExtension(full))}-{Hash(full)}{Extension}";
    }

    /// <summary>Serializes a project (with absolute media paths) into the autosave file format.</summary>
    public static string CreateText(Project project, string? originalPath, DateTime savedUtc) =>
        CreateText(ProjectFile.Serialize(project, null), originalPath, savedUtc);

    /// <summary>Wraps already-serialized project JSON as an autosave file.</summary>
    public static string CreateText(string projectJson, string? originalPath, DateTime savedUtc)
    {
        using var doc = JsonDocument.Parse(projectJson);
        var envelope = new Envelope
        {
            Autosave = new Header
            {
                OriginalPath = originalPath,
                Title = TitleFor(originalPath),
                SavedUtc = savedUtc,
            },
            Project = doc.RootElement.Clone(),
        };
        return JsonSerializer.Serialize(envelope, Format);
    }

    /// <summary>Writes the project to <paramref name="folder"/> and returns the file it went to.</summary>
    public static string Write(string folder, Project project, string? originalPath, DateTime savedUtc) =>
        WriteJson(folder, ProjectFile.Serialize(project, null), originalPath, savedUtc);

    /// <summary>Writes already-serialized project JSON, atomically, and returns the file path.</summary>
    public static string WriteJson(string folder, string projectJson, string? originalPath, DateTime savedUtc) =>
        WriteTo(Path.Combine(folder, FileNameFor(originalPath)), projectJson, originalPath, savedUtc);

    /// <summary>
    /// Writes to one specific file, atomically. Used by the app to keep updating a file it adopted
    /// after a recovery: an untitled project's own name contains the process id, so recomputing it
    /// in the next session would leave the recovered copy behind and start a second one.
    /// </summary>
    public static string WriteTo(string file, string projectJson, string? originalPath, DateTime savedUtc)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        string tmp = file + TempExtension;
        File.WriteAllText(tmp, CreateText(projectJson, originalPath, savedUtc));
        File.Move(tmp, file, overwrite: true);
        return file;
    }

    /// <summary>Reads one autosave file; null when it is unreadable, foreign or corrupt.</summary>
    public static PendingAutosave? Read(string file)
    {
        try
        {
            var envelope = JsonSerializer.Deserialize<Envelope>(File.ReadAllText(file), Format);
            if (envelope?.Project.ValueKind != JsonValueKind.Object) return null;
            var project = ProjectFile.Deserialize(envelope.Project.GetRawText());
            var header = envelope.Autosave;
            return new PendingAutosave(file, header.OriginalPath, header.Title, Utc(header.SavedUtc), project);
        }
        catch (Exception)
        {
            return null; // a half-written or hand-edited file is simply not offered
        }
    }

    /// <summary>Every readable autosave in <paramref name="folder"/>, newest first.</summary>
    public static IReadOnlyList<PendingAutosave> LoadAll(string folder)
    {
        var pending = new List<PendingAutosave>();
        try
        {
            if (!Directory.Exists(folder)) return pending;
            foreach (string file in Directory.EnumerateFiles(folder, "*" + Extension))
                if (Read(file) is { } one) pending.Add(one);
        }
        catch (Exception)
        {
            // A folder we cannot list (permissions, removed drive) behaves like an empty one.
        }
        return pending.OrderByDescending(p => p.SavedUtc).ToList();
    }

    /// <summary>Deletes one autosave file (and its leftover temp file).</summary>
    public static void Discard(string file)
    {
        TryDelete(file);
        TryDelete(file + TempExtension);
    }

    /// <summary>Deletes the autosave written for a project path.</summary>
    public static void DiscardFor(string folder, string projectPath) =>
        Discard(Path.Combine(folder, FileNameFor(projectPath)));

    /// <summary>
    /// Drops recovery copies that are too old or too many, plus temp files a crash left behind.
    /// Called once at startup, before the session writes anything.
    /// </summary>
    public static void Prune(string folder, TimeSpan? maxAge = null, int maxFiles = MaxFiles)
    {
        var cutoff = DateTime.UtcNow - (maxAge ?? MaxAge);
        try
        {
            if (!Directory.Exists(folder)) return;
            foreach (string tmp in Directory.EnumerateFiles(folder, "*" + Extension + TempExtension))
                if (File.GetLastWriteTimeUtc(tmp) < DateTime.UtcNow - TimeSpan.FromHours(1)) TryDelete(tmp);

            var pending = LoadAll(folder);
            for (int i = 0; i < pending.Count; i++)
                if (i >= maxFiles || pending[i].SavedUtc < cutoff) Discard(pending[i].FilePath);

            // Files that no longer read back (corrupt, or from another tool) go once they are old.
            foreach (string file in Directory.EnumerateFiles(folder, "*" + Extension))
                if (!pending.Any(p => string.Equals(p.FilePath, file, StringComparison.OrdinalIgnoreCase)) &&
                    File.GetLastWriteTimeUtc(file) < cutoff)
                    Discard(file);
        }
        catch (Exception)
        {
            // Best effort: a recovery folder we cannot tidy must not stop the app starting.
        }
    }

    private static string TitleFor(string? projectPath) =>
        projectPath != null ? Path.GetFileNameWithoutExtension(projectPath) : "Untitled";

    private static DateTime Utc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
    };

    /// <summary>Letters/digits/-/_/. only, lower case, so the name survives every file system.</summary>
    private static string Sanitize(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (char c in name)
            sb.Append(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '_');
        string s = sb.ToString().Trim('.', '_');
        if (s.Length > 40) s = s[..40];
        return s.Length == 0 ? "project" : s.ToLowerInvariant();
    }

    private static string Hash(string fullPath) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fullPath.ToUpperInvariant()))[..4]).ToLowerInvariant();

    private static void TryDelete(string file)
    {
        try { File.Delete(file); }
        catch { /* in use or already gone */ }
    }
}
