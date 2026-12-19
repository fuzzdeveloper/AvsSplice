// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using AvsSplice.Core.Model;

namespace AvsSplice.Core.Import;

public enum AvsImportSeverity
{
    Info,
    Warning,
}

public sealed record AvsImportDiagnostic(AvsImportSeverity Severity, int? Line, string Message)
{
    public override string ToString() => Line is int l && l > 0 ? $"Line {l}: {Message}" : Message;
}

internal sealed record AvsVideoInfo
{
    public int Width { get; init; } = 640;
    public int Height { get; init; } = 480;
    public Rational Fps { get; init; } = new(24, 1);
    public int FrameCount { get; init; } = 240;
    public PixelType PixelType { get; init; } = PixelType.RGB32;
    public bool HasVideo { get; init; } = true;
    public bool HasAudio { get; init; } = true;
    public int AudioRate { get; init; } = 44100;
    public int AudioChannels { get; init; } = 1;
    public double AudioDurationSeconds { get; init; }
    public bool IsVfr { get; init; }

    public double DurationSeconds =>
        HasVideo && Fps.IsValid && FrameCount > 0 ? Fps.SecondsFor(FrameCount) : AudioDurationSeconds;

    public long AudioSamples =>
        HasAudio && AudioRate > 0 ? (long)Math.Round(DurationSeconds * AudioRate) : 0;
}

internal enum FpsChangeKind
{
    Assume,
    Change,
    Convert,
}

internal abstract record ClipNode(AvsVideoInfo Info, int Line);

internal sealed record SourceNode(
    AvsVideoInfo Info,
    string FullPath,
    MediaKind Kind,
    SourceLoader? LoaderHint,
    bool HasVideoTrack,
    bool HasAudioTrack,
    MediaInfo? ProbedInfo,
    Rational NativeFps,
    int Line) : ClipNode(Info, Line);

internal sealed record BlankNode(
    AvsVideoInfo Info,
    int Color,
    int Line) : ClipNode(Info, Line);

internal sealed record TrimNode(
    AvsVideoInfo Info,
    ClipNode Input,
    int First,
    int Last,
    int Line) : ClipNode(Info, Line);

internal sealed record AudioTrimNode(
    AvsVideoInfo Info,
    ClipNode Input,
    double StartSeconds,
    double EndSeconds,
    int Line) : ClipNode(Info, Line);

internal sealed record SpliceNode(
    AvsVideoInfo Info,
    IReadOnlyList<ClipNode> Inputs,
    bool Aligned,
    int Line) : ClipNode(Info, Line);

internal sealed record DissolveNode(
    AvsVideoInfo Info,
    IReadOnlyList<ClipNode> Inputs,
    int Overlap,
    int Line) : ClipNode(Info, Line);

internal sealed record FadeNode(
    AvsVideoInfo Info,
    ClipNode Input,
    bool IsIn,
    bool IsOut,
    int Frames,
    int Color,
    int ExtraFrames,
    int Line) : ClipNode(Info, Line);

internal sealed record LoopNode(
    AvsVideoInfo Info,
    ClipNode Input,
    int Times,
    int Start,
    int End,
    int Line) : ClipNode(Info, Line);

internal sealed record CropNode(
    AvsVideoInfo Info,
    ClipNode Input,
    int Left,
    int Top,
    int Right,
    int Bottom,
    int Line) : ClipNode(Info, Line);

internal sealed record ResizeNode(
    AvsVideoInfo Info,
    ClipNode Input,
    int TargetWidth,
    int TargetHeight,
    string Resizer,
    double? SrcLeft,
    double? SrcTop,
    double? SrcWidth,
    double? SrcHeight,
    int Line) : ClipNode(Info, Line);

internal sealed record AddBordersNode(
    AvsVideoInfo Info,
    ClipNode Input,
    int Left,
    int Top,
    int Right,
    int Bottom,
    int Color,
    int Line) : ClipNode(Info, Line);

internal sealed record BlurNode(
    AvsVideoInfo Info,
    ClipNode Input,
    double Amount,
    int Line) : ClipNode(Info, Line);

internal sealed record AmplifyNode(
    AvsVideoInfo Info,
    ClipNode Input,
    double Factor,
    int Line) : ClipNode(Info, Line);

internal sealed record KillAudioNode(
    AvsVideoInfo Info,
    ClipNode Input,
    int Line) : ClipNode(Info, Line);

internal sealed record KillVideoNode(
    AvsVideoInfo Info,
    ClipNode Input,
    int Line) : ClipNode(Info, Line);

internal sealed record AudioDubNode(
    AvsVideoInfo Info,
    ClipNode Video,
    ClipNode Audio,
    int Line) : ClipNode(Info, Line);

internal sealed record MixAudioNode(
    AvsVideoInfo Info,
    ClipNode Clip1,
    ClipNode Clip2,
    double Factor1,
    double Factor2,
    int Line) : ClipNode(Info, Line);

internal sealed record FpsNode(
    AvsVideoInfo Info,
    ClipNode Input,
    FpsChangeKind Kind,
    Rational TargetFps,
    bool SyncAudio,
    int Line) : ClipNode(Info, Line);

internal sealed record OverlayNode(
    AvsVideoInfo Info,
    ClipNode Base,
    ClipNode Overlay,
    ClipNode? Mask,
    int X,
    int Y,
    double Opacity,
    OverlayMode Mode,
    IReadOnlyList<OverlayKeyframe>? Keyframes,
    int Line) : ClipNode(Info, Line);

internal sealed record SubtitleNode(
    AvsVideoInfo Info,
    ClipNode Base,
    string Text,
    double? X,
    double? Y,
    int FirstFrame,
    int LastFrame,
    string Font,
    double Size,
    int TextColor,
    int? HaloColor,
    double Opacity,
    int Align,
    bool Bold,
    bool Italic,
    IReadOnlyList<OverlayKeyframe>? Keyframes,
    int Line) : ClipNode(Info, Line);

internal sealed record ColorKeyMaskNode(
    AvsVideoInfo Info,
    ClipNode Input,
    int KeyColor,
    int Tolerance,
    int Line) : ClipNode(Info, Line);

internal sealed record ShowAlphaNode(
    AvsVideoInfo Info,
    ClipNode Input,
    int Line) : ClipNode(Info, Line);

internal sealed record TimedOverlayNode(
    AvsVideoInfo Info,
    ClipNode Base,
    OverlayKind Kind,
    ClipNode? OverlayClip,
    ClipNode? MaskClip,
    OverlayMask MaskKind,
    int KeyColor,
    int KeyTolerance,
    int Start,
    int Length,
    int X,
    int Y,
    int? Width,
    int? Height,
    int BoxColor,
    int BlurStrength,
    double Opacity,
    int FadeIn,
    int FadeOut,
    OverlayMode Mode,
    IReadOnlyList<OverlayKeyframe>? Keyframes,
    int Line) : ClipNode(Info, Line);

internal sealed record TimedTextNode(
    AvsVideoInfo Info,
    ClipNode Base,
    string Text,
    int Start,
    int Length,
    string Font,
    double Size,
    int Color,
    int? HaloColor,
    double Opacity,
    bool Bold,
    bool Italic,
    int Align,
    double? X,
    double? Y,
    int FadeIn,
    int FadeOut,
    IReadOnlyList<OverlayKeyframe>? Keyframes,
    int Line) : ClipNode(Info, Line);

internal sealed record TimedAudioNode(
    AvsVideoInfo Info,
    ClipNode Base,
    ClipNode AudioClip,
    int Start,
    int Length,
    double Volume,
    double MainVolume,
    int FadeIn,
    int FadeOut,
    int Line) : ClipNode(Info, Line);

internal sealed record GroupHintNode(
    AvsVideoInfo Info,
    ClipNode Input,
    string Name,
    int Line) : ClipNode(Info, Line);

internal sealed record UnknownFilterNode(
    AvsVideoInfo Info,
    ClipNode? Input,
    string Name,
    int Line) : ClipNode(Info, Line);
