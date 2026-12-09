// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using AvsSplice.App.Controls;
using AvsSplice.Core.Model;

namespace AvsSplice.Tests;

/// <summary>
/// Right-edge trims can freely span the initial viewport, even when zoomed far out. Only growth
/// beyond that fixed allowance is capped at 30 timeline seconds per real second, preventing
/// automatic zoom-out feedback without making an on-screen edge lag behind the pointer.
/// </summary>
public class TimelineTrimRateTests
{
    [Fact]
    public void TrimGrowth_IsAtMostThirtyContentSecondsPerRealSecond()
    {
        var fps30 = new Rational(30, 1);
        Assert.Equal(0, TimelineView.MaxTrimGrowthFrames(0, fps30));
        Assert.Equal(450, TimelineView.MaxTrimGrowthFrames(0.5, fps30));
        Assert.Equal(900, TimelineView.MaxTrimGrowthFrames(1, fps30));
        Assert.Equal(2700, TimelineView.MaxTrimGrowthFrames(3, fps30));
        Assert.Equal(900, TimelineView.MaxTrimGrowthFrames(0.5, new Rational(60, 1)));
        Assert.Equal(1798, TimelineView.MaxTrimGrowthFrames(2, new Rational(30000, 1001)));
    }

    [Theory]
    [InlineData(40)]
    [InlineData(1)]
    [InlineData(0.01)]
    [InlineData(0.0005)] // The minimum zoom: a small on-screen move can span hours.
    public void InitialViewportIsImmediatelyAvailableAtEveryZoom(double pixelsPerFrame)
    {
        const double width = 1200, grabX = 200;
        long visibleGrowth = (long)Math.Round((width - grabX) / pixelsPerFrame);
        long allowance = TimelineView.MaxTrimGrowthFrames(0, Rational.Fps30, visibleGrowth);
        foreach (double pointerX in new[] { grabX, 300, 600, 1000, width })
        {
            long desiredGrowth = (long)Math.Round((pointerX - grabX) / pixelsPerFrame);
            Assert.InRange(desiredGrowth, 0, allowance);
        }
        Assert.Equal(visibleGrowth, allowance);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5000)]
    [InlineData(2_000_000)]
    public void GrowthBeyondTheInitialViewportStillHasTheSameRate(long visibleGrowth)
    {
        var fps = Rational.Fps30;
        Assert.Equal(visibleGrowth, TimelineView.MaxTrimGrowthFrames(0, fps, visibleGrowth));
        Assert.Equal(visibleGrowth + 450, TimelineView.MaxTrimGrowthFrames(0.5, fps, visibleGrowth));
        Assert.Equal(visibleGrowth + 900, TimelineView.MaxTrimGrowthFrames(1, fps, visibleGrowth));
        Assert.Equal(visibleGrowth + 2700, TimelineView.MaxTrimGrowthFrames(3, fps, visibleGrowth));
        Assert.Equal(visibleGrowth + 900, TimelineView.MaxTrimGrowthFrames(0.5, new Rational(60, 1), visibleGrowth));
    }

    [Fact]
    public void FixedVisibleAllowanceDoesNotCompoundWithRepeatedGrowth()
    {
        const long initialVisibleGrowth = 2_000_000;
        long previous = TimelineView.MaxTrimGrowthFrames(0, Rational.Fps30, initialVisibleGrowth);
        for (int seconds = 1; seconds <= 10; seconds++)
        {
            long next = TimelineView.MaxTrimGrowthFrames(seconds, Rational.Fps30, initialVisibleGrowth);
            Assert.Equal(900, next - previous);
            previous = next;
        }
    }

    [Fact]
    public void InvalidElapsedTimePreservesTheVisibleAllowance()
    {
        Assert.Equal(5000, TimelineView.MaxTrimGrowthFrames(-1, Rational.Fps30, 5000));
        Assert.Equal(5000, TimelineView.MaxTrimGrowthFrames(double.NaN, Rational.Fps30, 5000));
        Assert.Equal(900, TimelineView.MaxTrimGrowthFrames(1, Rational.Fps30, -5000));
    }

    [Fact]
    public void NegativeElapsedTime_AddsNothing()
    {
        Assert.Equal(0, TimelineView.MaxTrimGrowthFrames(-1, new Rational(30, 1)));
        Assert.Equal(0, TimelineView.MaxTrimGrowthFrames(double.NaN, new Rational(30, 1)));
    }

    [Fact]
    public void InvalidFrameRate_FallsBackToThirty()
    {
        Assert.Equal(900, TimelineView.MaxTrimGrowthFrames(1, default));
    }
}
