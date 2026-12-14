// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.IO;
using Microsoft.Win32;
using AvsSplice.Core.Model;

namespace AvsSplice.App;

/// <summary>Locates external tools: explicit setting first, then next to the app, then PATH, and
/// last of all in a bundled <c>tools</c> folder (searched recursively).
/// Plugins (ffms2.dll, LSMASHSource.dll, ImageSeq.dll) are additionally looked up in AviSynth+'s
/// autoload folders, which is where people actually install them.</summary>
internal static class Tools
{
    private static AppSettings _settings = new();

    public static AppSettings Settings
    {
        get => _settings;
        set { _settings = value; Refresh(); }
    }

    // A lookup touches the registry, every PATH entry and (last resort) a recursive folder walk,
    // and script generation asks for the tools/plugins on every edit. Memoize per configured
    // path, which also invalidates when a path is edited in place (the Options dialog does that).
    private static readonly Dictionary<string, string?> Resolved = new(StringComparer.Ordinal);
    private static readonly object ResolvedLock = new();

    /// <summary>Forgets all lookups, e.g. after the user changes a path or installs a tool.</summary>
    public static void Refresh()
    {
        lock (ResolvedLock) Resolved.Clear();
    }

    private static string? Cached(string key, Func<string?> find)
    {
        lock (ResolvedLock) if (Resolved.TryGetValue(key, out var hit)) return hit;
        var found = find();
        lock (ResolvedLock) Resolved[key] = found;
        return found;
    }

    public static string? Ffprobe => Cached($"ffprobe|{Settings.FfprobePath}", () => Resolve(Settings.FfprobePath, "ffprobe.exe"));
    public static string? Ffmpeg => Cached($"ffmpeg|{Settings.FfmpegPath}", () => Resolve(Settings.FfmpegPath, "ffmpeg.exe"));
    public static string? Qaac => Cached($"qaac|{Settings.QaacPath}", () =>
        Resolve(Settings.QaacPath, "qaac64.exe") ?? Resolve("", "qaac.exe"));

    /// <summary>Only new projects use defaults; saved projects keep their decoder.</summary>
    public static ProjectSettings DefaultProjectSettings() => new()
    {
        SourceLoader = DefaultSourceLoader(Ffms2 != null, Lsmash != null, Settings.SourceLoader),
    };

    /// <summary>
    /// The last explicit loader choice is used for new projects while that plugin is still
    /// available; otherwise fall back to the machine default (FFMS2 unless it is absent and
    /// L-SMASH is present).
    /// </summary>
    internal static SourceLoader DefaultSourceLoader(bool ffms2Found, bool lsmashFound, SourceLoader? preferred = null) =>
        preferred switch
        {
            SourceLoader.FFMS2 when ffms2Found => SourceLoader.FFMS2,
            SourceLoader.LSMASHWorks when lsmashFound => SourceLoader.LSMASHWorks,
            _ => !ffms2Found && lsmashFound ? SourceLoader.LSMASHWorks : SourceLoader.FFMS2,
        };

    private static readonly string[] PluginNames = ["ffms2.dll", @"ffms\x64\ffms2.dll", @"ffms2\x64\ffms2.dll"];

    /// <summary>ffms2.dll: setting, then app dir, then AviSynth+'s plugin folders, then PATH
    /// (plus their ffms\x64 subfolder), then the bundled <c>tools</c> folder.
    /// Null = rely on plugin autoload.</summary>
    public static string? Ffms2 => Cached($"ffms2|{Settings.Ffms2Path}", () =>
        File.Exists(Settings.Ffms2Path) ? Settings.Ffms2Path : FindPlugin(PluginNames));

    /// <summary>L-SMASH Works: same search order as FFMS2, including PATH-DIR\lsmash\x64.</summary>
    public static string? Lsmash => Cached($"lsmash|{Settings.LsmashPath}", () =>
        File.Exists(Settings.LsmashPath) ? Settings.LsmashPath :
        FindPlugin(["LSMASHSource.dll", @"lsmash\x64\LSMASHSource.dll"]));

    /// <summary>ImageSeq.dll (ImageSource for still images): same search order as FFMS2, so the
    /// copy next to avisynth.dll wins over an AviSynth+ install, keeping both versions matched.
    /// Null = rely on plugin autoload.</summary>
    public static string? ImageSeq => Cached($"imageseq|{Settings.ImageSeqPath}", () =>
        File.Exists(Settings.ImageSeqPath) ? Settings.ImageSeqPath : FindPlugin(["ImageSeq.dll"]));

    /// <summary>Plugin DLL lookup used by FFMS2, L-SMASH Works and ImageSeq.</summary>
    private static string? FindPlugin(string[] candidates)
    {
        foreach (var dir in PluginSearchDirs())
        {
            foreach (var candidate in candidates)
            {
                string p = Path.Combine(dir, candidate);
                if (File.Exists(p)) return p;
            }
        }

        // Bundled distribution: match on file name only, so nested folders are fine.
        foreach (var name in candidates.Select(Path.GetFileName).Distinct(StringComparer.OrdinalIgnoreCase))
            if (name != null && FindInBundledTools(name) is { } found) return found;
        return null;
    }

    /// <summary>
    /// Where to look for plugin DLLs: the app dir first, then AviSynth+'s autoload folders (that
    /// is where plugins are usually copied), then PATH. De-duplicated, existing dirs only.
    /// </summary>
    public static IEnumerable<string> PluginSearchDirs()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in new[] { AppContext.BaseDirectory }.Concat(AvsPluginDirs()).Concat(PathDirs()))
            if (seen.Add(dir)) yield return dir;
    }

    /// <summary>AviSynth+ autoload folders (plugins64, plugins64+) for our x64 process.</summary>
    private static IEnumerable<string> AvsPluginDirs()
    {
        var dirs = new List<string>();
        void Add(string? dir)
        {
            dir = dir?.Trim().Trim('"');
            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir)) dirs.Add(dir);
        }

        try
        {
            // The AviSynth+ installer writes this; we are x64 so we get the 64-bit view
            // (plugindir2_5 = plugins64, plugindir+ = plugins64+) without WOW6432Node redirect.
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Avisynth");
            if (key != null)
            {
                Add(key.GetValue("plugindir2_5") as string);
                Add(key.GetValue("plugindir+") as string);
                if (key.GetValue(null) is string install)
                {
                    Add(Path.Combine(install, "plugins64"));
                    Add(Path.Combine(install, "plugins64+"));
                }
            }
        }
        catch { /* no registry access: use the conventional location */ }

        // Registry missing or non-standard install: try the default install dir anyway.
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if (pf86.Length > 0)
        {
            Add(Path.Combine(pf86, "AviSynth+", "plugins64"));
            Add(Path.Combine(pf86, "AviSynth+", "plugins64+"));
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in dirs)
            if (seen.Add(dir)) yield return dir;
    }

    private static string? Resolve(string configured, string exe)
    {
        if (!string.IsNullOrWhiteSpace(configured)) return File.Exists(configured) ? configured : null;
        foreach (var dir in SearchDirs())
        {
            string p = Path.Combine(dir, exe);
            if (File.Exists(p)) return p;
        }
        return FindInBundledTools(exe);
    }

    private static string BundledToolsDir => Path.Combine(AppContext.BaseDirectory, "tools");

    /// <summary>
    /// Last resort for a distribution that bundles everything: a <c>tools</c> folder next to the
    /// app, searched recursively (the user may tuck things into a subfolder). Deliberately not
    /// used for AviSynth.dll: the host resolves that through the normal P/Invoke DLL search.
    /// </summary>
    private static string? FindInBundledTools(string fileName)
    {
        try
        {
            if (!Directory.Exists(BundledToolsDir)) return null;
            return Directory.EnumerateFiles(BundledToolsDir, fileName, SearchOption.AllDirectories).FirstOrDefault();
        }
        catch { /* unreadable folder: treat as absent */ }
        return null;
    }

    private static IEnumerable<string> SearchDirs()
    {
        yield return AppContext.BaseDirectory;
        foreach (var dir in PathDirs()) yield return dir;
    }

    private static IEnumerable<string> PathDirs()
    {
        foreach (var d in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            string t = d.Trim().Trim('"');
            if (t.Length > 0 && Directory.Exists(t)) yield return t;
        }
    }
}
