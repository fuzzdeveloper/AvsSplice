// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Diagnostics;
using System.IO;
using System.Text;

namespace AvsSplice.FrameServer;

/// <summary>
/// Opt-in phase timings for the preview pipeline, written to
/// <c>%APPDATA%/AvsSplice/profile.log</c> (app) and <c>profile-host.log</c> (host).
/// Set <c>AVSSPLICE_PROFILE=1</c> before starting the app; the host process inherits it.
/// Disabled by default, in which case every call here is a no-op.
/// </summary>
public static class Profile
{
    private static readonly object Lock = new();

    /// <summary>True when the environment variable asks for timings.</summary>
    public static readonly bool Enabled = IsEnabled();

    /// <summary>Set once per process: <c>"app"</c> (default) or <c>"host"</c>.</summary>
    public static string Role { get; set; } = "app";

    private static string Folder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AvsSplice");

    /// <summary>This process's log file; separate per role so two processes never interleave.</summary>
    public static string LogPath => Path.Combine(Folder, Role == "host" ? "profile-host.log" : "profile.log");

    private static bool IsEnabled()
    {
        string v = Environment.GetEnvironmentVariable("AVSSPLICE_PROFILE")?.Trim() ?? "";
        return v.Length > 0 && v != "0";
    }

    /// <summary>
    /// Writes the run header. The app truncates its log so one run is self-contained; the host
    /// appends, because it can be restarted inside a session.
    /// </summary>
    public static void StartRun(bool truncate)
    {
        if (!Enabled) return;
        try
        {
            Directory.CreateDirectory(Folder);
            string header = $"# AvsSplice profile | {Role} pid={Environment.ProcessId} started {DateTime.Now:yyyy-MM-dd HH:mm:ss}"
                + Environment.NewLine;
            lock (Lock)
            {
                if (truncate) File.WriteAllText(LogPath, header);
                else File.AppendAllText(LogPath, header);
            }
        }
        catch { /* profiling must never affect the app */ }
    }

    /// <summary>Starts a stopwatch, or returns null when profiling is off.</summary>
    public static Stopwatch? Start() => Enabled ? Stopwatch.StartNew() : null;

    /// <summary>Elapsed milliseconds so far, or 0 when profiling is off.</summary>
    public static long Mark(Stopwatch? watch) => watch?.ElapsedMilliseconds ?? 0;

    /// <summary>
    /// Appends one line: <c>HH:mm:ss.fff role pid=N text key=value ms ...</c>. Values are
    /// milliseconds, so pass counts in <paramref name="text"/> instead.
    /// </summary>
    public static void Write(string text, params (string Key, long Value)[] values)
    {
        if (!Enabled) return;
        try
        {
            var sb = new StringBuilder(96);
            sb.Append(DateTime.Now.ToString("HH:mm:ss.fff")).Append(' ').Append(Role)
                .Append(" pid=").Append(Environment.ProcessId).Append(' ').Append(text);
            foreach (var (key, value) in values)
                sb.Append(' ').Append(key).Append('=').Append(value).Append("ms");
            sb.AppendLine();
            lock (Lock) File.AppendAllText(LogPath, sb.ToString());
        }
        catch { /* profiling must never affect the app */ }
    }
}
