using System.Text.Json.Serialization;

namespace AvsEditor.Core.Model;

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
    /// <summary>Colour for the global fades, 0xRRGGBB.</summary>
    public int FadeColor { get; set; } = 0x000000;

    /// <summary>
    /// Start frame of each main-track segment on the timeline, plus the total length.
    /// Dissolves overlap neighbouring segments; cuts and fade-through-colour do not.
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

/// <summary>A range of one media item placed on the main track.</summary>
public sealed class Segment
{
    public string Id { get; set; } = "";
    public string MediaId { get; set; } = "";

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

    [JsonIgnore]
    public int Length => Out - In + 1;
}

/// <summary>Text drawn with AviSynth's core Subtitle() over a range of the timeline.</summary>
public sealed class TextItem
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
    /// <summary>Anchor position in pixels; null = Subtitle's default for the alignment (frame edge/centre).</summary>
    public double? X { get; set; }
    public double? Y { get; set; }

    public int FadeIn { get; set; }
    public int FadeOut { get; set; }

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
    /// <summary>Fade out to a colour then fade in from it; does not overlap.</summary>
    FadeThroughColor,
}

public sealed class Transition
{
    public TransitionKind Kind { get; set; }
    public int Frames { get; set; } = 15;
    /// <summary>Colour for <see cref="TransitionKind.FadeThroughColor"/>, 0xRRGGBB.</summary>
    public int Color { get; set; } = 0x000000;
}
