// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Text.Json.Serialization;

namespace AvsSplice.Automation.Contracts;

public sealed class MediaProbeInfo
{
    public string? Container { get; set; }
    public double? DurationSeconds { get; set; }
    public bool? HasVideo { get; set; }
    public bool? HasAudio { get; set; }
    public string? VideoCodec { get; set; }
    public string? AudioCodec { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    public FpsInfo? Fps { get; set; }
    public string? PixelFormat { get; set; }
    public int? BitDepth { get; set; }
    public bool? IsVariableFrameRate { get; set; }
    public bool? HasAlpha { get; set; }
    public bool? IsFullRange { get; set; }
    public string? ColorMatrix { get; set; }
    public int? AudioRate { get; set; }
    public int? AudioChannels { get; set; }
}

public sealed class MediaJobItem
{
    public string MediaId { get; set; } = "";
    public string Path { get; set; } = "";
    public string FileName { get; set; } = "";
    public string Kind { get; set; } = "";
    public int? FrameCount { get; set; }
    public int? Frames { get; set; }
    public bool Measured { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Status { get; set; }
    public bool StatusIsError { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Error { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MediaProbeInfo? Info { get; set; }
}

public sealed class MediaJobResult
{
    public List<string> MediaIds { get; set; } = [];
    public List<MediaJobItem> Items { get; set; } = [];
    public List<string> Warnings { get; set; } = [];
}

public sealed class MediaUse
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TimelineId { get; set; }
    public string Kind { get; set; } = "";
    public string ItemId { get; set; } = "";
}

public sealed class MediaRemoveResult
{
    public string MediaId { get; set; } = "";
    public int Uses { get; set; }
    public List<MediaUse> Affected { get; set; } = [];
    public bool Removed { get; set; }
    public AutomationRevisions Revisions { get; set; } = new();
}

public sealed class MediaAudioReplacementResult
{
    public string MediaId { get; set; } = "";
    public string? AudioReplacementId { get; set; }
    public AutomationRevisions Revisions { get; set; } = new();
}

public sealed class ExportSettingsDto
{
    public string OutputPath { get; set; } = "";
    public string Type { get; set; } = "video";
    public int Mp3BitrateKbps { get; set; } = 192;
    public int WavBits { get; set; } = 16;
    public string Video { get; set; } = "x264";
    public string Container { get; set; } = "mp4";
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
    public string Tune { get; set; } = "";
    public string Audio { get; set; } = "qaac";
    public int FdkVbr { get; set; } = 4;
    public int QaacTvbr { get; set; } = 63;
    public int AacBitrateKbps { get; set; } = 192;
}

public sealed class ExportToolPaths
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Ffmpeg { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Ffprobe { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Qaac { get; set; }
}

public sealed class ExportVideoEncoderOption
{
    public string Encoder { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Available { get; set; }
    public int MinCrf { get; set; }
    public int MaxCrf { get; set; }
    public List<string> Speeds { get; set; } = [];
}

public sealed class ExportAudioEncoderOption
{
    public string Encoder { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Available { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<int>? WavBitDepths { get; set; }
}

public sealed class ExportOptionsResult
{
    public ExportSettingsDto Defaults { get; set; } = new();
    public ExportSettingsDto Remembered { get; set; } = new();
    public ExportToolPaths Tools { get; set; } = new();
    public List<ExportVideoEncoderOption> VideoEncoders { get; set; } = [];
    public List<ExportAudioEncoderOption> AudioEncoders { get; set; } = [];
    public List<string> Containers { get; set; } = ["mp4", "mkv"];
    public List<string> Types { get; set; } = ["video", "audioOnly", "videoOnly"];
    public List<string> Presets { get; set; } = [];
    public List<string> Tunes { get; set; } = [];
    public List<int> Mp3Bitrates { get; set; } = [32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320];
}

public sealed class ExportJobResult
{
    public string OutputPath { get; set; } = "";
    public string FileName { get; set; } = "";
    public long Bytes { get; set; }
    public int StartFrame { get; set; }
    public int EndFrame { get; set; }
    public int FrameCount { get; set; }
    public double DurationSeconds { get; set; }
    public double ElapsedSeconds { get; set; }
    public ExportSettingsDto Settings { get; set; } = new();
}
