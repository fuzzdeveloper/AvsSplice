using System.Reflection;
using System.Windows.Media;
using AvsSplice.App.Controls;
using AvsSplice.Core.Model;

namespace AvsSplice.Tests;

/// <summary>
/// Video-lane bars are coloured per media item. Media ids are sequential ("m1", "m2", …), and
/// the original polynomial hash mapped those to neighbouring hues, so different clips looked
/// identical (user report). The colour must therefore be well separated for consecutive ids.
/// </summary>
public class TimelineColoursTests
{
    [Fact]
    public void ConsecutiveVideosGetWellSeparatedBarColours()
    {
        var colours = Enumerable.Range(1, 8).Select(i => Colour($"m{i}", MediaKind.Video)).ToList();
        for (int i = 0; i < colours.Count; i++)
            for (int j = i + 1; j < colours.Count; j++)
                Assert.True(RgbDistance(colours[i], colours[j]) > 20,
                    $"m{i + 1} and m{j + 1} are too similar: {colours[i]} vs {colours[j]}");
    }

    [Fact]
    public void ImagesAreLighterThanVideosOfTheSameMedia()
    {
        for (int i = 1; i <= 8; i++)
        {
            var video = Colour($"m{i}", MediaKind.Video);
            var image = Colour($"m{i}", MediaKind.Image);
            Assert.True(Luma(image) > Luma(video) + 20, $"m{i}: image {image} is not lighter than video {video}");
        }
    }

    [Fact]
    public void TheSameMediaAlwaysGetsTheSameColour()
    {
        var first = Colour("m7", MediaKind.Video);
        var second = Colour("m7", MediaKind.Video);
        Assert.Equal(first, second);
        Assert.NotEqual(Colour("m7", MediaKind.Video), Colour("m8", MediaKind.Video));
    }

    [Fact]
    public void NonSequentialIdsStillGetAColour()
    {
        // Hand-edited and older projects may not use the "prefix + number" id form.
        var a = Colour("clip_a", MediaKind.Video);
        var b = Colour("clip_b", MediaKind.Video);
        Assert.NotEqual(a, b);
    }

    private static Color Colour(string id, MediaKind kind)
    {
        var method = typeof(TimelineView).GetMethod("SegmentBrush", BindingFlags.Static | BindingFlags.NonPublic)!;
        return ((SolidColorBrush)method.Invoke(null, [id, kind])!).Color;
    }

    private static double RgbDistance(Color a, Color b) =>
        Math.Sqrt(Math.Pow(a.R - b.R, 2) + Math.Pow(a.G - b.G, 2) + Math.Pow(a.B - b.B, 2));

    private static double Luma(Color c) => 0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B;
}
