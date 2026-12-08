// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Globalization;

namespace AvsSplice.Core.Export;

/// <summary>Shared audio encoder options and standalone file formats.</summary>
public static class AudioEncoding
{
    public static string? Name(ExportSettings s) => s.Audio switch
    {
        AudioEncoder.FfmpegAac => "aac", AudioEncoder.FdkAac => "libfdk_aac", AudioEncoder.Qaac => null,
        AudioEncoder.Opus => "libopus", AudioEncoder.Vorbis => "libvorbis", AudioEncoder.Mp3 => "libmp3lame",
        AudioEncoder.Flac => "flac", AudioEncoder.Wav => s.WavBits switch
        { 16 => "pcm_s16le", 24 => "pcm_s24le", _ => throw new InvalidOperationException("PCM bit depth must be 16 or 24.") },
        _ => throw new InvalidOperationException("Unknown audio encoder."),
    };

    public static string Extension(AudioEncoder audio) => audio switch
    {
        AudioEncoder.FfmpegAac or AudioEncoder.FdkAac or AudioEncoder.Qaac => ".m4a",
        AudioEncoder.Opus => ".opus", AudioEncoder.Vorbis => ".ogg", AudioEncoder.Mp3 => ".mp3",
        AudioEncoder.Flac => ".flac", AudioEncoder.Wav => ".wav",
        _ => throw new InvalidOperationException("Unknown audio encoder."),
    };

    public static string Muxer(AudioEncoder audio) => audio switch
    {
        AudioEncoder.FfmpegAac or AudioEncoder.FdkAac or AudioEncoder.Qaac => "ipod",
        AudioEncoder.Opus or AudioEncoder.Vorbis => "ogg", AudioEncoder.Mp3 => "mp3",
        AudioEncoder.Flac => "flac", AudioEncoder.Wav => "wav",
        _ => throw new InvalidOperationException("Unknown audio encoder."),
    };

    public static IReadOnlyList<string> Arguments(ExportSettings s)
    {
        var args = new List<string> { "-c:a", Name(s) ?? "copy" };
        switch (s.Audio)
        {
            case AudioEncoder.FfmpegAac: args.AddRange(["-b:a", Number(s.AacBitrateKbps) + "k"]); break;
            case AudioEncoder.FdkAac: args.AddRange(["-vbr", Number(s.FdkVbr)]); break;
            case AudioEncoder.Opus: args.AddRange(["-b:a", Number(s.OpusBitrateKbps) + "k", "-ar", "48000"]); break;
            case AudioEncoder.Vorbis: args.AddRange(["-q:a", Number(s.VorbisQuality)]); break;
            case AudioEncoder.Mp3:
                if (!new[] { 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320 }.Contains(s.Mp3BitrateKbps))
                    throw new InvalidOperationException("MP3 bitrate must be a supported rate between 32 and 320 kbps.");
                args.AddRange(["-b:a", Number(s.Mp3BitrateKbps) + "k"]); break;
        }
        return args;
    }
    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
}
