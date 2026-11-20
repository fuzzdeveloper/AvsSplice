using System.Text.Json.Serialization;

namespace AvsEditor.Core.Model;

public enum MediaKind
{
    /// <summary>Video file (may or may not contain audio), loaded with FFMS2.</summary>
    Video,
    /// <summary>Audio-only file (audio tracks, M2).</summary>
    Audio,
    /// <summary>Still image, loaded with ImageSource.</summary>
    Image,
}

/// <summary>A file in the project's media bin.</summary>
public sealed class MediaItem
{
    public string Id { get; set; } = "";
    /// <summary>Absolute path in memory; stored relative to the project file when possible.</summary>
    public string Path { get; set; } = "";
    public MediaKind Kind { get; set; }
    /// <summary>Result of probing the file on import (refreshed if the file changes).</summary>
    public MediaInfo? Info { get; set; }

    [JsonIgnore]
    public string FileName => System.IO.Path.GetFileName(Path);
}

/// <summary>What ffprobe told us about a media file.</summary>
public sealed class MediaInfo
{
    public string Container { get; set; } = "";
    public double DurationSeconds { get; set; }

    public bool HasVideo { get; set; }
    public string? VideoCodec { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    /// <summary>Nominal frame rate (r_frame_rate / avg_frame_rate).</summary>
    public Rational Fps { get; set; }
    /// <summary>True when the stream looks variable-frame-rate (e.g. screen recordings in MKV).</summary>
    public bool IsVariableFrameRate { get; set; }
    /// <summary>ffmpeg pixel format, e.g. yuv420p, yuvj420p, yuv420p10le, rgba.</summary>
    public string? PixelFormat { get; set; }
    public int BitDepth { get; set; } = 8;
    /// <summary>Full-range ("PC levels", e.g. yuvj420p / FRAPS) rather than limited TV range.</summary>
    public bool IsFullRange { get; set; }
    public bool HasAlpha { get; set; }
    /// <summary>ffmpeg colour matrix name (bt709, bt470bg, smpte170m, …) if tagged.</summary>
    public string? ColorMatrix { get; set; }

    public bool HasAudio { get; set; }
    public string? AudioCodec { get; set; }
    public int AudioRate { get; set; }
    public int AudioChannels { get; set; }

    /// <summary>Length in frames at the given rate (approximate for VFR).</summary>
    public int FramesAt(Rational fps) => Math.Max(1, fps.FramesFor(DurationSeconds));

    public override string ToString()
    {
        var parts = new List<string>();
        if (HasVideo)
        {
            parts.Add($"{Width}x{Height}");
            if (PixelFormat != null) parts.Add(PixelFormat);
            if (Fps.IsValid) parts.Add(IsVariableFrameRate ? "VFR" : $"{Fps.Value:0.###} fps");
        }
        if (HasAudio) parts.Add($"{AudioRate} Hz {AudioChannels}ch");
        else if (HasVideo) parts.Add("no audio");
        if (DurationSeconds > 0) parts.Add(TimeSpan.FromSeconds(DurationSeconds).ToString(@"h\:mm\:ss\.ff"));
        return string.Join(", ", parts);
    }
}
