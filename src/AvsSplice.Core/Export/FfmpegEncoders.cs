using System.Diagnostics;

namespace AvsSplice.Core.Export;

/// <summary>Asks an ffmpeg build which encoders it includes (some builds omit libfdk_aac).
/// Cached per path + file size, so replacing/updating ffmpeg.exe re-checks.</summary>
public static class FfmpegEncoders
{
    private static readonly Dictionary<(string Ffmpeg, long Size, string Encoder), bool> Cache = [];

    /// <summary>True if <paramref name="ffmpeg"/> is a real file that lists <paramref name="encoder"/> in `-encoders`.</summary>
    public static bool Supports(string? ffmpeg, string encoder)
    {
        if (string.IsNullOrEmpty(ffmpeg) || !File.Exists(ffmpeg)) return false;
        long size;
        try { size = new FileInfo(ffmpeg).Length; }
        catch { return false; }
        lock (Cache)
            if (Cache.TryGetValue((ffmpeg, size, encoder), out bool known)) return known;

        bool supported = false;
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
                    supported = stdout.Result.Split('\n').Any(line =>
                    {
                        var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                        return parts.Length >= 2 && parts[1] == encoder;
                    });
            }
        }
        catch { /* treat as unsupported */ }

        lock (Cache)
        {
            // Drop stale entries for this path, then remember the current build.
            foreach (var key in Cache.Keys.Where(k => k.Ffmpeg == ffmpeg).ToList()) Cache.Remove(key);
            Cache[(ffmpeg, size, encoder)] = supported;
        }
        return supported;
    }
}
