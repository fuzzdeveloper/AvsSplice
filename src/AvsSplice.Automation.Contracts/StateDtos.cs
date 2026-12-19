// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Text.Json;
using System.Text.Json.Serialization;

namespace AvsSplice.Automation.Contracts;

public sealed class AutomationRevisions
{
    public long ProjectRevision { get; set; }
    public long ViewRevision { get; set; }
}

public sealed class ProjectStateInfo
{
    public string? Path { get; set; }
    public string Title { get; set; } = "";
    public bool Dirty { get; set; }
    public bool FormatPending { get; set; }
}

public sealed class FpsInfo
{
    public long Num { get; set; }
    public long Den { get; set; }
    public double Value { get; set; }
    public string Rational { get; set; } = "";
}

public sealed class SettingsState
{
    public int Width { get; set; }
    public int Height { get; set; }
    public FpsInfo Fps { get; set; } = new();
    public string PixelType { get; set; } = "";
    public bool PreviewInYv24 { get; set; }
    public string SourceLoader { get; set; } = "";
    public int AudioRate { get; set; }
    public int AudioChannels { get; set; }
    public string Fit { get; set; } = "";
    public string BorderColor { get; set; } = "#000000";
    public string Resizer { get; set; } = "";
    public int DefaultImageFrames { get; set; }
}

public sealed class MediaStateItem
{
    public string Id { get; set; } = "";
    public string Path { get; set; } = "";
    public string FileName { get; set; } = "";
    public string Kind { get; set; } = "";
    public bool Exists { get; set; }
    public bool IsScript { get; set; }
    public string? Container { get; set; }
    public double? DurationSeconds { get; set; }
    public bool? HasVideo { get; set; }
    public bool? HasAudio { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    public FpsInfo? Fps { get; set; }
    public string? PixelFormat { get; set; }
    public int? BitDepth { get; set; }
    public bool? IsVariableFrameRate { get; set; }
    public int? AudioRate { get; set; }
    public int? AudioChannels { get; set; }
    public int? FrameCount { get; set; }
    public int? Frames { get; set; }
    public bool Measured { get; set; }
    public string? AudioReplacementId { get; set; }
    public string? Status { get; set; }
    public bool StatusIsError { get; set; }
}

public sealed class MediaSummary
{
    public int Count { get; set; }
    public List<MediaStateItem> Items { get; set; } = [];
}

public sealed class CropState
{
    public int Left { get; set; }
    public int Top { get; set; }
    public int Right { get; set; }
    public int Bottom { get; set; }
}

public sealed class TransitionState
{
    public string Kind { get; set; } = "";
    public int Frames { get; set; }
    public string Color { get; set; } = "#000000";
}

public sealed class KeyframeState
{
    public int Frame { get; set; }
    public int X { get; set; }
    public int Y { get; set; }
    public string? Easing { get; set; }
}

public sealed class SegmentState
{
    public string Id { get; set; } = "";
    public string MediaId { get; set; } = "";
    public string? GroupId { get; set; }
    public bool IsBlank { get; set; }
    public bool IsGroup { get; set; }
    public string? BlankColor { get; set; }
    public int In { get; set; }
    public int Out { get; set; }
    public int SourceLength { get; set; }
    public int Start { get; set; }
    public int End { get; set; }
    public int Length { get; set; }
    public string? Fit { get; set; }
    public string? Label { get; set; }
    public double Volume { get; set; }
    public double Speed { get; set; }
    public int Loops { get; set; }
    public CropState? Crop { get; set; }
    public TransitionState? TransitionOut { get; set; }
    public string? CustomCode { get; set; }
}

public sealed class OverlayState
{
    public string Id { get; set; } = "";
    public string Kind { get; set; } = "";
    public string MediaId { get; set; } = "";
    public int In { get; set; }
    public int Start { get; set; }
    public int End { get; set; }
    public int Length { get; set; }
    public int Lane { get; set; }
    public int X { get; set; }
    public int Y { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    public string BoxColor { get; set; } = "#000000";
    public int BlurStrength { get; set; }
    public double Opacity { get; set; }
    public int FadeIn { get; set; }
    public int FadeOut { get; set; }
    public string Mode { get; set; } = "";
    public string Mask { get; set; } = "";
    public string KeyColor { get; set; } = "#00FF00";
    public int KeyTolerance { get; set; }
    public string? MaskMediaId { get; set; }
    public string? Label { get; set; }
    public string? CustomCode { get; set; }
    public List<KeyframeState> Keyframes { get; set; } = [];
}

public sealed class TextState
{
    public string Id { get; set; } = "";
    public string Text { get; set; } = "";
    public int Start { get; set; }
    public int End { get; set; }
    public int Length { get; set; }
    public int Lane { get; set; }
    public string Font { get; set; } = "";
    public double Size { get; set; }
    public string Color { get; set; } = "#FFFFFF";
    public string? HaloColor { get; set; }
    public bool Bold { get; set; }
    public bool Italic { get; set; }
    public int Align { get; set; }
    public double Opacity { get; set; }
    public double? X { get; set; }
    public double? Y { get; set; }
    public int FadeIn { get; set; }
    public int FadeOut { get; set; }
    public string? CustomCode { get; set; }
    public List<KeyframeState> Keyframes { get; set; } = [];
}

public sealed class AudioState
{
    public string Id { get; set; } = "";
    public string MediaId { get; set; } = "";
    public int Start { get; set; }
    public int End { get; set; }
    public int Length { get; set; }
    public int In { get; set; }
    public int Out { get; set; }
    public int Lane { get; set; }
    public double Volume { get; set; }
    public double MainVolume { get; set; }
    public int FadeIn { get; set; }
    public int FadeOut { get; set; }
    public string? Label { get; set; }
    public string? CustomCode { get; set; }
}

public sealed class TimelineState
{
    public string Id { get; set; } = "";
    public string? GroupId { get; set; }
    public string? Label { get; set; }
    public List<string> Path { get; set; } = [];
    public int Length { get; set; }
    public double DurationSeconds { get; set; }
    public List<SegmentState> Main { get; set; } = [];
    public List<OverlayState> Overlays { get; set; } = [];
    public List<TextState> Texts { get; set; } = [];
    public List<AudioState> Audio { get; set; } = [];
    public int FadeInFrames { get; set; }
    public int FadeOutFrames { get; set; }
    public string FadeInColor { get; set; } = "#000000";
    public string FadeOutColor { get; set; } = "#000000";
}

public sealed class SelectionState
{
    public string Kind { get; set; } = "none";
    public int Index { get; set; } = -1;
    public string? Id { get; set; }
    public string? TimelineId { get; set; }
    public List<SelectionState> Multi { get; set; } = [];
}

public sealed class PlayheadState
{
    public int Frame { get; set; }
    public string TimelineId { get; set; } = "root";
    public int TimelineLength { get; set; }
}

public sealed class ViewState
{
    public string Tab { get; set; } = "preview";
    public bool SimpleMode { get; set; }
    public string PreviewMode { get; set; } = "timeline";
}

public sealed class UndoState
{
    public bool CanUndo { get; set; }
    public bool CanRedo { get; set; }
    public string? UndoLabel { get; set; }
    public string? RedoLabel { get; set; }
}

public sealed class ProblemInfo
{
    public string Severity { get; set; } = "";
    public string Message { get; set; } = "";
    public string Description { get; set; } = "";
    public string Kind { get; set; } = "";
    public string? Variable { get; set; }
    public string? Group { get; set; }
    public string? TimelineId { get; set; }
    public string? ItemId { get; set; }
}

public sealed class ProblemsState
{
    public List<ProblemInfo> Errors { get; set; } = [];
    public List<ProblemInfo> Warnings { get; set; } = [];
    public int ErrorCount { get; set; }
    public int WarningCount { get; set; }
}

public sealed class JobState
{
    public string JobId { get; set; } = "";
    public string Kind { get; set; } = "";
    public string State { get; set; } = "";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? Progress { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Step { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Warnings { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? Result { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AutomationError? Error { get; set; }
}

public sealed class DialogState
{
    public string Kind { get; set; } = "";
    public string Title { get; set; } = "";
}

public sealed class GetStateResult
{
    public AutomationRevisions Revisions { get; set; } = new();
    public ProjectStateInfo Project { get; set; } = new();
    public SettingsState Settings { get; set; } = new();
    public MediaSummary Media { get; set; } = new();
    public List<TimelineState> Timelines { get; set; } = [];
    public string CurrentTimeline { get; set; } = "root";
    public List<string> GroupPath { get; set; } = [];
    public SelectionState Selection { get; set; } = new();
    public PlayheadState Playhead { get; set; } = new();
    public ViewState View { get; set; } = new();
    public UndoState Undo { get; set; } = new();
    public ProblemsState Problems { get; set; } = new();
    public List<JobState> Jobs { get; set; } = [];
    public DialogState? BlockingDialog { get; set; }
}

public sealed class GetScriptResult
{
    public string Text { get; set; } = "";
    public int FrameCount { get; set; }
    public string Scope { get; set; } = "project";
    public string TimelineId { get; set; } = "root";
    public int Offset { get; set; }
    public int Limit { get; set; }
    public int TotalLines { get; set; }
    public bool Truncated { get; set; }
    public ProblemsState Problems { get; set; } = new();
    public AutomationRevisions Revisions { get; set; } = new();
}

public sealed class ValidateResult
{
    public bool Valid { get; set; }
    public int FrameCount { get; set; }
    public string Scope { get; set; } = "project";
    public string TimelineId { get; set; } = "root";
    public ProblemsState Problems { get; set; } = new();
    public AutomationRevisions Revisions { get; set; } = new();
}

public sealed class CaptureFrameResult
{
    public string Path { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
    public int SourceWidth { get; set; }
    public int SourceHeight { get; set; }
    public int Frame { get; set; }
    public string TimelineId { get; set; } = "root";
    public bool FromPresentedPreview { get; set; }
    public AutomationRevisions Revisions { get; set; } = new();
}

public sealed class SetViewResult
{
    public string Tab { get; set; } = "preview";
    public bool SimpleMode { get; set; }
    public AutomationRevisions Revisions { get; set; } = new();
}

public sealed class GetProjectResult
{
    public JsonElement Project { get; set; }
    public AutomationRevisions Revisions { get; set; } = new();
}

public sealed class OperationOutcome
{
    public int Index { get; set; }
    public string Op { get; set; } = "";
    public string? Alias { get; set; }
    public string? TimelineId { get; set; }
    public string? SegmentId { get; set; }
    public string? GroupId { get; set; }
    public string? OverlayId { get; set; }
    public string? TextId { get; set; }
    public string? AudioId { get; set; }
    public List<string> SplitSegmentIds { get; set; } = [];
    public List<string> CreatedIds { get; set; } = [];
    public List<string> ChangedIds { get; set; } = [];
    public List<string> DeletedIds { get; set; } = [];
    public List<string> ChangedFields { get; set; } = [];
    public List<string> Warnings { get; set; } = [];
}

public sealed class ApplyOperationsResult
{
    public AutomationRevisions Revisions { get; set; } = new();
    public bool DryRun { get; set; }
    public string Label { get; set; } = "";
    public List<string> CreatedIds { get; set; } = [];
    public List<string> ChangedIds { get; set; } = [];
    public List<string> DeletedIds { get; set; } = [];
    public List<OperationOutcome> Operations { get; set; } = [];
    public List<string> Warnings { get; set; } = [];
    public ProblemsState Problems { get; set; } = new();
}

public sealed class HistoryResult
{
    public string? Label { get; set; }
    public UndoState Undo { get; set; } = new();
    public AutomationRevisions Revisions { get; set; } = new();
}

public sealed class SelectResult
{
    public SelectionState Selection { get; set; } = new();
    public AutomationRevisions Revisions { get; set; } = new();
}

public sealed class SetPlayheadResult
{
    public PlayheadState Playhead { get; set; } = new();
    public AutomationRevisions Revisions { get; set; } = new();
}

public sealed class GroupNavigationResult
{
    public string CurrentTimeline { get; set; } = "root";
    public List<string> GroupPath { get; set; } = [];
    public PlayheadState Playhead { get; set; } = new();
    public AutomationRevisions Revisions { get; set; } = new();
}

public sealed class ProjectActionResult
{
    public ProjectStateInfo Project { get; set; } = new();
    public string? ScriptPath { get; set; }
    public List<string> Warnings { get; set; } = [];
    public AutomationRevisions Revisions { get; set; } = new();
}
