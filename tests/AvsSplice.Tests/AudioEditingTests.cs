// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using AvsSplice.Core;
using AvsSplice.Core.Model;
using Xunit;

namespace AvsSplice.Tests;

public class AudioEditingTests
{
    private static Project ProjectWithAudio() => new()
    {
        Media = [new MediaItem
        {
            Id = "a", Kind = MediaKind.Audio,
            Info = new MediaInfo { DurationSeconds = 10, HasAudio = true },
        }],
    };

    [Fact]
    public void In_PreservesLengthAndPlacementUnlessSourceRunsOut()
    {
        var p = ProjectWithAudio(); // 300 frames
        var a = new AudioClip { MediaId = "a", Start = 50, In = 20, Out = 119 };
        Assert.True(Edits.SetAudioIn(p, a, 60));
        Assert.Equal((50, 60, 159, 100, 149), (a.Start, a.In, a.Out, a.Length, a.End));
        Assert.True(Edits.SetAudioIn(p, a, 10));
        Assert.Equal((50, 10, 109, 100, 149), (a.Start, a.In, a.Out, a.Length, a.End));

        a.In = 200;
        a.Out = 279;
        Assert.True(Edits.SetAudioIn(p, a, 250));
        Assert.Equal((250, 299, 50), (a.In, a.Out, a.Length));
        Assert.True(Edits.SetAudioIn(p, a, 100));
        Assert.Equal((100, 149, 50), (a.In, a.Out, a.Length));
    }

    [Fact]
    public void In_ClampsToCurrentOutAndSourceLastFrame_RejectsNegatives()
    {
        var p = ProjectWithAudio();
        var a = new AudioClip { MediaId = "a", Start = 50, In = 20, Out = 99 };
        Assert.True(Edits.SetAudioIn(p, a, int.MaxValue));
        Assert.Equal(99, a.In); // same upper bound as the segment inspector
        Assert.False(Edits.SetAudioIn(p, a, -1));
        Assert.Equal(99, a.In);
        a.Out = 1000; // invalid old project: source boundary still applies
        Assert.True(Edits.SetAudioIn(p, a, 999));
        Assert.Equal((299, 299, 1), (a.In, a.Out, a.Length));
    }

    [Fact]
    public void Length_ChangesOutAndProjectEndButKeepsStartAndIn()
    {
        var p = ProjectWithAudio();
        var a = new AudioClip { MediaId = "a", Start = 50, In = 20, Out = 99 };
        Assert.True(Edits.SetAudioLength(p, a, 120));
        Assert.Equal((50, 20, 139, 120, 169), (a.Start, a.In, a.Out, a.Length, a.End));
        Assert.False(Edits.SetAudioLength(p, a, 120));
        Assert.True(Edits.SetAudioLength(p, a, 1));
        Assert.Equal((50, 20, 20, 1, 50), (a.Start, a.In, a.Out, a.Length, a.End));
        Assert.False(Edits.SetAudioLength(p, a, 0));
        Assert.False(Edits.SetAudioLength(p, a, -1));
        Assert.Equal(1, a.Length);
    }

    [Fact]
    public void Length_ClampsToSourceRemainingAfterIn()
    {
        var p = ProjectWithAudio();
        var a = new AudioClip { MediaId = "a", Start = 50, In = 250, Out = 279 };
        Assert.True(Edits.SetAudioLength(p, a, int.MaxValue));
        Assert.Equal((50, 250, 299, 50), (a.Start, a.In, a.Out, a.Length));
        a.In = 299;
        Assert.False(Edits.SetAudioLength(p, a, 100));
        Assert.Equal(1, a.Length);
    }

    [Fact]
    public void Length_UnknownSourceCountDoesNotOverflowOut()
    {
        var p = new Project();
        var a = new AudioClip { In = 20, Out = 99 };
        Assert.True(Edits.SetAudioLength(p, a, int.MaxValue));
        Assert.Equal(int.MaxValue, a.Out);
        Assert.True(a.Length > 0);
    }

    // Both audio and overlays call this exact helper from the timeline; no mouse simulation.
    [Theory]
    [InlineData(true, 20, 100, 50, 80)]
    [InlineData(true, -100, 100, 30, 100)]
    [InlineData(true, 500, 100, 129, 1)]
    [InlineData(false, 20, 100, 30, 100)]
    [InlineData(false, -500, 100, 30, 1)]
    [InlineData(true, 0, 40, 90, 40)] // overlong: immediately enforce source limit
    [InlineData(false, 0, 40, 30, 40)]
    [InlineData(true, -500, int.MaxValue, 0, 130)]
    public void Trim_RespectsAvailableLength(bool left, int delta, int available, int start, int length)
    {
        Assert.Equal((start, length), Edits.TrimPinnedIn(30, 100, delta, left, available));
    }

    // Dragging a right edge also stops at the end of the video (maxEnd = its last frame).
    [Theory]
    [InlineData(100, int.MaxValue, 149, 120)] // grows up to the video's last frame
    [InlineData(20, int.MaxValue, 140, 111)]
    [InlineData(20, int.MaxValue, 100, 100)]  // already past the end: no further growth
    [InlineData(-50, int.MaxValue, 100, 50)]  // dragging back in still works
    [InlineData(20, 110, int.MaxValue, 110)]  // the source can still be the limit
    public void Trim_StopsTheEndAtTheEndOfTheVideo(int delta, int available, int maxEnd, int length)
    {
        Assert.Equal((30, length), Edits.TrimPinnedIn(30, 100, delta, false, available, maxEnd));
    }

    [Fact]
    public void Trim_TheStartEdgeIgnoresTheEndOfTheVideo()
    {
        // The start edge only shortens the item; the end stays where it was.
        Assert.Equal((50, 80), Edits.TrimPinnedIn(30, 100, 20, true, int.MaxValue, 100));
    }

    [Fact]
    public void Fps30To15_RescalesNonzeroInAndLengthIndependently()
    {
        var p = ProjectWithAudio();
        var a = new AudioClip { MediaId = "a", Start = 100, In = 20, Out = 200, FadeIn = 10, FadeOut = 20 };
        p.Timeline.Audio.Add(a);
        var s = p.Settings.Clone();
        s.Fps = new Rational(15, 1);
        Edits.ApplySettings(p, s);
        Assert.Equal((50, 10, 99, 90, 5, 10), (a.Start, a.In, a.Out, a.Length, a.FadeIn, a.FadeOut));
        Assert.Equal(139, a.End);
    }

    [Fact]
    public void TestProjectAudioRange_DoesNotGrowAt15Fps()
    {
        // vids/testproject.avsproj: audio-only.m4a, Start 516, In 20, Out 500.
        var p = ProjectWithAudio();
        p.Media[0].Info!.DurationSeconds = 17.368503;
        var a = new AudioClip { MediaId = "a", Start = 516, In = 20, Out = 500 };
        p.Timeline.Audio.Add(a);
        var s = p.Settings.Clone();
        s.Fps = new Rational(15, 1);
        Edits.ApplySettings(p, s);
        Assert.Equal((258, 10, 249, 240), (a.Start, a.In, a.Out, a.Length));
        Assert.True(s.Fps.SecondsFor(a.Length) <= 481.0 / 30);
    }

    [Fact]
    public void FpsChange_ClampsRoundedInToSourceAndKeepsOneFrame()
    {
        var p = ProjectWithAudio();
        p.Media[0].Info!.DurationSeconds = 0.1;
        var a = new AudioClip { MediaId = "a", In = 2, Out = 2 };
        p.Timeline.Audio.Add(a);
        var s = p.Settings.Clone();
        s.Fps = new Rational(1, 1);
        Edits.ApplySettings(p, s);
        Assert.Equal((0, 0, 1), (a.In, a.Out, a.Length));
    }
}
