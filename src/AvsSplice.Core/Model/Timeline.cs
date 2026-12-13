// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Text.Json.Serialization;

namespace AvsSplice.Core.Model;

public sealed class Timeline
{
    /// <summary>The main (base) track: segments played back-to-back.</summary>
    public List<Segment> Main { get; set; } = [];

    /// <summary>Text overlays (core Subtitle), positioned in timeline frames.</summary>
    public List<TextItem> Texts { get; set; } = [];

    /// <summary>Extra audio (narration, music), positioned in timeline frames and mixed over the main track.</summary>
    public List<AudioClip> Audio { get; set; } = [];

    /// <summary>
    /// Pictures over the main track (media or solid boxes). Drawn in lane order (lane 0 first,
    /// so higher lanes are on top) and always underneath the text track.
    /// </summary>
    public List<OverlayItem> Overlays { get; set; } = [];

    /// <summary>Fade from colour at the very start (frames, 0 = none).</summary>
    public int FadeInFrames { get; set; }
    /// <summary>Fade to colour at the very end (frames, 0 = none).</summary>
    public int FadeOutFrames { get; set; }
    /// <summary>Colour for the global fade in, 0xRRGGBB.</summary>
    public int FadeInColor { get; set; } = 0x000000;
    /// <summary>Colour for the global fade out, 0xRRGGBB.</summary>
    public int FadeOutColor { get; set; } = 0x000000;

    /// <summary>
    /// Start frame of each main-track segment on the timeline, plus the total length.
    /// Dissolves overlap neighbouring segments; cuts and the fade transitions do not.
    /// </summary>
    public (int[] Starts, int Length) LayoutMain()
    {
        var starts = new int[Main.Count];
        int pos = 0;
        for (int i = 0; i < Main.Count; i++)
        {
            if (i > 0 && Main[i - 1].TransitionOut is { Kind: TransitionKind.Dissolve } t)
                pos -= t.Frames;
            starts[i] = pos;
            pos += Main[i].Length;
        }
        return (starts, Math.Max(0, pos));
    }
}

/// <summary>
/// A group (compound clip): its contents are a whole timeline of their own, played as one
/// clip on the parent's video lane. Groups are one occurrence each (not reusable assets), so a
/// group has no name of its own — the user-facing name is the <see cref="Segment.Label"/> of the
/// clip that stands for it (see <see cref="Project.GroupLabel"/>).
/// </summary>
public sealed class Group
{
    public string Id { get; set; } = "";
    public Timeline Content { get; set; } = new();
}

/// <summary>A range of media, or a generated solid-colour clip, placed on the main track.</summary>
public sealed class Segment
{
    public string Id { get; set; } = "";
    public string MediaId { get; set; } = "";

    /// <summary>Group this clip stands for (a compound clip), or null for an ordinary segment.</summary>
    public string? GroupId { get; set; }

    [JsonIgnore]
    public bool IsGroup => GroupId != null;

    /// <summary>Solid RGB colour (0xRRGGBB) for a blank clip; null means external media.</summary>
    public int? BlankColor { get; set; }

    [JsonIgnore]
    public bool IsBlank => BlankColor.HasValue && !IsGroup;

    /// <summary>First frame used, counted in project frames of the normalized source.</summary>
    public int In { get; set; }
    /// <summary>Last frame used (inclusive).</summary>
    public int Out { get; set; }

    /// <summary>Overrides the project's default fit mode for this segment.</summary>
    public FitMode? Fit { get; set; }

    /// <summary>Transition into the next segment (ignored on the last segment).</summary>
    public Transition? TransitionOut { get; set; }

    /// <summary>Free-text label shown on the timeline and in script comments.</summary>
    public string? Label { get; set; }

    /// <summary>Audio volume factor (1 = unchanged, 0 = mute, 2 = twice as loud). Emitted as Amplify.</summary>
    public double Volume { get; set; } = 1.0;

    /// <summary>
    /// Playback speed (1 = normal, 2 = twice as fast, 0.5 = half speed). Emitted as
    /// <c>AssumeFPS(fps × speed, sync_audio=true).ChangeFPS(fps)</c>: frames are dropped or
    /// repeated and the audio is pitch-shifted. Kept to 1/1000 precision (<see cref="SpeedRatio"/>).
    /// </summary>
    public double Speed { get; set; } = 1.0;

    /// <summary>How many times the segment plays (1 = once). A one-frame segment looped N times is a freeze frame.</summary>
    public int Loops { get; set; } = 1;

    /// <summary>Pixels cut off the source before it is fitted to the project (null = none).</summary>
    public CropRect? Crop { get; set; }

    /// <summary>
    /// Per-occurrence AviSynth code. It receives this segment's prepared, trimmed contribution as
    /// <c>last</c> (frame numbering starts at 0) and leaves a clip as its result. Runs after
    /// speed/loops/volume and before the parent join or transition.
    /// </summary>
    public string CustomCode { get; set; } = "";

    /// <summary>Source frames used (<see cref="Out"/> - <see cref="In"/> + 1).</summary>
    [JsonIgnore]
    public int SourceLength => Out - In + 1;

    /// <summary>Frames the segment takes on the timeline, after speed and loops.</summary>
    [JsonIgnore]
    public int Length => SpeedLength(SourceLength) * Math.Max(1, Loops);

    [JsonIgnore]
    public bool HasSpeed => SpeedRatio != (1, 1);

    /// <summary>The speed as an exact fraction (1/1000 precision), as used in the script.</summary>
    [JsonIgnore]
    public (int Num, int Den) SpeedRatio
    {
        get
        {
            if (!(Speed > 0) || double.IsInfinity(Speed)) return (1, 1);
            int num = (int)Math.Clamp(Math.Round(Speed * 1000), 1, 1_000_000);
            int den = 1000;
            int a = num, b = den;
            while (b != 0) (a, b) = (b, a % b);
            return (num / a, den / a);
        }
    }

    /// <summary>
    /// Timeline frames for <paramref name="sourceFrames"/> at this speed, as ChangeFPS counts them:
    /// n / speed rounded half up (may be 0 for a very short, very fast segment).
    /// </summary>
    public int SpeedLength(int sourceFrames)
    {
        var (num, den) = SpeedRatio;
        if (num == den) return sourceFrames;
        return (int)(((long)sourceFrames * den * 2 + num) / (2L * num));
    }

    /// <summary>Source frame offset shown at timeline offset <paramref name="k"/> within one loop (ChangeFPS picks floor(k × speed)).</summary>
    public int SourceOffsetAt(int k)
    {
        var (num, den) = SpeedRatio;
        return (int)((long)k * num / den);
    }
}

/// <summary>Pixels removed from each edge of a source.</summary>
public sealed record CropRect
{
    public int Left { get; init; }
    public int Top { get; init; }
    public int Right { get; init; }
    public int Bottom { get; init; }

    [JsonIgnore]
    public bool IsEmpty => Left == 0 && Top == 0 && Right == 0 && Bottom == 0;
}

/// <summary>Text drawn with AviSynth's core Subtitle() over a range of the timeline.</summary>
public sealed class TextItem : IPositionMotion
{
    public string Id { get; set; } = "";
    /// <summary>Text; line breaks are allowed.</summary>
    public string Text { get; set; } = "";
    /// <summary>First timeline frame.</summary>
    public int Start { get; set; }
    public int Length { get; set; } = 90;
    /// <summary>Row on the timeline (purely visual; later rows draw on top).</summary>
    public int Lane { get; set; }

    public string Font { get; set; } = "Arial";
    public double Size { get; set; } = 72;
    /// <summary>0xRRGGBB.</summary>
    public int Color { get; set; } = 0xFFFFFF;
    /// <summary>Outline colour 0xRRGGBB, or null for no outline.</summary>
    public int? HaloColor { get; set; } = 0x000000;
    public bool Bold { get; set; } = true;
    public bool Italic { get; set; }

    /// <summary>Numpad-style alignment of the text relative to (X, Y): 7 8 9 / 4 5 6 / 1 2 3.</summary>
    public int Align { get; set; } = 2;
    /// <summary>0 = invisible, 1 = fully opaque; applies to the text and its outline.</summary>
    public double Opacity { get; set; } = 1.0;
    /// <summary>Anchor position in pixels; null = Subtitle's default for the alignment (frame edge/centre).</summary>
    public double? X { get; set; }
    public double? Y { get; set; }

    [JsonIgnore]
    public List<OverlayKeyframe> Keyframes { get; set; } = [];

    [JsonPropertyName("keyframes")]
    public List<OverlayKeyframe>? KeyframesJson
    {
        get => Keyframes.Count > 0 ? Keyframes : null;
        set => Keyframes = value ?? [];
    }

    [JsonIgnore]
    public bool IsAnimated => Keyframes.Count > 0;

    public void SetStaticPosition(int x, int y) => (X, Y) = (x, y);

    public (int X, int Y) PositionAt(int localFrame) =>
        IsAnimated ? OverlayMotion.At(Keyframes, localFrame) : ((int)Math.Round(X ?? 0), (int)Math.Round(Y ?? 0));

    /// <summary>Subtitle's default anchor, resolved before enabling animation.</summary>
    public (double X, double Y) DefaultAnchor(int width, int height)
    {
        int align = Math.Clamp(Align, 1, 9);
        double x = ((align - 1) % 3) switch { 0 => 8, 1 => width / 2.0, _ => width - 8 };
        double y = ((align - 1) / 3) switch { 0 => height - 2, 1 => height / 2.0, _ => 0 };
        // Subtitle uses -1 as a centering sentinel, not a literal coordinate.
        return (X == -1 ? width / 2.0 : X ?? x, Y == -1 ? height / 2.0 : Y ?? y);
    }

    public TextItem AtFrame(int localFrame)
    {
        var copy = (TextItem)MemberwiseClone();
        if (IsAnimated)
        {
            var p = PositionAt(localFrame);
            // Avoid Subtitle's -1 centering sentinel, matching the generated motion helper.
            copy.X = p.X == -1 ? -1.00001 : p.X;
            copy.Y = p.Y == -1 ? -1.00001 : p.Y;
        }
        return copy;
    }

    public int FadeIn { get; set; }
    public int FadeOut { get; set; }

    /// <summary>
    /// Per-item AviSynth code. It receives the rendered text picture as <c>last</c>, with the text's
    /// coverage in its alpha channel, and leaves a clip as its result. Runs before compositing,
    /// never over the underlying video.
    /// </summary>
    public string CustomCode { get; set; } = "";

    [JsonIgnore]
    public int End => Start + Length - 1;
}

/// <summary>A range of a media item's audio placed on an audio track and mixed over the main track.</summary>
public sealed class AudioClip
{
    public string Id { get; set; } = "";
    public string MediaId { get; set; } = "";
    /// <summary>First timeline frame.</summary>
    public int Start { get; set; }
    /// <summary>First/last frame of the source used (project frames, inclusive).</summary>
    public int In { get; set; }
    public int Out { get; set; }
    public int Lane { get; set; }

    /// <summary>Volume factor for this clip (1 = unchanged).</summary>
    public double Volume { get; set; } = 1.0;
    public int FadeIn { get; set; }
    public int FadeOut { get; set; }

    /// <summary>
    /// Volume of the main track's own audio while this clip plays (1 = unchanged,
    /// 0.2 = ducked under narration, 0 = replaced).
    /// </summary>
    public double MainVolume { get; set; } = 1.0;

    public string? Label { get; set; }

    /// <summary>
    /// Per-item AviSynth code. It receives this audio item's trimmed contribution as <c>last</c>
    /// and leaves a clip as its result. Runs before volume/fades and before it is positioned and
    /// mixed into the parent.
    /// </summary>
    public string CustomCode { get; set; } = "";

    [JsonIgnore]
    public int Length => Out - In + 1;
    [JsonIgnore]
    public int End => Start + Length - 1;
}

public enum TransitionKind
{
    Cut,
    /// <summary>Cross-dissolve; overlaps the two segments by <see cref="Transition.Frames"/>.</summary>
    Dissolve,
    /// <summary>Fade out to a colour then fade in from it ("FadeOut → FadeIn"); does not overlap.</summary>
    FadeOutFadeIn,
    /// <summary>Fade out to a colour, then the next segment cuts in ("FadeOut → Cut"); does not overlap.</summary>
    FadeOutCut,
    /// <summary>Cut to the next segment, which then fades in from a colour ("Cut → FadeIn"); does not overlap.</summary>
    CutFadeIn,
}

public sealed class Transition
{
    public TransitionKind Kind { get; set; }
    public int Frames { get; set; } = 15;
    /// <summary>Colour for the fade kinds, 0xRRGGBB.</summary>
    public int Color { get; set; } = 0x000000;
    /// <summary>Whether this kind fades through <see cref="Color"/> (all but cut and dissolve).</summary>
    [JsonIgnore]
    public bool UsesColor => Kind is TransitionKind.FadeOutFadeIn or TransitionKind.FadeOutCut or TransitionKind.CutFadeIn;
}
