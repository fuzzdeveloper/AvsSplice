// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using AvsSplice.App;
using AvsSplice.Core.Model;

namespace AvsSplice.Tests;

public class GroupNavigationTests
{
    [Theory]
    [InlineData(0, 60, 140)]
    [InlineData(20, 60, 120)]
    [InlineData(20, 0, 80)]
    [InlineData(20, 999, 159)]
    public void ClosingFollowsContentAndClampsToParentTrim(int trimIn, int local, int expected)
    {
        var clip = new Segment { GroupId = "g1", In = trimIn, Out = 99 };
        Assert.Equal(expected, GroupNavigation.ToParent(clip, 80, local, 80));
    }

    [Theory]
    [InlineData(2, 1, 110, 40)]
    [InlineData(2, 1, 0, 20)]
    [InlineData(2, 1, 999, 118)]
    [InlineData(0.5, 1, 150, 45)]
    [InlineData(2, 3, 210, 40)]
    public void OpeningAccountsForTrimSpeedLoopsAndClipBounds(double speed, int loops, int parent, int expected)
    {
        var clip = new Segment { In = 20, Out = 119, Speed = speed, Loops = loops };
        Assert.Equal(expected, GroupNavigation.ToLocal(clip, 100, parent, 200));
    }

    [Theory]
    [InlineData(2, 1, 110, 40, 110)]
    [InlineData(2, 1, 110, 60, 120)]
    [InlineData(2, 3, 210, 60, 220)]
    [InlineData(0.5, 1, 151, 45, 151)]
    [InlineData(0.5, 1, 151, 60, 180)]
    public void ClosingMapsSpeedAndKeepsTheOriginalLoop(double speed, int loops, int previous, int local, int expected)
    {
        var clip = new Segment { In = 20, Out = 119, Speed = speed, Loops = loops };
        Assert.Equal(expected, GroupNavigation.ToParent(clip, 100, local, previous));
    }

    [Fact]
    public void BreadcrumbMapsThroughEveryParent()
    {
        var outer = new Segment { In = 30, Out = 229 };
        var inner = new Segment { In = 10, Out = 109 };
        int inOuter = GroupNavigation.ToParent(inner, 50, 80, 50);
        int inProject = GroupNavigation.ToParent(outer, 200, inOuter, 200);
        Assert.Equal(120, inOuter);
        Assert.Equal(290, inProject);
    }

    [Fact]
    public void EmptyContentClampsToZero()
    {
        var clip = new Segment { In = 20, Out = 119 };
        Assert.Equal(0, GroupNavigation.ToLocal(clip, 100, 150, 0));
    }
}
