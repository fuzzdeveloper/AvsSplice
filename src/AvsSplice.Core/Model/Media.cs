using System.Text.Json.Serialization;

namespace AvsSplice.Core.Model;

public enum MediaKind
{
    /// <summary>Video file or AviSynth clip (may or may not contain audio).</summary>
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

    /// <summary>File size when <see cref="Info"/> was last read; null for older projects.</summary>
    public long? FileSize { get; set; }
    /// <summary>File last-write time (UTC) when <see cref="Info"/> was last read; null for older projects.</summary>
    public DateTime? FileWriteTimeUtc { get; set; }

    /// <summary>True when the file was stamped at the time it was probed.</summary>
    [JsonIgnore]
    public bool HasFileStamp => FileSize != null && FileWriteTimeUtc != null;

    /// <summary>
    /// Records the file's current size and write time. Returns false when the file is missing,
    /// which also clears the stamp so the next check tries again.
    /// </summary>
    public bool CaptureFileStamp(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists) { FileSize = null; FileWriteTimeUtc = null; return false; }
            FileSize = fi.Length;
            FileWriteTimeUtc = fi.LastWriteTimeUtc;
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// True when the file exists and still has the size and write time recorded by
    /// <see cref="CaptureFileStamp"/>. Missing stamps deliberately count as a change so files
    /// imported by older versions are probed once.
    /// </summary>
    public bool FileStampMatches(string path)
    {
        if (FileSize is not long size || FileWriteTimeUtc is not DateTime written) return false;
        try
        {
            var fi = new FileInfo(path);
            return fi.Exists && fi.Length == size && fi.LastWriteTimeUtc == written;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Exact frame count of the normalized source, measured by opening it in AviSynth
    /// (the selected decoder knows the real count; ffprobe durations are only estimates).
    /// Only valid for <see cref="FrameCountFps"/>.
    /// </summary>
    public int? FrameCount { get; set; }
    public Rational? FrameCountFps { get; set; }

    /// <summary>
    /// Id of another media item whose audio replaces this video's own audio (e.g. a cleaned-up
    /// or pre-processed export of the same recording). Assumed to start at the same time.
    /// </summary>
    public string? AudioReplacementId { get; set; }

    /// <summary>True when the item can provide audio for an audio track.</summary>
    [JsonIgnore]
    public bool CanProvideAudio => Kind == MediaKind.Audio || (Kind == MediaKind.Video && Info?.HasAudio != false);

    public static bool IsScriptPath(string path) =>
        string.Equals(System.IO.Path.GetExtension(path), ".avs", StringComparison.OrdinalIgnoreCase);

    [JsonIgnore]
    public bool IsScript => Kind == MediaKind.Video && IsScriptPath(Path);

    [JsonIgnore]
    public string FileName => System.IO.Path.GetFileName(Path);

    /// <summary>Length in project frames: exact if measured at this rate, otherwise estimated. Null for images.</summary>
    public int? FramesAt(Rational fps)
    {
        if (Kind == MediaKind.Image) return null;
        if (FrameCount is int n && FrameCountFps == fps) return n;
        return Info?.FramesAt(fps);
    }

    /// <summary>True when <see cref="FramesAt"/> is an exact measurement.</summary>
    public bool IsMeasured(Rational fps) => Kind == MediaKind.Image || (FrameCount != null && FrameCountFps == fps);
}

/// <summary>What ffprobe or AviSynth told us about a media file.</summary>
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

    /// <summary>True when every probed detail matches (used to decide whether a reload changed anything).</summary>
    public bool SameAs(MediaInfo? other) =>
        other != null &&
        Container == other.Container &&
        DurationSeconds.Equals(other.DurationSeconds) &&
        HasVideo == other.HasVideo &&
        VideoCodec == other.VideoCodec &&
        Width == other.Width &&
        Height == other.Height &&
        Fps == other.Fps &&
        IsVariableFrameRate == other.IsVariableFrameRate &&
        PixelFormat == other.PixelFormat &&
        BitDepth == other.BitDepth &&
        IsFullRange == other.IsFullRange &&
        HasAlpha == other.HasAlpha &&
        ColorMatrix == other.ColorMatrix &&
        HasAudio == other.HasAudio &&
        AudioCodec == other.AudioCodec &&
        AudioRate == other.AudioRate &&
        AudioChannels == other.AudioChannels;

    public override string ToString()
    {
        var parts = new List<string>();
        if (HasVideo)
        {
            parts.Add($"{Width}x{Height}");
            if (PixelFormat != null) parts.Add(PixelFormat);
            if (IsVariableFrameRate) parts.Add("VFR");
            else if (Fps.IsValid) parts.Add($"{Fps.Value:0.###} fps");
        }
        if (HasAudio) parts.Add($"{AudioRate} Hz {AudioChannels}ch");
        else if (HasVideo) parts.Add("no audio");
        if (DurationSeconds > 0) parts.Add(TimeSpan.FromSeconds(DurationSeconds).ToString(@"h\:mm\:ss\.ff"));
        return string.Join(", ", parts);
    }
}
