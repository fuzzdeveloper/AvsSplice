// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Diagnostics;

namespace AvsSplice.Core.Export;

/// <summary>Queries the whole encoder list once per executable path/size/write time.</summary>
public static class FfmpegEncoders
{
    private static readonly Dictionary<string, (long Size, DateTime WriteTime, HashSet<string> Encoders)> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>True if <paramref name="ffmpeg"/> is a real file that lists <paramref name="encoder"/> in `-encoders`.</summary>
    public static bool Supports(string? ffmpeg, string encoder)
    {
        if (string.IsNullOrEmpty(ffmpeg) || !File.Exists(ffmpeg)) return false;
        long size;
        DateTime writeTime;
        try { var file = new FileInfo(ffmpeg); size = file.Length; writeTime = file.LastWriteTimeUtc; }
        catch { return false; }
        lock (Cache)
            if (Cache.TryGetValue(ffmpeg, out var known) && known.Size == size && known.WriteTime == writeTime)
                return known.Encoders.Contains(encoder);

        HashSet<string> encoders = new(StringComparer.Ordinal);
        try
        {
            var psi = new ProcessStartInfo(ffmpeg, ["-hide_banner", "-nostdin", "-encoders"])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var p = Process.Start(psi);
            if (p != null)
            {
                var stdout = p.StandardOutput.ReadToEndAsync();
                var stderr = p.StandardError.ReadToEndAsync();
                bool exited = p.WaitForExit(10000);
                if (!exited) try { p.Kill(); } catch { /* ignore */ }
                stdout.Wait(1000);
                stderr.Wait(1000);
                if (exited && p.ExitCode == 0)
                    encoders = Parse(stdout.Result);
            }
        }
        catch { /* treat as unsupported */ }

        lock (Cache)
        {
            Cache[ffmpeg] = (size, writeTime, encoders);
        }
        return encoders.Contains(encoder);
    }

    public static HashSet<string> Parse(string output) => output.Split('\n')
        .Select(line => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        .Where(parts => parts.Length >= 2 && parts[0].Length == 6 && "VAS".Contains(parts[0][0]) && parts[1] != "=")
        .Select(parts => parts[1]).ToHashSet(StringComparer.Ordinal);
}
