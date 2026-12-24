// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Text.Json.Serialization;

namespace AvsSplice.Automation.Contracts;

public sealed class AudioTargetInfo
{
    public string Kind { get; set; } = "";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MediaId { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TimelineId { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ItemId { get; set; }
}

public sealed class BeatEventDto
{
    public int Index { get; set; }
    public int Bar { get; set; }
    public int BeatInBar { get; set; }
    public int Frame { get; set; }
    public double Time { get; set; }
    public double Strength { get; set; }
    public bool IsDownbeat { get; set; }
}

public sealed class OnsetEventDto
{
    public int Frame { get; set; }
    public double Time { get; set; }
    public double Strength { get; set; }
    public string Band { get; set; } = "all";
}

public sealed class AudioSectionDto
{
    public int StartFrame { get; set; }
    public int EndFrame { get; set; }
    public double StartTime { get; set; }
    public double EndTime { get; set; }
    public double AvgEnergy { get; set; }
    public double PeakEnergy { get; set; }
    public double AvgRmsDb { get; set; }
    public double ChangeScore { get; set; }
}

public sealed class AnalyzeBeatsResult
{
    public AudioTargetInfo Target { get; set; } = new();
    public FpsInfo Fps { get; set; } = new();
    public double DurationSeconds { get; set; }
    public int TotalFrames { get; set; }
    public int RangeStartFrame { get; set; }
    public int RangeEndFrame { get; set; }
    public bool HasSignal { get; set; }
    public double Bpm { get; set; }
    public double BpmConfidence { get; set; }
    public List<double> AlternateBpms { get; set; } = [];
    public int BeatsPerBar { get; set; } = 4;
    public List<BeatEventDto> Beats { get; set; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<OnsetEventDto>? Onsets { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<AudioSectionDto>? Sections { get; set; }
    public AutomationRevisions Revisions { get; set; } = new();
}

public sealed class AnalyzeBeatsCounts
{
    public int Beats { get; set; }
    public int Downbeats { get; set; }
    public int Onsets { get; set; }
    public int Sections { get; set; }
}

public sealed class AnalyzeBeatsSavedResult
{
    public string OutputPath { get; set; } = "";
    public long Bytes { get; set; }
    public List<string> Keys { get; set; } = [];
    public AnalyzeBeatsCounts Counts { get; set; } = new();
    public AudioTargetInfo Target { get; set; } = new();
    public FpsInfo Fps { get; set; } = new();
    public double DurationSeconds { get; set; }
    public int TotalFrames { get; set; }
    public int RangeStartFrame { get; set; }
    public int RangeEndFrame { get; set; }
    public bool HasSignal { get; set; }
    public double Bpm { get; set; }
    public double BpmConfidence { get; set; }
    public List<double> AlternateBpms { get; set; } = [];
    public int BeatsPerBar { get; set; } = 4;
    public AutomationRevisions Revisions { get; set; } = new();
}

public sealed class EnvelopeBucketDto
{
    public int StartFrame { get; set; }
    public int EndFrame { get; set; }
    public double StartTime { get; set; }
    public double Peak { get; set; }
    public double Rms { get; set; }
    public double RmsDb { get; set; }
}

public sealed class SilenceIntervalDto
{
    public int StartFrame { get; set; }
    public int EndFrame { get; set; }
    public double StartTime { get; set; }
    public double EndTime { get; set; }
    public double DurationSeconds { get; set; }
}

public sealed class GetAudioEnvelopeResult
{
    public AudioTargetInfo Target { get; set; } = new();
    public FpsInfo Fps { get; set; } = new();
    public double DurationSeconds { get; set; }
    public int TotalFrames { get; set; }
    public int RangeStartFrame { get; set; }
    public int RangeEndFrame { get; set; }
    public bool HasSignal { get; set; }
    public int BucketFrames { get; set; }
    public double OverallPeak { get; set; }
    public double OverallRmsDb { get; set; }
    public List<EnvelopeBucketDto> Buckets { get; set; } = [];
    public List<SilenceIntervalDto> Silences { get; set; } = [];
    public AutomationRevisions Revisions { get; set; } = new();
}
