// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Globalization;

namespace AvsSplice.Core.Export;

public enum AudioEncoder
{
    /// <summary>ffmpeg's built-in AAC encoder at a fixed bitrate (no extra tool needed).</summary>
    FfmpegAac,
    /// <summary>ffmpeg's libfdk_aac encoder in VBR mode (only in ffmpeg builds that include it).</summary>
    FdkAac,
    /// <summary>qaac (Apple AAC) true VBR – what encode64.bat uses.</summary>
    Qaac,
    Opus,
    Vorbis,
    Mp3,
    Flac,
    Wav,
}

public enum VideoEncoder { X264, X265, Vp9, SvtAv1, AomAv1 }
public enum VideoContainer { Mp4, Mkv }
public enum ExportType { Video, AudioOnly, VideoOnly }

public sealed class ExportSettings
{
    public string OutputPath { get; set; } = "";
    public ExportType Type { get; set; } = ExportType.Video;
    public int Mp3BitrateKbps { get; set; } = 192;
    public int WavBits { get; set; } = 16;
    public VideoEncoder Video { get; set; } = VideoEncoder.X264;
    public VideoContainer Container { get; set; } = VideoContainer.Mp4;
    public string ExtraArguments { get; set; } = "";
    public int X265Crf { get; set; } = 30;
    public string X265Preset { get; set; } = "medium";
    public int Vp9Crf { get; set; } = 32;
    public int Vp9Speed { get; set; } = 4;
    public bool Vp9TwoPass { get; set; }
    public int SvtAv1Crf { get; set; } = 32;
    public int SvtAv1Preset { get; set; } = 8;
    public int AomAv1Crf { get; set; } = 32;
    public int AomAv1Speed { get; set; } = 6;
    public int OpusBitrateKbps { get; set; } = 128;
    public int VorbisQuality { get; set; } = 5;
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
/// Commands that render a script to MP4/MKV or standalone audio with selected encoders.
/// qaac extracts WAV then encodes AAC; video/custom arguments require a final mux.
/// VP9 optionally analyses video first.
/// </summary>
public static class ExportPlan
{
    public static IReadOnlyList<ExportStep> Build(ExportSettings s, string scriptPath, string tempDir, string ffmpeg, string? qaac)
    {
        var extra = FfmpegArguments.Parse(s.ExtraArguments);
        if (s.Type == ExportType.AudioOnly) return BuildAudioOnly(s, scriptPath, tempDir, ffmpeg, qaac, extra);
        var steps = new List<ExportStep>();
        string wav = Path.Combine(tempDir, "export-audio.wav");
        string m4a = Path.Combine(tempDir, "export-audio.m4a");
        string[] common = ["-hide_banner", "-nostdin", "-y"];

        // Force the demuxer: some recent ffmpeg builds do not auto-detect .avs reliably.
        var video = new List<string>(common);
        if (s.Type == ExportType.VideoOnly) video.Add("-an"); // Discard audio on input as well as output.
        video.AddRange(["-f", "avisynth", "-i", scriptPath]);
        if (s.Type == ExportType.VideoOnly)
        {
            video.AddRange(["-map", "0:v:0", "-an"]);
        }
        else if (s.Audio == AudioEncoder.Qaac)
        {
            if (qaac == null) throw new InvalidOperationException("qaac was not found – choose native or FDK AAC, or set the qaac path in Options.");
            steps.Add(new ExportStep("Extracting audio", ffmpeg,
                [.. common, "-vn", "-f", "avisynth", "-i", scriptPath, "-map", "0:a:0", "-vn", "-c:a", "pcm_f32le", "-rf64", "auto", "-progress", "pipe:1", wav], true));
            steps.Add(new ExportStep("Encoding audio (qaac)", qaac,
                ["-q2", "-V" + s.QaacTvbr.ToString(CultureInfo.InvariantCulture), wav, "-o", m4a], false));
            video.AddRange(["-i", m4a, "-map", "0:v:0", "-map", "1:a:0", "-c:a", "copy"]);
        }
        else
        {
            video.AddRange(["-map", "0:v:0", "-map", "0:a:0?"]);
            video.AddRange(AudioEncoding.Arguments(s));
        }

        var encoding = VideoEncoding.Arguments(s);
        bool twoPass = s.Video == VideoEncoder.Vp9 && s.Vp9TwoPass;
        if (twoPass)
        {
            // One unique prefix per run; never use ffmpeg's default log in the working directory.
            string passLog = Path.Combine(tempDir, "export-vp9-" + Guid.NewGuid().ToString("N"));
            steps.Add(new ExportStep("Analysing video (VP9 pass 1/2)", ffmpeg,
                [.. common, "-f", "avisynth", "-i", scriptPath, "-map", "0:v:0", "-c:v", "libvpx-vp9",
                    .. WithoutVp9Speed(encoding), "-an",
                    "-pass", "1", "-passlogfile", passLog, "-f", "null", "-progress", "pipe:1", "NUL"], true));
            video.AddRange(["-pass", "2", "-passlogfile", passLog]);
        }
        video.AddRange(["-c:v", VideoEncoding.Name(s.Video)]);
        video.AddRange(encoding);
        var container = VideoEncoding.EffectiveContainer(s);
        if (container == VideoContainer.Mp4) video.AddRange(["-movflags", "+faststart"]);
        video.AddRange(extra);
        video.AddRange(["-f", container == VideoContainer.Mp4 ? "mp4" : "matroska", "-progress", "pipe:1", s.OutputPath]);
        string description = twoPass ? "Encoding video (libvpx-vp9 pass 2/2)" : $"Encoding video ({VideoEncoding.Name(s.Video)})";
        steps.Add(new ExportStep(description, ffmpeg, video, true));
        return steps;
    }

    public static string Extension(ExportSettings s) => s.Type == ExportType.AudioOnly ? AudioEncoding.Extension(s.Audio) : VideoEncoding.Extension(s);

    private static IReadOnlyList<ExportStep> BuildAudioOnly(ExportSettings s, string scriptPath, string tempDir,
        string ffmpeg, string? qaac, IReadOnlyList<string> extra)
    {
        var steps = new List<ExportStep>();
        string[] common = ["-hide_banner", "-nostdin", "-y"];
        var args = new List<string>(common);
        if (s.Audio == AudioEncoder.Qaac)
        {
            if (qaac == null) throw new InvalidOperationException("qaac was not found – choose another audio encoder or set its path in Options.");
            string wav = Path.Combine(tempDir, "export-audio.wav");
            string m4a = extra.Count == 0 ? s.OutputPath : Path.Combine(tempDir, "export-audio.m4a");
            steps.Add(new ExportStep("Extracting audio", ffmpeg,
                [.. common, "-vn", "-f", "avisynth", "-i", scriptPath, "-map", "0:a:0", "-vn",
                    "-c:a", "pcm_f32le", "-rf64", "auto", "-progress", "pipe:1", wav], true));
            steps.Add(new ExportStep("Encoding audio (qaac)", qaac,
                ["-q2", "-V" + Number(s.QaacTvbr), wav, "-o", m4a], false));
            if (extra.Count == 0) return steps; // qaac already writes M4A; no unnecessary remux.
            args.AddRange(["-i", m4a, "-map", "0:a:0", "-vn", "-c:a", "copy"]);
        }
        else
        {
            // Also discard video on input, so the AviSynth demuxer need not request its frames.
            args.AddRange(["-vn", "-f", "avisynth", "-i", scriptPath, "-map", "0:a:0", "-vn"]);
            args.AddRange(AudioEncoding.Arguments(s));
        }
        if (AudioEncoding.Extension(s.Audio) == ".m4a") args.AddRange(["-movflags", "+faststart"]);
        if (s.Audio == AudioEncoder.Wav) args.AddRange(["-rf64", "auto"]);
        args.AddRange(extra);
        args.AddRange(["-f", AudioEncoding.Muxer(s.Audio), "-progress", "pipe:1", s.OutputPath]);
        steps.Add(new ExportStep(s.Audio == AudioEncoder.Qaac ? "Writing audio (M4A)" : $"Encoding audio ({AudioEncoding.Name(s)})", ffmpeg, args, true));
        return steps;
    }

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static IEnumerable<string> WithoutVp9Speed(IReadOnlyList<string> args)
    {
        // Above 4, libvpx's first pass can become single-threaded and slower. Use its default.
        // Drop generated speed for pass 1. Custom arguments are applied only on pass 2.
        for (int i = 0; i < args.Count; i++)
        {
            string key = args[i].Split(':', '=')[0];
            if (key is "-cpu-used" or "-speed") { if (!args[i].Contains('=')) i++; }
            else yield return args[i];
        }
    }

    /// <summary>Exact temp files created by <see cref="Build"/>, including this run's VP9 log.</summary>
    public static IEnumerable<string> TempFiles(string tempDir, IReadOnlyList<ExportStep>? steps = null)
    {
        yield return Path.Combine(tempDir, "export-audio.wav");
        yield return Path.Combine(tempDir, "export-audio.m4a");
        if (steps == null) yield break;
        foreach (string log in steps.SelectMany(step => step.Args.Select((arg, i) =>
            arg == "-passlogfile" && i + 1 < step.Args.Count ? step.Args[i + 1] + "-0.log" : null))
            .OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
            yield return log;
    }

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
        string.Join(" ", new[] { step.Exe }.Concat(step.Args).Select(QuoteArgument));

    private static string QuoteArgument(string arg)
    {
        if (arg.Length > 0 && !arg.Any(char.IsWhiteSpace) && !arg.Contains('"')) return arg;
        var result = new System.Text.StringBuilder("\"");
        int slashes = 0;
        foreach (char ch in arg)
        {
            if (ch == '\\') { slashes++; continue; }
            result.Append('\\', ch == '"' ? slashes * 2 + 1 : slashes);
            result.Append(ch);
            slashes = 0;
        }
        result.Append('\\', slashes * 2);
        return result.Append('"').ToString();
    }
}
