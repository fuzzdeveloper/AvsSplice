using System.IO;

namespace AvsSplice.App;

/// <summary>Locates external tools: explicit setting first, then PATH (and next to the app).</summary>
internal static class Tools
{
    public static AppSettings Settings { get; set; } = new();

    public static string? Ffprobe => Resolve(Settings.FfprobePath, "ffprobe.exe");
    public static string? Ffmpeg => Resolve(Settings.FfmpegPath, "ffmpeg.exe");
    public static string? Qaac => Resolve(Settings.QaacPath, "qaac64.exe") ?? Resolve("", "qaac.exe");

    /// <summary>ffms2.dll: setting, then PATH dirs and their ffms\x64 subfolder. Null = rely on plugin autoload.</summary>
    public static string? Ffms2
    {
        get
        {
            if (File.Exists(Settings.Ffms2Path)) return Settings.Ffms2Path;
            foreach (var dir in SearchDirs())
            {
                foreach (var candidate in new[] { "ffms2.dll", @"ffms\x64\ffms2.dll", @"ffms2\x64\ffms2.dll" })
                {
                    string p = Path.Combine(dir, candidate);
                    if (File.Exists(p)) return p;
                }
            }
            return null;
        }
    }

    private static string? Resolve(string configured, string exe)
    {
        if (!string.IsNullOrWhiteSpace(configured)) return File.Exists(configured) ? configured : null;
        foreach (var dir in SearchDirs())
        {
            string p = Path.Combine(dir, exe);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    private static IEnumerable<string> SearchDirs()
    {
        yield return AppContext.BaseDirectory;
        foreach (var d in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            string t = d.Trim().Trim('"');
            if (t.Length > 0 && Directory.Exists(t)) yield return t;
        }
    }
}
