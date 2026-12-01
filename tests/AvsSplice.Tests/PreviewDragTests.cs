using System.Windows;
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
    public void Resize_ShiftKeepsTheStartingAspectRatio()
    {
        var start = new Rect(0, 0, 200, 100); // 2:1

        var wide = PreviewResize.Resize(start, PreviewResizeHandle.SouthEast, new Point(300, 100), keepAspect: true);
        var tall = PreviewResize.Resize(start, PreviewResizeHandle.SouthEast, new Point(100, 100), keepAspect: true);

        Assert.Equal(new Rect(0, 0, 200, 100), wide);
        Assert.Equal(new Rect(0, 0, 100, 50), tall);
    }

    [Fact]
    public void Resize_ShiftFromNorthWestKeepsBottomRightFixed()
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
