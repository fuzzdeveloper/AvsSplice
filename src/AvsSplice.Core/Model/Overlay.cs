// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

namespace AvsSplice.Core.Model;

public enum OverlayKind
{
    /// <summary>A media item (video or still image) placed over the picture.</summary>
    Media,
    /// <summary>A solid colour rectangle (a "plate": darkening a region, a backing bar for text, …).</summary>
    Box,
    /// <summary>
    /// Blurs (pixelates and smooths) a rectangle of whatever is underneath: the main track and any
    /// lower overlay lanes, but never the text. For hiding faces, names, screens, …
    /// </summary>
    Blur,
}

/// <summary>What makes the overlay transparent (besides opacity and fades).</summary>
public enum OverlayMask
{
    /// <summary>Opaque rectangle. An image's own alpha channel is ignored – use <see cref="Alpha"/> for it.</summary>
    None,
    /// <summary>The media's alpha channel (PNG/RGBA/…).</summary>
    Alpha,
    /// <summary>Pixels close to <see cref="OverlayItem.KeyColor"/> become transparent (chroma key).</summary>
    ColorKey,
    /// <summary>A second media item supplies the mask (white = opaque, black = transparent).</summary>
    MaskClip,
}

/// <summary>AviSynth's <c>Overlay</c> blend modes.</summary>
public enum OverlayMode
{
    Blend,
    Add,
    Subtract,
    Multiply,
    Darken,
    Lighten,
}

/// <summary>
/// A picture placed over the main track (<c>Overlay</c>). Overlays are drawn in lane order
/// (lane 0 first, so higher lanes are on top) and always underneath the text track.
/// </summary>
public sealed class OverlayItem : IPositionMotion
{
    public string Id { get; set; } = "";
    public OverlayKind Kind { get; set; } = OverlayKind.Media;

    /// <summary>Media used when <see cref="Kind"/> is <see cref="OverlayKind.Media"/>.</summary>
    public string MediaId { get; set; } = "";

    /// <summary>
    /// First source frame used (project frames). Only the inspector changes it – dragging the
    /// item in the timeline never does. Still images and boxes ignore it (they always show the
    /// same picture), so it stays 0 for them.
    /// </summary>
    public int In { get; set; }

    /// <summary>First timeline frame.</summary>
    public int Start { get; set; }
    public int Length { get; set; } = 90;
    /// <summary>Stacking row; lane 0 is drawn first (bottom), higher lanes on top.</summary>
    public int Lane { get; set; }

    /// <summary>Placement in project pixels (may be negative to slide it partly off screen).</summary>
    public int X { get; set; }
    public int Y { get; set; }

    /// <summary>
    /// Size in pixels: the box/blur size for <see cref="OverlayKind.Box"/> and
    /// <see cref="OverlayKind.Blur"/> (required), or an
    /// optional stretch of the media for <see cref="OverlayKind.Media"/> (null = native size).
    /// </summary>
    public int? Width { get; set; }
    public int? Height { get; set; }

    /// <summary>Fill colour of a box, 0xRRGGBB.</summary>
    public int BoxColor { get; set; }

    /// <summary>
    /// How strong a <see cref="OverlayKind.Blur"/> is: the region is scaled down to 2/strength of its
    /// size, blurred and scaled back up (8 = a quarter size, like the user's BlurBox scripts). 2..100.
    /// </summary>
    public int BlurStrength { get; set; } = 8;

    /// <summary>0 = invisible, 1 = fully opaque (multiplied with the mask).</summary>
    public double Opacity { get; set; } = 1.0;
    public int FadeIn { get; set; }
    public int FadeOut { get; set; }

    public OverlayMode Mode { get; set; } = OverlayMode.Blend;
    public OverlayMask Mask { get; set; } = OverlayMask.None;

    /// <summary>Colour keyed out when <see cref="Mask"/> is <see cref="OverlayMask.ColorKey"/>, 0xRRGGBB.</summary>
    public int KeyColor { get; set; } = 0x00FF00;
    /// <summary>Colour-key tolerance, 0..255 (AviSynth's <c>ColorKeyMask</c> per-channel tolerance).</summary>
    public int KeyTolerance { get; set; } = 100;

    /// <summary>Media supplying the mask when <see cref="Mask"/> is <see cref="OverlayMask.MaskClip"/>.</summary>
    public string? MaskMediaId { get; set; }

    public string? Label { get; set; }

    /// <summary>
    /// Per-item AviSynth code. It receives the prepared picture (after trim/resize and, if a mask
    /// is selected, with that mask in its alpha channel; Mask=None supplies opaque alpha) as
    /// <c>last</c>. The returned picture's alpha becomes the compositing mask. Runs before
    /// placement, opacity and fades.
    /// </summary>
    public string CustomCode { get; set; } = "";

    /// <summary>
    /// Position keyframes, sorted by frame and unique (frames relative to <see cref="Start"/>).
    /// Any keyframe means the overlay is animated; there is no "animation off" state.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public List<OverlayKeyframe> Keyframes { get; set; } = [];

    /// <summary>The project file's <c>keyframes</c>: left out entirely for a static overlay.</summary>
    [System.Text.Json.Serialization.JsonPropertyName("keyframes")]
    public List<OverlayKeyframe>? KeyframesJson
    {
        get => Keyframes.Count > 0 ? Keyframes : null;
        set => Keyframes = value ?? [];
    }

    /// <summary>True when the position comes from <see cref="Keyframes"/>.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsAnimated => Keyframes.Count > 0;

    /// <summary>
    /// Top-left position at a frame relative to <see cref="Start"/> (the static X/Y unless
    /// animated). Everything that places the overlay – preview box, drags, script – uses this.
    /// </summary>
    public void SetStaticPosition(int x, int y) => (X, Y) = (x, y);

    public (int X, int Y) PositionAt(int localFrame) =>
        IsAnimated ? OverlayMotion.At(Keyframes, localFrame) : (X, Y);

    [System.Text.Json.Serialization.JsonIgnore]
    public int End => Start + Length - 1;

    /// <summary>Last source frame used (project frames); <see cref="In"/> + <see cref="Length"/> - 1.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int Out => In + Length - 1;
}
