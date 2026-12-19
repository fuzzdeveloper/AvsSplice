// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.IO;
using AvsSplice.Core.Media;
using AvsSplice.Core.Model;

namespace AvsSplice.Core.Import;

public sealed class AvsImportOptions
{
    /// <summary>Default source loader when the script does not clearly specify FFMS2 or L-SMASH Works.</summary>
    public SourceLoader DefaultLoader { get; set; } = SourceLoader.FFMS2;

    /// <summary>
    /// Whether FFMS2 is installed. Null means unknown (treated as available). When the script asks
    /// for a loader that is unavailable but the other one is available, the import ignores the
    /// unavailable references and uses the available loader. If neither is available the script's
    /// own first choice is kept.
    /// </summary>
    public bool? Ffms2Available { get; set; }

    /// <summary>Whether L-SMASH Works is installed. See <see cref="Ffms2Available"/>.</summary>
    public bool? LsmashAvailable { get; set; }

    /// <summary>
    /// Optional ffprobe-backed prober for reading real media dimensions, durations and frame rates.
    /// Ignored when <see cref="ProbeMedia"/> is supplied directly.
    /// </summary>
    public MediaProber? Prober { get; set; }

    /// <summary>Custom media metadata lookup (used by tests or callers that provide their own probing).</summary>
    public Func<string, MediaInfo?>? ProbeMedia { get; set; }

    /// <summary>
    /// Wrap multi-clip/composite scene functions (e.g. <c>clip1()</c>, <c>part1()</c>) as named groups.
    /// </summary>
    public bool CreateGroupsFromFunctions { get; set; } = true;
}

public sealed class AvsImportResult
{
    public required Project Project { get; init; }
    public required IReadOnlyList<AvsImportDiagnostic> Diagnostics { get; init; }
    public int ExpectedFrameCount { get; init; }

    public int WarningCount => Diagnostics.Count(d => d.Severity == AvsImportSeverity.Warning);

    public string Summary
    {
        get
        {
            int segments = 0, overlays = 0, texts = 0, audio = 0;
            foreach (var tl in Project.AllTimelines())
            {
                segments += tl.Main.Count;
                overlays += tl.Overlays.Count;
                texts += tl.Texts.Count;
                audio += tl.Audio.Count;
            }
            var parts = new List<string>
            {
                $"{Project.Media.Count} media",
                $"{segments} main clip{(segments == 1 ? "" : "s")}",
            };
            if (Project.Groups.Count > 0) parts.Add($"{Project.Groups.Count} group{(Project.Groups.Count == 1 ? "" : "s")}");
            if (overlays > 0) parts.Add($"{overlays} overlay{(overlays == 1 ? "" : "s")}");
            if (texts > 0) parts.Add($"{texts} text{(texts == 1 ? "" : "s")}");
            if (audio > 0) parts.Add($"{audio} audio clip{(audio == 1 ? "" : "s")}");
            return string.Join(", ", parts);
        }
    }
}

/// <summary>
/// Interprets an AviSynth script symbolically into a filter graph, recognizes common editing
/// idioms, and lowers the supported operations into an editable AvsSplice <see cref="Project"/>.
/// </summary>
public static class AvsImporter
{
    public static AvsImportResult ImportFile(string avsPath, AvsImportOptions? options = null)
    {
        string fullPath = Path.GetFullPath(avsPath);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException($"Script not found: {avsPath}", fullPath);
        string scriptText = File.ReadAllText(fullPath);
        string baseDir = Path.GetDirectoryName(fullPath) ?? Directory.GetCurrentDirectory();
        return ImportScript(scriptText, baseDir, options);
    }

    public static AvsImportResult ImportScript(string scriptText, string baseDirectory, AvsImportOptions? options = null)
    {
        options ??= new AvsImportOptions();
        Func<string, MediaInfo?> probe = options.ProbeMedia ?? CreateProber(options.Prober);

        var interpreter = new AvsInterpreter(baseDirectory, probe);
        ClipNode rawGraph = interpreter.Execute(scriptText);

        var normalizer = new AvsNormalizer();
        ClipNode normalized = normalizer.Normalize(rawGraph);

        var diagnostics = new List<AvsImportDiagnostic>(interpreter.Diagnostics);
        SourceLoader? loader = ResolveAvailableLoader(interpreter.DetectedLoader, options, diagnostics);
        var builder = new AvsProjectBuilder(options, diagnostics);
        Project project = builder.Build(normalized, loader);

        return new AvsImportResult
        {
            Project = project,
            Diagnostics = diagnostics,
            ExpectedFrameCount = rawGraph.Info.FrameCount,
        };
    }

    private static SourceLoader? ResolveAvailableLoader(
        SourceLoader? detected,
        AvsImportOptions options,
        List<AvsImportDiagnostic> diagnostics)
    {
        if (detected is not { } loader) return null;
        bool ffms2Available = options.Ffms2Available != false;
        bool lsmashAvailable = options.LsmashAvailable != false;
        bool available = loader == SourceLoader.LSMASHWorks ? lsmashAvailable : ffms2Available;
        SourceLoader fallback = loader == SourceLoader.LSMASHWorks ? SourceLoader.FFMS2 : SourceLoader.LSMASHWorks;
        bool fallbackAvailable = fallback == SourceLoader.LSMASHWorks ? lsmashAvailable : ffms2Available;
        if (available || !fallbackAvailable) return loader;

        diagnostics.Add(new AvsImportDiagnostic(
            AvsImportSeverity.Info,
            null,
            $"{LoaderName(loader)} not used because not available, using {LoaderName(fallback)} instead."));
        return fallback;
    }

    private static string LoaderName(SourceLoader loader) =>
        loader == SourceLoader.LSMASHWorks ? "L-SMASH Works" : "FFMS2";

    private static Func<string, MediaInfo?> CreateProber(MediaProber? prober)
    {
        if (prober == null) return _ => null;
        return path =>
        {
            if (!File.Exists(path)) return null;
            try { return prober.ProbeAsync(path).GetAwaiter().GetResult(); }
            catch { return null; }
        };
    }
}
