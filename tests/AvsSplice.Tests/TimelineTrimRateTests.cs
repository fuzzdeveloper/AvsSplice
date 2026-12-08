// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using AvsSplice.App.Controls;
using AvsSplice.Core.Model;

namespace AvsSplice.Tests;

/// <summary>
/// The timeline's trim growth cap: every right-edge trim may grow by at most 30 timeline seconds
/// per real second of dragging. That keeps media, empty clips, overlays and text consistent and
/// stops the automatic zoom-out feedback from letting a short drag add days of content.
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
