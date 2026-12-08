// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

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

    [Fact]
    public void AGroupWithOnlyANestedEmptyGroupUsesTheDefaultColour()
    {
        // g1 has only a blank clip and g2 has only g1, so neither has a media colour.
        var project = NestedEmptyGroupProject(realMediaAfterChild: false);
        Assert.Equal(DefaultGroupColour(), GroupColour(project, "g2"));
    }

    [Fact]
    public void AGroupSkipsANestedGroupThatHasOnlyEmptyClips()
    {
        // The parent's first item is a group that itself has only a blank clip; the parent must
        // take the colour of the next real video instead of falling back to the default.
        var project = NestedEmptyGroupProject(realMediaAfterChild: true);
        Assert.Equal(Colour("m1", MediaKind.Video), GroupColour(project, "g2"));
    }

    [Fact]
    public void AGroupStillTakesTheColourOfMediaInsideANestedGroup()
    {
        var project = NestedEmptyGroupProject(realMediaAfterChild: false);
        project.Groups.Single(g => g.Id == "g1").Content.Main.Add(
            new Segment { Id = "s9", MediaId = "m1" });
        Assert.Equal(Colour("m1", MediaKind.Video), GroupColour(project, "g2"));
    }

    /// <summary>g1 contains only a blank clip; g2 starts with a clip for g1, optionally followed by m1.</summary>
    private static Project NestedEmptyGroupProject(bool realMediaAfterChild)
    {
        var project = new Project();
        project.Media.Add(new MediaItem { Id = "m1", Path = @"D:/a.mp4", Kind = MediaKind.Video });
        project.Groups.Add(new Group
        {
            Id = "g1",
            Content = new Timeline { Main = [new Segment { Id = "s1", EmptyColor = 0x000000 }] },
        });
        var parent = new Group
        {
            Id = "g2",
            Content = new Timeline { Main = [new Segment { Id = "s2", GroupId = "g1" }] },
        };
        if (realMediaAfterChild) parent.Content.Main.Add(new Segment { Id = "s3", MediaId = "m1" });
        project.Groups.Add(parent);
        // A main-track clip draws the group, so the colour lookup has something to resolve.
        project.Timeline.Main.Add(new Segment { Id = "s4", GroupId = "g2" });
        return project;
    }

    /// <summary>The colour the group's clip draws with (the default group colour when it has no media).</summary>
    private static Color GroupColour(Project project, string groupId) =>
        OnSta(() =>
        {
            var view = new TimelineView { Project = project };
            var clip = project.Timeline.Main.First(s => s.GroupId == groupId);
            var method = typeof(TimelineView).GetMethod("GroupBrushFor", BindingFlags.Instance | BindingFlags.NonPublic)!;
            return ((SolidColorBrush)method.Invoke(view, [clip])!).Color;
        });

    /// <summary>The colour a group clip falls back to when it holds no real media.</summary>
    private static Color DefaultGroupColour() => OnSta(() =>
    {
        var field = typeof(TimelineView).GetField("GroupBrush", BindingFlags.Static | BindingFlags.NonPublic)!;
        return ((SolidColorBrush)field.GetValue(null)!).Color;
    });

    /// <summary>WPF needs STA: the timeline control is a <see cref="FrameworkElement"/>.</summary>
    private static T OnSta<T>(Func<T> func)
    {
        T result = default!;
        Exception? error = null;
        var thread = new Thread(() => { try { result = func(); } catch (Exception ex) { error = ex; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)), "STA test timed out");
        if (error != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
        return result;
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
