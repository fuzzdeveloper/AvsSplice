// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.IO;
using System.Text.Json;
using AvsSplice.Core.Model;

namespace AvsSplice.App;

/// <summary>Per-user settings in %APPDATA%\AvsSplice\settings.json.</summary>
internal sealed class AppSettings
{
    public List<string> RecentFiles { get; set; } = [];
    public string PreviewMatrix { get; set; } = "Auto";
    public double Volume { get; set; } = 1.0;
    /// <summary>Null until the first-run mode choice; not a project setting.</summary>
    public bool? SimpleMode { get; set; }

    /// <summary>Last loader chosen in Advanced project settings; new projects use it while it is available.</summary>
    public SourceLoader? SourceLoader { get; set; }

    /// <summary>Explicit tool paths; empty = auto-detect (see <see cref="Tools"/>).</summary>
    public string FfprobePath { get; set; } = "";
    public string FfmpegPath { get; set; } = "";
    public string QaacPath { get; set; } = "";
    public string Ffms2Path { get; set; } = "";
    public string LsmashPath { get; set; } = "";
    public string ImageSeqPath { get; set; } = "";

    /// <summary>Last-used export options (output path is chosen per export).</summary>
    public AvsSplice.Core.Export.ExportSettings Export { get; set; } = new();

    /// <summary>Crash-recovery autosave interval in seconds; 0 turns autosave off.</summary>
    public int AutosaveSeconds { get; set; } = 60;

    /// <summary>
    /// Opt-in local automation endpoint for AI harnesses. Off by default; enabling it lets a
    /// connected local client inspect the live editor and render frames (running the project's
    /// trusted custom code; later phases add editing, files and export).
    /// </summary>
    public bool AutomationEnabled { get; set; }

    /// <summary>%APPDATA%\AvsSplice — settings, the error log and the autosave folder.</summary>
    internal static string DataFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AvsSplice");

    private static string FilePath => Path.Combine(DataFolder, "settings.json");

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Json) ?? new();
        }
        catch { /* corrupt settings: start fresh */ }
        return new();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
        }
        catch { /* non-fatal */ }
    }

    public void AddRecent(string path)
    {
        RecentFiles.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        RecentFiles.Insert(0, path);
        if (RecentFiles.Count > 10) RecentFiles.RemoveRange(10, RecentFiles.Count - 10);
    }
}
