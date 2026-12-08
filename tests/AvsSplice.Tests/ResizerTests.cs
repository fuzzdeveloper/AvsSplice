// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using AvsSplice.Avs;
using AvsSplice.Core;
using AvsSplice.Core.Generation;
using AvsSplice.Core.Model;

namespace AvsSplice.Tests;

public class ResizerTests
{
    [Fact]
    public void Default_IsBilinear() =>
        Assert.Equal("BilinearResize", new ProjectSettings().Resizer);

    [Theory]
    [InlineData("PointResize")]
    [InlineData("BilinearResize")]
    [InlineData("BicubicResize")]
    [InlineData("LanczosResize")]
    [InlineData("Spline36Resize")]
    [InlineData("Lanczos4Resize")]
    [InlineData("Spline16Resize")]
    [InlineData("Spline64Resize")]
    [InlineData("BlackmanResize")]
    [InlineData("GaussResize")]
    [InlineData("SincResize")]
    public void Resizer_RoundTripsGeneratesAndRunsWithDefaultParameters(string resizer)
    {
        var p = new Project();
        var settings = p.Settings.Clone();
        settings.Resizer = resizer;
        Edits.ApplySettings(p, settings);
        p.Media.Add(new MediaItem
        {
            Id = "img", Path = @"C:\media\image.png", Kind = MediaKind.Image,
            Info = new MediaInfo { HasVideo = true, Width = 64, Height = 48, PixelFormat = "rgba" },
        });
        p.Timeline.Main.Add(new Segment { Id = "s1", MediaId = "img", In = 0, Out = 9, Fit = FitMode.Stretch });

        var restored = ProjectFile.Deserialize(ProjectFile.Serialize(p));
        Assert.Equal(resizer, restored.Settings.Resizer);
        var generated = ScriptGenerator.Generate(restored);
        Assert.Empty(generated.Errors);
        Assert.Contains($".AssumeFPS(30, 1).{resizer}(1920, 1080).ConvertToYV12(", generated.Text);

        // Check every offered filter against the installed runtime, including the
        // named source-rectangle arguments used by Fill (no media dependency).
        using var env = new ScriptEnvironment();
        foreach (string pixelType in new[] { "RGB32", "YV12" })
        foreach (string crop in new[] { "", ", src_left=4, src_top=4, src_width=56, src_height=40" })
        {
            using var clip = env.Eval($"BlankClip(length=10, width=64, height=48, pixel_type=\"{pixelType}\")" +
                $".{resizer}(32, 24{crop}).ConvertToRGB32()");
            Assert.Equal(32, clip.Info.Width);
            Assert.Equal(24, clip.Info.Height);
            Assert.Equal(10, clip.Info.NumFrames);
            clip.CopyFrameBgra(0, new byte[32 * 24 * 4], 32 * 4);
        }
    }
}
