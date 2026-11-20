using System.Text.Json.Serialization;

namespace AvsEditor.Core.Model;

public sealed class Timeline
{
    /// <summary>The main (base) track: segments played back-to-back.</summary>
    public List<Segment> Main { get; set; } = [];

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

    [JsonIgnore]
    public int Length => Out - In + 1;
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
