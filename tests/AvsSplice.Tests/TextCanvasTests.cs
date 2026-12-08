// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using AvsSplice.Avs;
using AvsSplice.Core;
using AvsSplice.Core.Generation;
using AvsSplice.Core.Model;

namespace AvsSplice.Tests;

public class TextCanvasTests
{
    private static Project ProjectWithText(int align, string code, double x, double y)
    {
        var p = new Project { Settings = new ProjectSettings { Width = 513, Height = 513,
            PixelType = PixelType.RGB32, Fps = new Rational(10, 1) } };
        Edits.AddEmptyClip(p, 3, 0);
        p.Timeline.Texts.Add(new TextItem { Id = "t1", Text = "Wide title\nItalic line", Size = 24,
            Italic = true, Align = align, X = x, Y = y, Length = 3, CustomCode = code });
        return p;
    }

    private static byte[] Render(Project p, string suffix = "", int frame = 0)
    {
        var script = ScriptGenerator.Generate(p);
        Assert.Empty(script.Errors);
        using var env = new ScriptEnvironment();
        string source = script.Text;
        if (suffix.Length > 0)
        {
            int end = source.LastIndexOf("return last", StringComparison.Ordinal);
            Assert.True(end >= 0);
            source = source[..end] + suffix + "\r\n";
        }
        using var clip = env.Eval(source);
        var pixels = new byte[513 * 513 * 4];
        clip.CopyFrameBgra(frame, pixels, 513 * 4);
        return pixels;
    }

    [Theory]
    [InlineData(1)] [InlineData(2)] [InlineData(3)]
    [InlineData(4)] [InlineData(5)] [InlineData(6)]
    [InlineData(7)] [InlineData(8)] [InlineData(9)]
    public void RotationIsAboutAlignmentAnchorNotProjectCentre(int align)
    {
        foreach (string turn in new[] { "TurnRight()", "TurnLeft()", "Turn180()" })
        {
            byte[] reference = Render(ProjectWithText(align, "last", 256, 256), $"\r\nlast.{turn}");
            byte[] actual = Render(ProjectWithText(align, turn, 80, 400));
            AssertTranslated(reference, actual, 80 - 256, 400 - 256);
        }
    }

    [Fact]
    public void TextOutsideFrameIsNotClippedBeforeRotation()
    {
        byte[] reference = Render(ProjectWithText(2, "last", 256, 256), "\r\nlast.Turn180()");
        byte[] actual = Render(ProjectWithText(2, "Turn180()", 200, -10));
        AssertTranslated(reference, actual, 200 - 256, -10 - 256);
        Assert.Contains(actual.Where((_, i) => i % 4 != 3), value => value > 128);
    }

    [Fact]
    public void FractionalStaticPositionKeepsItsPixelPhase()
    {
        byte[] reference = Render(ProjectWithText(2, "last", 256.25, 256.75));
        byte[] actual = Render(ProjectWithText(2, "last", 80.25, 400.75));
        AssertTranslated(reference, actual, 80 - 256, 400 - 256);
    }

    [Fact]
    public void AnimatedRotationMovesTheProcessedText()
    {
        var p = ProjectWithText(2, "TurnRight()", 80, 400);
        p.Timeline.Texts[0].Keyframes.Add(new OverlayKeyframe { Frame = 0, X = 80, Y = 400 });
        p.Timeline.Texts[0].Keyframes.Add(new OverlayKeyframe { Frame = 2, X = 100, Y = 380 });
        byte[] reference = Render(ProjectWithText(2, "last", 256, 256), "\r\nlast.TurnRight()");
        for (int frame = 0; frame < 3; frame++)
        {
            var pos = p.Timeline.Texts[0].PositionAt(frame);
            AssertTranslated(reference, Render(p, frame: frame), pos.X - 256, pos.Y - 256);
        }
    }

    private static void AssertTranslated(byte[] reference, byte[] actual, int dx, int dy)
    {
        for (int y = 0; y < 513; y++)
            for (int x = 0; x < 513; x++)
                for (int c = 0; c < 3; c++)
                {
                    int sx = x - dx, sy = y - dy;
                    byte expected = sx >= 0 && sx < 513 && sy >= 0 && sy < 513
                        ? reference[(sy * 513 + sx) * 4 + c] : (byte)0;
                    Assert.Equal(expected, actual[(y * 513 + x) * 4 + c]);
                }
    }
}
