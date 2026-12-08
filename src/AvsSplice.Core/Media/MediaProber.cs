// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using AvsSplice.Core.Model;

namespace AvsSplice.Core.Media;

public sealed class ProbeException(string message) : Exception(message);

/// <summary>Probes media files with ffprobe's JSON output.</summary>
public sealed partial class MediaProber(string ffprobePath)
{
    public string FfprobePath { get; } = ffprobePath;

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff", ".webp", ".tga",
    };

    public async Task<MediaInfo> ProbeAsync(string path, CancellationToken ct = default)
    {
        if (!File.Exists(path)) throw new ProbeException($"File not found: {path}");
        var psi = new ProcessStartInfo(FfprobePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in new[] { "-v", "error", "-print_format", "json", "-show_format", "-show_streams", path })
            psi.ArgumentList.Add(a);

        using var p = Process.Start(psi) ?? throw new ProbeException("Could not start ffprobe.");
        var stdout = p.StandardOutput.ReadToEndAsync(ct);
        var stderr = p.StandardError.ReadToEndAsync(ct);
        try
        {
            await p.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(); } catch { /* ignore */ }
            throw;
        }
        string json = await stdout;
        if (p.ExitCode != 0 || string.IsNullOrWhiteSpace(json))
            throw new ProbeException($"ffprobe could not read {Path.GetFileName(path)}: {(await stderr).Trim()}");
        return Parse(json, path);
    }

    public static MediaKind GuessKind(string path, MediaInfo info)
    {
        if (ImageExtensions.Contains(Path.GetExtension(path)) && !IsAnimated(info)) return MediaKind.Image;
        if (!info.HasVideo && info.HasAudio) return MediaKind.Audio;
        return MediaKind.Video;
    }

    private static bool IsAnimated(MediaInfo info) => info.DurationSeconds > 0.2;

    /// <summary>Parses ffprobe JSON (public for tests).</summary>
    public static MediaInfo Parse(string json, string path = "")
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var info = new MediaInfo();

        if (root.TryGetProperty("format", out var format))
        {
            info.Container = Str(format, "format_name") ?? "";
            info.DurationSeconds = Dbl(format, "duration") ?? 0;
        }

        if (!root.TryGetProperty("streams", out var streams)) return info;

        foreach (var s in streams.EnumerateArray())
        {
            string? type = Str(s, "codec_type");
            if (type == "video" && !info.HasVideo && !IsAttachedPicture(s))
            {
                info.HasVideo = true;
                info.VideoCodec = Str(s, "codec_name");
                info.Width = Int(s, "width") ?? 0;
                info.Height = Int(s, "height") ?? 0;
                info.PixelFormat = Str(s, "pix_fmt");
                info.BitDepth = BitDepthOf(info.PixelFormat);
                info.HasAlpha = HasAlphaChannel(info.PixelFormat);
                info.ColorMatrix = Str(s, "color_space");
                info.IsFullRange = Str(s, "color_range") == "pc" || (info.PixelFormat?.StartsWith("yuvj") ?? false);

                Rational.TryParse(Str(s, "r_frame_rate"), out var rRate);
                Rational.TryParse(Str(s, "avg_frame_rate"), out var avgRate);
                // MKV screen recordings report r_frame_rate=1000/1 (timebase) with no average.
                info.IsVariableFrameRate = !avgRate.IsValid || (rRate.IsValid && Math.Abs(rRate.Value - avgRate.Value) > 0.01);
                info.Fps = avgRate.IsValid ? avgRate : rRate;
                if (info.Fps.IsValid && info.Fps.Value > 240) info.Fps = default; // timebase, not a rate

                if (info.DurationSeconds <= 0) info.DurationSeconds = Dbl(s, "duration") ?? 0;
            }
            else if (type == "audio" && !info.HasAudio)
            {
                info.HasAudio = true;
                info.AudioCodec = Str(s, "codec_name");
                info.AudioRate = Int(s, "sample_rate") ?? 0;
                info.AudioChannels = Int(s, "channels") ?? 0;
                if (info.DurationSeconds <= 0) info.DurationSeconds = Dbl(s, "duration") ?? 0;
            }
        }

        // Still images report a nominal 25 fps and no duration.
        if (ImageExtensions.Contains(Path.GetExtension(path)) && info.DurationSeconds <= 0.2)
        {
            info.IsVariableFrameRate = false;
            info.Fps = default;
            info.DurationSeconds = 0;
        }
        return info;
    }

    private static bool IsAttachedPicture(JsonElement s) =>
        s.TryGetProperty("disposition", out var d) && d.TryGetProperty("attached_pic", out var a) &&
        a.ValueKind == JsonValueKind.Number && a.GetInt32() == 1;

    internal static int BitDepthOf(string? pixFmt)
    {
        if (pixFmt == null) return 8;
        var m = BitDepthRegex().Match(pixFmt);
        if (m.Success) return int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        return pixFmt.StartsWith("rgb48") || pixFmt.StartsWith("rgba64") || pixFmt.StartsWith("bgr48") ? 16 : 8;
    }

    internal static bool HasAlphaChannel(string? pixFmt) =>
        pixFmt != null && (pixFmt.StartsWith("yuva") || pixFmt.StartsWith("rgba") || pixFmt.StartsWith("bgra") ||
                           pixFmt.StartsWith("argb") || pixFmt.StartsWith("abgr") || pixFmt.StartsWith("gbrap") ||
                           pixFmt.StartsWith("ya") || pixFmt == "pal8");

    /// <summary>yuv420p10le → 10, gbrp12le → 12, gray16le → 16, rgb48le → 16.</summary>
    [GeneratedRegex(@"(?:p|gray|f)(9|10|12|14|16|32)(?:le|be)$")]
    private static partial Regex BitDepthRegex();

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int? Int(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number) return v.GetInt32();
        return int.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int i) ? i : null;
    }

    private static double? Dbl(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number) return v.GetDouble();
        return double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : null;
    }
}
