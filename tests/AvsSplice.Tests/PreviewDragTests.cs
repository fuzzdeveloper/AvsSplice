// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Reflection;
using System.Windows;
using AvsSplice.App;
using AvsSplice.App.Controls;
using AvsSplice.App.Preview;
using AvsSplice.Core.Model;

namespace AvsSplice.Tests;

public class PreviewDragTests
{
    [Theory]
    [InlineData(7, 8, 0)]
    [InlineData(8, 320, 0)]
    [InlineData(9, 632, 0)]
    [InlineData(4, 8, 180)]
    [InlineData(5, 320, 180)]
    [InlineData(6, 632, 180)]
    [InlineData(1, 8, 358)]
    [InlineData(2, 320, 358)]
    [InlineData(3, 632, 358)]
    public void DefaultTextAnchor_MatchesAviSynthAlignment(int align, double x, double y)
    {
        var text = new TextItem { Align = align };
        Assert.Equal(new Point(x, y), TextBoundsMeasurer.DefaultAnchor(text, 640, 360));
    }

    [Fact]
    public void DefaultTextAnchor_UsesExplicitCoordinatesIndependently()
    {
        var text = new TextItem { Align = 7, X = 100, Y = null };
        Assert.Equal(new Point(100, 0), TextBoundsMeasurer.DefaultAnchor(text, 640, 360));

        text.X = null;
        text.Y = 50;
        Assert.Equal(new Point(8, 50), TextBoundsMeasurer.DefaultAnchor(text, 640, 360));
    }

    [Fact]
    public void TextBounds_MeasuredThroughSubtitle()
    {
        using var measurer = new TextBoundsMeasurer();
        var text = new TextItem { Text = "Hello", Font = "Arial", Size = 72, Bold = true, Align = 7, X = 100, Y = 100 };

        var bounds = measurer.Measure(text, 640, 360);

        Assert.NotNull(bounds);
        var b = bounds.Value;
        Assert.InRange(b.Left, 100, 115);
        Assert.InRange(b.Top, 100, 125);
        Assert.True(b.Width > 100);
        Assert.True(b.Height > 30);
        Assert.True(b.Right < 640 && b.Bottom < 360);
    }

    [Fact]
    public void TextBounds_MultilineWithOutlineAndQuotes()
    {
        using var measurer = new TextBoundsMeasurer();
        var text = new TextItem
        {
            Text = "Say \"hi\"\nsecond line", Font = "Arial", Size = 40, Bold = true,
            Align = 5, HaloColor = 0x000000,
        };

        var bounds = measurer.Measure(text, 640, 360);

        Assert.NotNull(bounds);
        Assert.True(bounds.Value.Width > 40);
        Assert.True(bounds.Value.Height > 40);
    }

    [Fact]
    public void TextBounds_ExplicitDefaultAnchorRendersTheSamePosition()
    {
        using var measurer = new TextBoundsMeasurer();
        var implicitPosition = new TextItem { Text = "Hello", Font = "Arial", Size = 72, Bold = true, Align = 7 };
        var anchor = TextBoundsMeasurer.DefaultAnchor(implicitPosition, 640, 360);
        var explicitPosition = new TextItem
        {
            Text = "Hello", Font = "Arial", Size = 72, Bold = true, Align = 7, X = anchor.X, Y = anchor.Y,
        };

        Assert.Equal(measurer.Measure(implicitPosition, 640, 360), measurer.Measure(explicitPosition, 640, 360));
    }

    [Fact]
    public void TextBounds_LargerThanFrameIsClippedToTheVisiblePicture()
    {
        using var measurer = new TextBoundsMeasurer();
        var wide = new TextItem
        {
            Text = new string('W', 200), Font = "Arial", Size = 72, Bold = true, Align = 7, X = 100, Y = 100,
        };
        var high = new TextItem
        {
            Text = "H", Font = "Arial", Size = 500, Bold = true, Align = 7, X = 8, Y = 0,
        };

        var wideBounds = measurer.Measure(wide, 640, 360);
        var highBounds = measurer.Measure(high, 640, 360);

        Assert.NotNull(wideBounds);
        Assert.InRange(wideBounds.Value.Left, 95, 115);
        Assert.InRange(wideBounds.Value.X + wideBounds.Value.Width - 1, 635, 639);
        Assert.NotNull(highBounds);
        Assert.InRange(highBounds.Value.Y + highBounds.Value.Height - 1, 355, 359);
    }

    // ---- Motion node click priority (no mouse simulation) ---------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MotionNodesAtCurrentPositionCannotSeekEvenOnAnotherFrame(bool text)
    {
        IPositionMotion item = text ? new TextItem() : new OverlayItem();
        item.Start = 100; item.Length = 30;
        item.Keyframes =
        [
            new OverlayKeyframe { Frame = 0, X = 10, Y = 20 },
            new OverlayKeyframe { Frame = 10, X = 110, Y = 70 },
            new OverlayKeyframe { Frame = 20, X = 110, Y = 70 },
        ];
        var method = typeof(MainWindow).GetMethod("MotionPath", BindingFlags.Static | BindingFlags.NonPublic)!;
        List<PreviewKeyframeNode> Nodes(int frame)
        {
            var result = ((List<Point>? Path, List<PreviewKeyframeNode>? Nodes))
                method.Invoke(null, [item, frame, text ? 0 : 40, text ? 0 : 30])!;
            return result.Nodes!;
        }

        // Holding after the final keyframe: both coincident markers are pass-through.
        var held = Nodes(125);
        Assert.True(held[0].CanSeek);
        Assert.False(held[1].CanSeek);
        Assert.False(held[2].CanSeek);
        Assert.All(held, node => Assert.False(node.Current));
        Assert.Null(PreviewPanel.FindKeyframeNode(held, held[2].Position, 1, 0, 0, forSeek: true));
        Assert.NotNull(PreviewPanel.FindKeyframeNode(held, held[2].Position, 1, 0, 0, forSeek: false));

        // The same rule applies at an actual keyframe, and to the initial automatic seed.
        var atKey = Nodes(110);
        Assert.True(atKey[1].Current);
        Assert.False(atKey[1].CanSeek);
        Assert.False(atKey[2].CanSeek);
        Assert.False(Nodes(100)[0].CanSeek);

        // While moving between distinct positions, their markers remain navigation targets.
        Assert.All(Nodes(105), node => Assert.True(node.CanSeek));
    }

    [Theory]
    [InlineData(0.25)]
    [InlineData(1.0)]
    [InlineData(2.0)]
    public void NodeHitTestingKeepsDeleteAndOtherNodesAvailableAtEveryZoom(double scale)
    {
        var stationary = new PreviewKeyframeNode(10, new Point(100, 100), false, CanSeek: false);
        var other = new PreviewKeyframeNode(20, new Point(200, 200), false);
        var nodes = new[] { stationary, other };
        const double ox = 13, oy = 27;
        Point Screen(Point p) => new(ox + p.X * scale + 3, oy + p.Y * scale);
        Assert.Null(PreviewPanel.FindKeyframeNode(nodes, Screen(stationary.Position), scale, ox, oy, forSeek: true));
        Assert.Same(stationary, PreviewPanel.FindKeyframeNode(nodes, Screen(stationary.Position), scale, ox, oy, forSeek: false));
        Assert.Same(other, PreviewPanel.FindKeyframeNode(nodes, Screen(other.Position), scale, ox, oy, forSeek: true));
        Assert.Same(other, PreviewPanel.FindKeyframeNode(nodes, Screen(other.Position), scale, ox, oy, forSeek: false));
    }

    // ---- Overlay resize grips ----------------------------------------------------------------

    [Fact]
    public void Resize_SouthEastKeepsTopLeftAndGrows()
    {
        var r = PreviewResize.Resize(new Rect(100, 50, 200, 100), PreviewResizeHandle.SouthEast,
            new Point(400, 300), keepAspect: false);
        Assert.Equal(new Rect(100, 50, 300, 250), r);
    }

    [Fact]
    public void Resize_NorthWestKeepsBottomRightAndMovesOrigin()
    {
        var r = PreviewResize.Resize(new Rect(100, 50, 200, 100), PreviewResizeHandle.NorthWest,
            new Point(150, 80), keepAspect: false);
        Assert.Equal(new Rect(150, 80, 150, 70), r);
    }

    [Theory]
    [InlineData(PreviewResizeHandle.North, 100, 60, 200, 90)]   // bottom fixed, top follows
    [InlineData(PreviewResizeHandle.South, 100, 50, 200, 200)]  // top fixed
    [InlineData(PreviewResizeHandle.West, 140, 50, 160, 100)]   // right fixed
    [InlineData(PreviewResizeHandle.East, 100, 50, 160, 100)]   // left fixed
    public void Resize_EdgeGripsOnlyChangeOneDimension(PreviewResizeHandle handle, double x, double y, double w, double h)
    {
        var start = new Rect(100, 50, 200, 100);
        var pointer = handle switch
        {
            PreviewResizeHandle.North => new Point(999, 60),
            PreviewResizeHandle.South => new Point(999, 250),
            PreviewResizeHandle.West => new Point(140, 999),
            _ => new Point(260, 999),
        };

        var r = PreviewResize.Resize(start, handle, pointer, keepAspect: false);

        Assert.Equal(new Rect(x, y, w, h), r);
    }

    [Fact]
    public void Resize_StopsAtMinimumSizeInsteadOfFlipping()
    {
        var r = PreviewResize.Resize(new Rect(100, 50, 200, 100), PreviewResizeHandle.NorthWest,
            new Point(400, 300), keepAspect: false);
        Assert.Equal(new Rect(299, 149, PreviewResize.MinimumSize, PreviewResize.MinimumSize), r);
    }

    [Fact]
    public void Resize_KeepAspectKeepsTheStartingAspectRatio()
    {
        var start = new Rect(0, 0, 200, 100); // 2:1

        var wide = PreviewResize.Resize(start, PreviewResizeHandle.SouthEast, new Point(300, 100), keepAspect: true);
        var tall = PreviewResize.Resize(start, PreviewResizeHandle.SouthEast, new Point(100, 100), keepAspect: true);

        Assert.Equal(new Rect(0, 0, 200, 100), wide);
        Assert.Equal(new Rect(0, 0, 100, 50), tall);
    }

    [Fact]
    public void Resize_KeepAspectFromNorthWestKeepsBottomRightFixed()
    {
        var r = PreviewResize.Resize(new Rect(100, 100, 200, 100), PreviewResizeHandle.NorthWest,
            new Point(200, 100), keepAspect: true);
        Assert.Equal(new Rect(200, 150, 100, 50), r);
    }

    [Fact]
    public void Resize_RoundsToWholePixels()
    {
        var r = PreviewResize.Resize(new Rect(0, 0, 100, 100), PreviewResizeHandle.SouthEast,
            new Point(100.6, 50.4), keepAspect: false);
        Assert.Equal(new Rect(0, 0, 101, 50), r);
    }

    [Fact]
    public void Resize_NoGripLeavesTheBoxAlone()
    {
        var start = new Rect(10, 20, 30, 40);
        Assert.Equal(start, PreviewResize.Resize(start, PreviewResizeHandle.None, new Point(500, 500), false));
    }

    [Fact]
    public void TextBounds_ExplicitDefaultAnchorWorksWithOddDimensions()
    {
        using var measurer = new TextBoundsMeasurer();
        var implicitPosition = new TextItem { Text = "Hello", Font = "Arial", Size = 72, Bold = true, Align = 8 };
        var anchor = TextBoundsMeasurer.DefaultAnchor(implicitPosition, 641, 361);
        var explicitPosition = new TextItem
        {
            Text = "Hello", Font = "Arial", Size = 72, Bold = true, Align = 8, X = anchor.X, Y = anchor.Y,
        };

        Assert.Equal(measurer.Measure(implicitPosition, 641, 361), measurer.Measure(explicitPosition, 641, 361));
    }
}
