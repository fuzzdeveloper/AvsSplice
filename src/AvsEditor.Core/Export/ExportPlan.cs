using System.Globalization;

namespace AvsEditor.Core.Export;

public enum AudioEncoder
{
    /// <summary>ffmpeg's built-in AAC encoder at a fixed bitrate (no extra tool needed).</summary>
    FfmpegAac,
    /// <summary>ffmpeg's libfdk_aac encoder in VBR mode (only in ffmpeg builds that include it).</summary>
    FdkAac,
    /// <summary>qaac (Apple AAC) true VBR – what encode64.bat uses.</summary>
    Qaac,
}

public sealed class ExportSettings
{
    public string OutputPath { get; set; } = "";
    public int Crf { get; set; } = 25;
    public string Preset { get; set; } = "medium";
    /// <summary>x264 tune, or empty for none.</summary>
    public string Tune { get; set; } = "";
    public AudioEncoder Audio { get; set; } = AudioEncoder.Qaac;
    /// <summary>libfdk_aac VBR mode, 1–5. 4 ≈ 128 kbps stereo (close to qaac -V63).</summary>
    public int FdkVbr { get; set; } = 4;
    /// <summary>qaac true-VBR quality (-V), 0–127. 63 ≈ 128–160 kbps stereo.</summary>
    public int QaacTvbr { get; set; } = 63;
    public int AacBitrateKbps { get; set; } = 192;

    public static readonly string[] Presets = ["ultrafast", "superfast", "veryfast", "faster", "fast", "medium", "slow", "slower", "veryslow", "placebo"];
    public static readonly string[] Tunes = ["", "film", "animation", "grain", "stillimage", "fastdecode", "zerolatency"];

    public ExportSettings Clone() => (ExportSettings)MemberwiseClone();
}

/// <summary>One external process run.</summary>
public sealed record ExportStep(string Description, string Exe, IReadOnlyList<string> Args, bool ReportsProgress);

/// <summary>
/// The commands that render a script to MP4, mirroring encode64.bat:
/// 1. ffmpeg: script audio → WAV, 2. qaac: WAV → AAC, 3. ffmpeg: script video → x264 + mux AAC.
/// Native and FDK AAC encode audio in the single ffmpeg video pass instead.
/// </summary>
public static class ExportPlan
{
    public static IReadOnlyList<ExportStep> Build(ExportSettings s, string scriptPath, string tempDir, string ffmpeg, string? qaac)
    {
        var steps = new List<ExportStep>();
        string wav = Path.Combine(tempDir, "export-audio.wav");
        string m4a = Path.Combine(tempDir, "export-audio.m4a");
        string[] common = ["-hide_banner", "-nostdin", "-y"];

        // Force the demuxer: some recent ffmpeg builds do not auto-detect .avs reliably.
        var video = new List<string>(common) { "-f", "avisynth", "-i", scriptPath };
        if (s.Audio == AudioEncoder.Qaac)
        {
            if (qaac == null) throw new InvalidOperationException("qaac was not found – choose native or FDK AAC, or set the qaac path in Options.");
            steps.Add(new ExportStep("Extracting audio", ffmpeg,
                [.. common, "-f", "avisynth", "-i", scriptPath, "-vn", "-c:a", "pcm_f32le", "-rf64", "auto", "-progress", "pipe:1", wav], true));
            steps.Add(new ExportStep("Encoding audio (qaac)", qaac,
                ["-q2", "-V" + s.QaacTvbr.ToString(CultureInfo.InvariantCulture), wav, "-o", m4a], false));
            video.AddRange(["-i", m4a, "-map", "0:v:0", "-map", "1:a:0", "-c:a", "copy"]);
        }
        else if (s.Audio == AudioEncoder.FdkAac)
        {
            video.AddRange(["-map", "0:v:0", "-map", "0:a:0?", "-c:a", "libfdk_aac", "-vbr", s.FdkVbr.ToString(CultureInfo.InvariantCulture)]);
        }
        else
        {
            video.AddRange(["-map", "0:v:0", "-map", "0:a:0?", "-c:a", "aac", "-b:a", s.AacBitrateKbps.ToString(CultureInfo.InvariantCulture) + "k"]);
        }

        video.AddRange(["-c:v", "libx264", "-preset", s.Preset]);
        if (!string.IsNullOrEmpty(s.Tune)) video.AddRange(["-tune", s.Tune]);
        video.AddRange(["-crf", s.Crf.ToString(CultureInfo.InvariantCulture), "-movflags", "+faststart", "-progress", "pipe:1", s.OutputPath]);
        steps.Add(new ExportStep("Encoding video (x264)", ffmpeg, video, true));
        return steps;
    }

    /// <summary>Temp files created by <see cref="Build"/>, for cleanup.</summary>
    public static IEnumerable<string> TempFiles(string tempDir) =>
        [Path.Combine(tempDir, "export-audio.wav"), Path.Combine(tempDir, "export-audio.m4a")];

    /// <summary>Parses a line of ffmpeg "-progress" output; returns seconds processed if it's an out_time line.</summary>
    public static double? ParseProgressSeconds(string line)
    {
        // out_time_us is in microseconds (out_time_ms is too, despite its name, in older builds).
        foreach (var key in new[] { "out_time_us=", "out_time_ms=" })
        {
            if (line.StartsWith(key, StringComparison.Ordinal) &&
                long.TryParse(line.AsSpan(key.Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out long us) && us >= 0)
                return us / 1_000_000.0;
        }
        return null;
    }

    /// <summary>Quotes arguments for display (a copy-pasteable command line).</summary>
    public static string ToCommandLine(ExportStep step) =>
        string.Join(" ", new[] { step.Exe }.Concat(step.Args).Select(a => a.Length == 0 || a.Any(char.IsWhiteSpace) || a.Contains('"') ? "\"" + a.Replace("\"", "\\\"") + "\"" : a));
}
