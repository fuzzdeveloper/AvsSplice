// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Globalization;

namespace AvsSplice.Core.Export;

/// <summary>Encoder-specific controls and command options. Each encoder keeps its own quality/speed.</summary>
public static class VideoEncoding
{
    public static string Name(VideoEncoder encoder) => encoder switch
    {
        VideoEncoder.X264 => "libx264",
        VideoEncoder.X265 => "libx265",
        VideoEncoder.Vp9 => "libvpx-vp9",
        VideoEncoder.SvtAv1 => "libsvtav1",
        VideoEncoder.AomAv1 => "libaom-av1",
        _ => throw new InvalidOperationException("Unknown video encoder."),
    };

    public static int MaxCrf(VideoEncoder encoder) => encoder is VideoEncoder.X264 or VideoEncoder.X265 ? 51 : 63;
    public static int Quality(ExportSettings s) => s.Video switch
    {
        VideoEncoder.X264 => s.Crf, VideoEncoder.X265 => s.X265Crf,
        VideoEncoder.Vp9 => s.Vp9Crf, VideoEncoder.SvtAv1 => s.SvtAv1Crf, _ => s.AomAv1Crf,
    };
    public static string Speed(ExportSettings s) => s.Video switch
    {
        VideoEncoder.X264 => s.Preset, VideoEncoder.X265 => s.X265Preset,
        VideoEncoder.Vp9 => Number(s.Vp9Speed), VideoEncoder.SvtAv1 => Number(s.SvtAv1Preset), _ => Number(s.AomAv1Speed),
    };
    public static string[] Speeds(VideoEncoder encoder) => encoder is VideoEncoder.X264 or VideoEncoder.X265
        ? ExportSettings.Presets : Enumerable.Range(0, encoder == VideoEncoder.SvtAv1 ? 14 : 9).Select(Number).ToArray();

    public static void SetControls(ExportSettings s, int quality, string speed)
    {
        switch (s.Video)
        {
            case VideoEncoder.X264: s.Crf = quality; s.Preset = speed; break;
            case VideoEncoder.X265: s.X265Crf = quality; s.X265Preset = speed; break;
            case VideoEncoder.Vp9: s.Vp9Crf = quality; s.Vp9Speed = int.Parse(speed, CultureInfo.InvariantCulture); break;
            case VideoEncoder.SvtAv1: s.SvtAv1Crf = quality; s.SvtAv1Preset = int.Parse(speed, CultureInfo.InvariantCulture); break;
            case VideoEncoder.AomAv1: s.AomAv1Crf = quality; s.AomAv1Speed = int.Parse(speed, CultureInfo.InvariantCulture); break;
        }
    }

    public static bool RequiresMkv(VideoEncoder video, AudioEncoder? audio) => video == VideoEncoder.Vp9 || audio is AudioEncoder.Vorbis or AudioEncoder.Flac or AudioEncoder.Wav;
    public static VideoContainer EffectiveContainer(ExportSettings s) => RequiresMkv(s.Video, s.Type == ExportType.VideoOnly ? null : s.Audio) ? VideoContainer.Mkv : s.Container;
    public static string Extension(ExportSettings s) => EffectiveContainer(s) == VideoContainer.Mkv ? ".mkv" : ".mp4";

    public static IReadOnlyList<string> Arguments(ExportSettings s)
    {
        int crf = Quality(s);
        if (crf < 0 || crf > MaxCrf(s.Video) || !Speeds(s.Video).Contains(Speed(s)))
            throw new InvalidOperationException("Invalid video quality or preset/speed.");
        var args = new List<string>();
        if (s.Video is VideoEncoder.X264 or VideoEncoder.X265)
            args.AddRange(["-preset", Speed(s)]);
        else if (s.Video == VideoEncoder.SvtAv1)
            args.AddRange(["-preset", Speed(s), "-pix_fmt", "yuv420p"]);
        else
            args.AddRange(["-cpu-used", Speed(s), "-b:v", "0"]);
        if (s.Video == VideoEncoder.Vp9) args.AddRange(["-deadline", "good", "-row-mt", "1"]);
        if (s.Video == VideoEncoder.AomAv1) args.AddRange(["-row-mt", "1"]);
        if (s.Video == VideoEncoder.X264 && !string.IsNullOrEmpty(s.Tune))
        {
            if (!ExportSettings.Tunes.Contains(s.Tune)) throw new InvalidOperationException("Invalid x264 tune.");
            args.AddRange(["-tune", s.Tune]);
        }
        args.AddRange(["-crf", Number(crf)]);
        return args;
    }

    private static string Number(int n) => n.ToString(CultureInfo.InvariantCulture);
}
