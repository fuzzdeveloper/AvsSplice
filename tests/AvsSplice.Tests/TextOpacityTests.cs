// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using AvsSplice.Avs;
using AvsSplice.Core;
using AvsSplice.Core.Generation;
using AvsSplice.Core.Model;

namespace AvsSplice.Tests;

public class TextOpacityTests
{
    private const int Width = 200, Height = 120;

    private static Project ProjectWithText(double opacity, string code = "", bool fades = false)
    {
        var p = new Project { Settings = new ProjectSettings { Width = Width, Height = Height,
            PixelType = PixelType.RGB32, Fps = new Rational(10, 1) } };
        Edits.AddBlankClip(p, 20);
        var t = Edits.AddText(p, 0, 20, "MMM");
        t.Size = 60; t.Align = 5; t.X = Width / 2.0; t.Y = Height / 2.0;
        t.Opacity = opacity;
        t.CustomCode = code;
        if (fades) { t.FadeIn = 5; t.FadeOut = 5; }
        return p;
    }

    private static int MaxChannel(Project p, int frame)
    {
        var script = ScriptGenerator.Generate(p, TestSourceTools.Discover());
        Assert.Empty(script.Errors);
        using var env = new ScriptEnvironment();
        using var clip = env.Eval(script.Text);
        using var rgb = env.Invoke("ConvertToRGB32", clip);
        var pixels = new byte[Width * Height * 4];
        rgb.CopyFrameBgra(frame, pixels, Width * 4);
        int max = 0;
        for (int i = 0; i < pixels.Length; i += 4)
            max = Math.Max(max, Math.Max(pixels[i], Math.Max(pixels[i + 1], pixels[i + 2])));
        return max;
    }

    [Theory]
    [InlineData(1.0, "", false, 0, 255)]
    [InlineData(0.5, "", false, 0, 128)]
    [InlineData(0.0, "", false, 0, 0)]
    [InlineData(0.5, "last", false, 0, 128)]
    [InlineData(0.0, "last", false, 0, 0)]
    // Fades multiply with opacity on both paths.
    [InlineData(0.5, "", true, 10, 128)]
    [InlineData(0.5, "last", true, 10, 128)]
    public void OpacityAttenuatesTextWithAndWithoutCustomCode(double opacity, string code, bool fades, int frame, int expected)
    {
        int actual = MaxChannel(ProjectWithText(opacity, code, fades), frame);
        Assert.InRange(actual, expected - 3, expected + 3);
    }

    [Fact]
    public void OpacityUsesColourTransparencyWithoutCodeAndOverlayOpacityWithCode()
    {
        var plain = ScriptGenerator.Generate(ProjectWithText(0.5), TestSourceTools.Discover()).Text;
        Assert.Contains("text_color=$80FFFFFF", plain);
        Assert.Contains("halo_color=$80000000", plain);
        Assert.DoesNotContain("opacity=", plain);

        var custom = ScriptGenerator.Generate(ProjectWithText(0.5, "last"), TestSourceTools.Discover()).Text;
        // The isolated canvas stays opaque; Overlay scales its mask instead of darkening the text.
        Assert.Contains("text_color=$FFFFFF", custom);
        Assert.Contains("text_color=$00FFFFFF", custom);
        Assert.Contains("opacity=0.5", custom);

        // Full opacity keeps the previous script exactly.
        var opaque = ScriptGenerator.Generate(ProjectWithText(1.0), TestSourceTools.Discover()).Text;
        Assert.Contains("text_color=$FFFFFF", opaque);
        Assert.DoesNotContain("opacity=", opaque);
    }

    [Fact]
    public void OpacityRoundTripsAndDefaultsToOpaque()
    {
        var loaded = ProjectFile.Deserialize(ProjectFile.Serialize(ProjectWithText(0.4))).Timeline.Texts.Single();
        Assert.Equal(0.4, loaded.Opacity);
        Assert.Equal(1.0, new TextItem().Opacity);
    }
}
