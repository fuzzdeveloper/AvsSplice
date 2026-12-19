// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Text.Json;
using AvsSplice.Automation.Contracts;
using AvsSplice.Core.Export;

namespace AvsSplice.App.Automation;

/// <summary>Strict export-settings input parsing and option/availability metadata for automation.</summary>
internal static class AutomationExport
{
    private static readonly string[] SettingsFields =
    [
        "outputPath", "type", "mp3BitrateKbps", "wavBits", "video", "container", "extraArguments",
        "x265Crf", "x265Preset", "vp9Crf", "vp9Speed", "vp9TwoPass", "svtAv1Crf", "svtAv1Preset",
        "aomAv1Crf", "aomAv1Speed", "opusBitrateKbps", "vorbisQuality", "crf", "preset", "tune",
        "audio", "fdkVbr", "qaacTvbr", "aacBitrateKbps",
    ];

    private static readonly int[] Mp3Bitrates = [32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320];

    public static ExportSettingsDto ToDto(ExportSettings s) => new()
    {
        OutputPath = s.OutputPath,
        Type = AutomationJson.EnumName(s.Type),
        Mp3BitrateKbps = s.Mp3BitrateKbps,
        WavBits = s.WavBits,
        Video = AutomationJson.EnumName(s.Video),
        Container = AutomationJson.EnumName(s.Container),
        ExtraArguments = s.ExtraArguments,
        X265Crf = s.X265Crf,
        X265Preset = s.X265Preset,
        Vp9Crf = s.Vp9Crf,
        Vp9Speed = s.Vp9Speed,
        Vp9TwoPass = s.Vp9TwoPass,
        SvtAv1Crf = s.SvtAv1Crf,
        SvtAv1Preset = s.SvtAv1Preset,
        AomAv1Crf = s.AomAv1Crf,
        AomAv1Speed = s.AomAv1Speed,
        OpusBitrateKbps = s.OpusBitrateKbps,
        VorbisQuality = s.VorbisQuality,
        Crf = s.Crf,
        Preset = s.Preset,
        Tune = s.Tune,
        Audio = AutomationJson.EnumName(s.Audio),
        FdkVbr = s.FdkVbr,
        QaacTvbr = s.QaacTvbr,
        AacBitrateKbps = s.AacBitrateKbps,
    };

    public static ExportSettings ApplySettingsPatch(ExportSettings target, JsonElement patch)
    {
        if (patch.ValueKind != JsonValueKind.Object)
            throw new OperationException("settings must be an object.");
        AutomationJson.RejectUnknown(patch, SettingsFields);

        if (TryValue(patch, "outputPath", out var v)) target.OutputPath = ReadString(v, "outputPath");
        if (TryValue(patch, "type", out v)) target.Type = ReadEnum<ExportType>(v, "type");
        if (TryValue(patch, "mp3BitrateKbps", out v)) target.Mp3BitrateKbps = ReadInt(v, "mp3BitrateKbps");
        if (TryValue(patch, "wavBits", out v)) target.WavBits = ReadInt(v, "wavBits");
        if (TryValue(patch, "video", out v)) target.Video = ReadEnum<VideoEncoder>(v, "video");
        if (TryValue(patch, "container", out v)) target.Container = ReadEnum<VideoContainer>(v, "container");
        if (TryValue(patch, "extraArguments", out v)) target.ExtraArguments = ReadString(v, "extraArguments");
        if (TryValue(patch, "x265Crf", out v)) target.X265Crf = ReadInt(v, "x265Crf");
        if (TryValue(patch, "x265Preset", out v)) target.X265Preset = ReadString(v, "x265Preset");
        if (TryValue(patch, "vp9Crf", out v)) target.Vp9Crf = ReadInt(v, "vp9Crf");
        if (TryValue(patch, "vp9Speed", out v)) target.Vp9Speed = ReadInt(v, "vp9Speed");
        if (TryValue(patch, "vp9TwoPass", out v)) target.Vp9TwoPass = ReadBool(v, "vp9TwoPass");
        if (TryValue(patch, "svtAv1Crf", out v)) target.SvtAv1Crf = ReadInt(v, "svtAv1Crf");
        if (TryValue(patch, "svtAv1Preset", out v)) target.SvtAv1Preset = ReadInt(v, "svtAv1Preset");
        if (TryValue(patch, "aomAv1Crf", out v)) target.AomAv1Crf = ReadInt(v, "aomAv1Crf");
        if (TryValue(patch, "aomAv1Speed", out v)) target.AomAv1Speed = ReadInt(v, "aomAv1Speed");
        if (TryValue(patch, "opusBitrateKbps", out v)) target.OpusBitrateKbps = ReadInt(v, "opusBitrateKbps");
        if (TryValue(patch, "vorbisQuality", out v)) target.VorbisQuality = ReadInt(v, "vorbisQuality");
        if (TryValue(patch, "crf", out v)) target.Crf = ReadInt(v, "crf");
        if (TryValue(patch, "preset", out v)) target.Preset = ReadString(v, "preset");
        if (TryValue(patch, "tune", out v)) target.Tune = ReadString(v, "tune");
        if (TryValue(patch, "audio", out v)) target.Audio = ReadEnum<AudioEncoder>(v, "audio");
        if (TryValue(patch, "fdkVbr", out v)) target.FdkVbr = ReadInt(v, "fdkVbr");
        if (TryValue(patch, "qaacTvbr", out v)) target.QaacTvbr = ReadInt(v, "qaacTvbr");
        if (TryValue(patch, "aacBitrateKbps", out v)) target.AacBitrateKbps = ReadInt(v, "aacBitrateKbps");
        Validate(target);
        return target;
    }

    internal static void ValidateSettings(ExportSettings s) => Validate(s);

    private static void Validate(ExportSettings s)
    {
        RequireRange(s.Crf, 0, 51, "crf");
        if (!ExportSettings.Presets.Contains(s.Preset))
            throw new OperationException($"preset must be one of: {string.Join(", ", ExportSettings.Presets)}.");
        if (!ExportSettings.Tunes.Contains(s.Tune))
            throw new OperationException($"tune must be one of: {string.Join(", ", ExportSettings.Tunes.Select(t => t.Length == 0 ? "\"\"" : t))}.");
        RequireRange(s.X265Crf, 0, 51, "x265Crf");
        if (!ExportSettings.Presets.Contains(s.X265Preset))
            throw new OperationException($"x265Preset must be one of: {string.Join(", ", ExportSettings.Presets)}.");
        RequireRange(s.Vp9Crf, 0, 63, "vp9Crf");
        RequireRange(s.Vp9Speed, 0, 8, "vp9Speed");
        RequireRange(s.SvtAv1Crf, 0, 63, "svtAv1Crf");
        RequireRange(s.SvtAv1Preset, 0, 13, "svtAv1Preset");
        RequireRange(s.AomAv1Crf, 0, 63, "aomAv1Crf");
        RequireRange(s.AomAv1Speed, 0, 8, "aomAv1Speed");
        RequireRange(s.AacBitrateKbps, 32, 512, "aacBitrateKbps");
        RequireRange(s.FdkVbr, 1, 5, "fdkVbr");
        RequireRange(s.QaacTvbr, 0, 127, "qaacTvbr");
        RequireRange(s.OpusBitrateKbps, 6, 512, "opusBitrateKbps");
        RequireRange(s.VorbisQuality, -1, 10, "vorbisQuality");
        if (!Mp3Bitrates.Contains(s.Mp3BitrateKbps))
            throw new OperationException($"mp3BitrateKbps must be one of: {string.Join(", ", Mp3Bitrates)}.");
        if (s.WavBits is not (16 or 24))
            throw new OperationException("wavBits must be 16 or 24.");
        try { FfmpegArguments.Parse(s.ExtraArguments); }
        catch (InvalidOperationException ex) { throw new OperationException($"extraArguments: {ex.Message}"); }
    }

    private static bool TryValue(JsonElement obj, string name, out JsonElement value)
    {
        if (!obj.TryGetProperty(name, out value)) return false;
        if (value.ValueKind == JsonValueKind.Null)
            throw new OperationException($"{name} cannot be null.");
        return true;
    }

    private static string ReadString(JsonElement value, string name)
    {
        if (value.ValueKind != JsonValueKind.String)
            throw new OperationException($"{name} must be a string.");
        return value.GetString()!;
    }

    private static bool ReadBool(JsonElement value, string name)
    {
        if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new OperationException($"{name} must be a boolean.");
        return value.GetBoolean();
    }

    private static int ReadInt(JsonElement value, string name)
    {
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int n))
            throw new OperationException($"{name} must be an integer.");
        return n;
    }

    private static TEnum ReadEnum<TEnum>(JsonElement value, string name) where TEnum : struct, Enum
    {
        if (value.ValueKind != JsonValueKind.String)
            throw new OperationException($"{name} must be a string.");
        return AutomationJson.ParseEnumValue<TEnum>(value.GetString()!, name);
    }

    private static void RequireRange(int value, int min, int max, string name)
    {
        if (value < min || value > max)
            throw new OperationException($"{name} must be between {min} and {max}.");
    }

    public static ExportOptionsResult BuildOptions(AppSettings settings)
    {
        string? ffmpeg = Tools.Ffmpeg;
        string? ffprobe = Tools.Ffprobe;
        string? qaac = Tools.Qaac;
        var result = new ExportOptionsResult
        {
            Defaults = ToDto(new ExportSettings()),
            Remembered = ToDto(settings.Export?.Clone() ?? new ExportSettings()),
            Tools = new ExportToolPaths { Ffmpeg = ffmpeg, Ffprobe = ffprobe, Qaac = qaac },
            Presets = ExportSettings.Presets.ToList(),
            Tunes = ExportSettings.Tunes.ToList(),
            Mp3Bitrates = Mp3Bitrates.ToList(),
        };

        foreach (var encoder in Enum.GetValues<VideoEncoder>())
        {
            string name = VideoEncoding.Name(encoder);
            result.VideoEncoders.Add(new ExportVideoEncoderOption
            {
                Encoder = AutomationJson.EnumName(encoder),
                Name = name,
                Available = ffmpeg != null && FfmpegEncoders.Supports(ffmpeg, name),
                MinCrf = 0,
                MaxCrf = VideoEncoding.MaxCrf(encoder),
                Speeds = VideoEncoding.Speeds(encoder).ToList(),
            });
        }

        foreach (var encoder in Enum.GetValues<AudioEncoder>())
        {
            var option = new ExportAudioEncoderOption { Encoder = AutomationJson.EnumName(encoder) };
            switch (encoder)
            {
                case AudioEncoder.Qaac:
                    option.Name = "qaac";
                    option.Available = qaac != null;
                    break;
                case AudioEncoder.Wav:
                    option.Name = "pcm_s16le / pcm_s24le";
                    var depths = new List<int>();
                    if (ffmpeg != null && FfmpegEncoders.Supports(ffmpeg, "pcm_s16le")) depths.Add(16);
                    if (ffmpeg != null && FfmpegEncoders.Supports(ffmpeg, "pcm_s24le")) depths.Add(24);
                    option.WavBitDepths = depths;
                    option.Available = depths.Count > 0;
                    break;
                default:
                    option.Name = AudioEncoding.Name(new ExportSettings { Audio = encoder })!;
                    option.Available = ffmpeg != null && FfmpegEncoders.Supports(ffmpeg, option.Name);
                    break;
            }
            result.AudioEncoders.Add(option);
        }
        return result;
    }
}
