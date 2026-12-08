// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Windows;
using AvsSplice.App.Preview;

namespace AvsSplice.Tests;

/// <summary>
/// Preview snapping is pure geometry in front of the drag code. Per axis: frame edge first,
/// then the frame centre, then the drag's start position (within twice the threshold).
/// </summary>
public class PreviewSnapTests
{
    [Fact]
    public void SnapsLeftAndTopEdgesToTheFrame()
    {
        var snap = PreviewSnap.SnapMove(new Rect(2, 3, 100, 50), 2, 3, 2, 3, 640, 360, 4);

        Assert.Equal(-2, snap.Dx);
        Assert.Equal(-3, snap.Dy);
        Assert.Equal(0, snap.GuideX);
        Assert.Equal(0, snap.GuideY);
    }

    [Fact]
    public void SnapsRightAndBottomEdgesToTheFrame()
    {
        var snap = PreviewSnap.SnapMove(new Rect(538, 312, 100, 50), 538, 312, 538, 312, 640, 360, 4);

        Assert.Equal(2, snap.Dx);
        Assert.Equal(-2, snap.Dy);
        Assert.Equal(640, snap.GuideX);
        Assert.Equal(360, snap.GuideY);
    }

    [Fact]
    public void SnapsBoxCentresToTheFrameCentre()
    {
        var snap = PreviewSnap.SnapMove(new Rect(268, 152, 100, 50), 268, 152, 268, 152, 640, 360, 4);

        Assert.Equal(2, snap.Dx);
        Assert.Equal(3, snap.Dy);
        Assert.Equal(320, snap.GuideX);
        Assert.Equal(180, snap.GuideY);
    }

    [Fact]
    public void SnapsToTheFrameEdgeAndCentreOnDifferentAxes()
    {
        // Mid-left: left edge to the frame's left edge, box centre to the frame's vertical centre.
        var snap = PreviewSnap.SnapMove(new Rect(2, 152, 100, 50), 2, 152, 2, 152, 640, 360, 4);

        Assert.Equal(-2, snap.Dx);
        Assert.Equal(3, snap.Dy);
        Assert.Equal(0, snap.GuideX);
        Assert.Equal(180, snap.GuideY);
    }

    [Fact]
    public void SnapsBothEdgesAtAFrameCorner()
    {
        var snap = PreviewSnap.SnapMove(new Rect(536, 2, 100, 50), 536, 2, 536, 2, 640, 360, 4);

        Assert.Equal(4, snap.Dx);
        Assert.Equal(-2, snap.Dy);
        Assert.Equal(640, snap.GuideX);
        Assert.Equal(0, snap.GuideY);
    }

    [Fact]
    public void EdgesWinOverTheCentreEvenWhenTheCentreIsCloser()
    {
        // Left/right edges are 4 px from the frame edges; the centre is exactly on the centre line.
        var snap = PreviewSnap.SnapMove(new Rect(4, 100, 632, 50), 4, 100, 4, 100, 640, 360, 4);

        Assert.Equal(-4, snap.Dx);
        Assert.Equal(0, snap.GuideX);
    }

    [Fact]
    public void CentreWinsOverTheStartPosition()
    {
        // The centre is exactly on the frame centre; the model position is 2 px from its start.
        var snap = PreviewSnap.SnapMove(new Rect(270, 100, 100, 50), 270, 100, 268, 100, 640, 360, 4);

        Assert.Equal(0, snap.Dx);
        Assert.Equal(320, snap.GuideX);
        Assert.Equal(100, snap.GuideY);
    }

    [Fact]
    public void FallsBackToTheStartPositionWithinTheThreshold()
    {
        var snap = PreviewSnap.SnapMove(new Rect(102, 103, 100, 50), 102, 103, 100, 100, 640, 360, 4);

        Assert.Equal(-2, snap.Dx);
        Assert.Equal(-3, snap.Dy);
        Assert.Equal(100, snap.GuideX);
        Assert.Equal(100, snap.GuideY);
    }

    [Fact]
    public void StartPositionSnapIsMoreTolerantThanFrameGuides()
    {
        // The model position is 8 px from its start: still held, with a guide at the start.
        var snap = PreviewSnap.SnapMove(new Rect(108, 108, 100, 50), 108, 108, 100, 100, 640, 360, 4);

        Assert.Equal(-8, snap.Dx);
        Assert.Equal(-8, snap.Dy);
        Assert.Equal(100, snap.GuideX);
        Assert.Equal(100, snap.GuideY);
    }

    [Fact]
    public void ReleasesTheStartPositionOnceThePointerMovesFurther()
    {
        var snap = PreviewSnap.SnapMove(new Rect(109, 109, 100, 50), 109, 109, 100, 100, 640, 360, 4);

        Assert.Equal(0, snap.Dx);
        Assert.Equal(0, snap.Dy);
        Assert.Null(snap.GuideX);
        Assert.Null(snap.GuideY);
    }

    [Fact]
    public void ThresholdIsInclusiveAndIndependentPerAxis()
    {
        // The left edge is exactly 4 px from the frame; the top edge is 5 px away.
        var snap = PreviewSnap.SnapMove(new Rect(4, 5, 100, 50), 4, 5, 4, 100, 640, 360, 4);

        Assert.Equal(-4, snap.Dx);
        Assert.Equal(0, snap.Dy);
        Assert.Equal(0, snap.GuideX);
        Assert.Null(snap.GuideY);
    }

    [Fact]
    public void DoesNotSnapAnEdgeToTheCentreLine()
    {
        // The left edge sits on the centre line, but the box centre is 50 px away.
        var snap = PreviewSnap.SnapMove(new Rect(320, 100, 100, 50), 320, 100, 100, 100, 640, 360, 4);

        Assert.Equal(0, snap.Dx);
        Assert.Null(snap.GuideX);
    }

    [Fact]
    public void OddFrameDimensionsUseTheRealCentre()
    {
        // A 10x10 box at (315, 175) has its centre half a pixel from the 641x361 frame centre.
        var snap = PreviewSnap.SnapMove(new Rect(315, 175, 10, 10), 315, 175, 315, 175, 641, 361, 4);

        Assert.Equal(0.5, snap.Dx);
        Assert.Equal(0.5, snap.Dy);
        Assert.Equal(320.5, snap.GuideX);
        Assert.Equal(180.5, snap.GuideY);
    }

    [Fact]
    public void ZeroSizeBoundsSnapLikeAPoint()
    {
        var snap = PreviewSnap.SnapMove(new Rect(0, 0, 0, 0), 0, 0, 0, 0, 640, 360, 4);

        Assert.Equal(0, snap.Dx);
        Assert.Equal(0, snap.Dy);
        Assert.Equal(0, snap.GuideX);
        Assert.Equal(0, snap.GuideY);
    }

    [Fact]
    public void NegativeThresholdOrEmptyFrameDoesNotSnap()
    {
        var negative = PreviewSnap.SnapMove(new Rect(0, 0, 10, 10), 0, 0, 0, 0, 640, 360, -1);
        Assert.Equal(0, negative.Dx);
        Assert.Equal(0, negative.Dy);
        Assert.Null(negative.GuideX);
        Assert.Null(negative.GuideY);

        var empty = PreviewSnap.SnapMove(new Rect(0, 0, 10, 10), 0, 0, 0, 0, 0, 0, 4);
        Assert.Equal(0, empty.Dx);
        Assert.Equal(0, empty.Dy);
        Assert.Null(empty.GuideX);
        Assert.Null(empty.GuideY);
    }
}
