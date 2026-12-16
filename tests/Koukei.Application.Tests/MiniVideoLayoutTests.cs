using Koukei.UI.Helpers;

namespace Koukei.Application.Tests;

public sealed class MiniVideoLayoutTests
{
    private static readonly MiniVideoBounds Workspace = new(40, 24, 1000, 700);

    [Theory]
    [InlineData((int)MiniVideoCorner.TopLeft)]
    [InlineData((int)MiniVideoCorner.TopRight)]
    [InlineData((int)MiniVideoCorner.BottomLeft)]
    [InlineData((int)MiniVideoCorner.BottomRight)]
    public void FitAnchorsToTheRequestedCornerOfAnOffsetWorkspace(int cornerValue)
    {
        var corner = (MiniVideoCorner)cornerValue;
        var result = MiniVideoLayout.Fit(Workspace, 16d / 9, 352, corner);

        Assert.False(result.IsControlStrip);
        AssertClose(352, result.Bounds.Width);
        AssertClose(198, result.Bounds.Height);
        AssertAtCorner(result.Bounds, Workspace, corner);
    }

    [Theory]
    [InlineData(9d / 16, 352, 198, 352)]
    [InlineData(9d / 16, 240, 135, 240)]
    [InlineData(32d / 9, 352, 352, 99)]
    public void PortraitAndUltrawidePicturesKeepTheirSourceAspectRatio(
        double aspectRatio, double longEdge, double width, double height)
    {
        var result = MiniVideoLayout.Fit(Workspace, aspectRatio, longEdge, MiniVideoCorner.BottomRight);

        Assert.False(result.IsControlStrip);
        AssertClose(width, result.Bounds.Width);
        AssertClose(height, result.Bounds.Height);
        AssertInside(result.Bounds, Workspace);
    }

    [Fact]
    public void MissingOrInvalidAspectRatioUsesTheSameSixteenByNineDefault()
    {
        var expected = MiniVideoLayout.Fit(Workspace, 16d / 9, 352, MiniVideoCorner.TopRight);

        foreach (double ratio in new[] { 0d, -1d, double.NaN, double.PositiveInfinity, double.NegativeInfinity })
        {
            var result = MiniVideoLayout.Fit(Workspace, ratio, 352, MiniVideoCorner.TopRight);
            Assert.Equal(expected, result);
        }
    }

    [Fact]
    public void MissingOrInvalidPreferredSizeUsesTheDefaultLongEdge()
    {
        var expected = MiniVideoLayout.Fit(Workspace, 16d / 9, 352, MiniVideoCorner.BottomLeft);

        foreach (double size in new[] { 0d, -1d, double.NaN, double.PositiveInfinity, double.NegativeInfinity })
            Assert.Equal(expected, MiniVideoLayout.Fit(Workspace, 16d / 9, size, MiniVideoCorner.BottomLeft));
    }

    [Fact]
    public void FitShrinksAnOversizedPictureWithinTheAvailableAreaWithoutDistortingIt()
    {
        var available = new MiniVideoBounds(40, 30, 300, 160);
        var result = MiniVideoLayout.Fit(available, 16d / 9, 800, MiniVideoCorner.BottomRight);

        Assert.False(result.IsControlStrip);
        AssertInside(result.Bounds, available);
        AssertClose(16d / 9, result.Bounds.Width / result.Bounds.Height);
        AssertClose(160, result.Bounds.Height);
        AssertAtCorner(result.Bounds, available, MiniVideoCorner.BottomRight);
    }

    [Fact]
    public void AnExtremePictureRatioFallsBackToAnOperableControlStrip()
    {
        var result = MiniVideoLayout.Fit(Workspace, 1d / 10, 352, MiniVideoCorner.BottomRight);

        Assert.True(result.IsControlStrip);
        Assert.InRange(result.Bounds.Width, 160, Workspace.Width);
        AssertClose(48, result.Bounds.Height);
        AssertInside(result.Bounds, Workspace);
        AssertAtCorner(result.Bounds, Workspace, MiniVideoCorner.BottomRight);
    }

    [Theory]
    [InlineData(64, 30)]
    [InlineData(1, 1)]
    [InlineData(0, 0)]
    public void TinyWorkspacesKeepTheControlStripInsideTheActualAvailableArea(double width, double height)
    {
        var available = new MiniVideoBounds(17, 23, width, height);
        var result = MiniVideoLayout.Fit(available, 16d / 9, 352, MiniVideoCorner.BottomRight);

        Assert.True(result.IsControlStrip);
        AssertInside(result.Bounds, available);
        AssertFinite(result.Bounds);
    }

    [Fact]
    public void DraggingWithoutAResizeHandleLeavesThePictureInPlace()
    {
        var start = MiniVideoLayout.Fit(Workspace, 16d / 9, 352, MiniVideoCorner.BottomRight);
        var longEdge = MiniVideoLayout.ResizeLongEdge(start.Bounds, MiniVideoResizeEdges.None, -800, -600);

        Assert.Equal(start, MiniVideoLayout.Fit(Workspace, 16d / 9, longEdge, MiniVideoCorner.BottomRight));
    }

    [Theory]
    [InlineData((int)(MiniVideoResizeEdges.Right | MiniVideoResizeEdges.Bottom), 80, 45, (int)MiniVideoCorner.TopLeft)]
    [InlineData((int)(MiniVideoResizeEdges.Left | MiniVideoResizeEdges.Bottom), -80, 45, (int)MiniVideoCorner.TopRight)]
    [InlineData((int)(MiniVideoResizeEdges.Right | MiniVideoResizeEdges.Top), 80, -45, (int)MiniVideoCorner.BottomLeft)]
    [InlineData((int)(MiniVideoResizeEdges.Left | MiniVideoResizeEdges.Top), -80, -45, (int)MiniVideoCorner.BottomRight)]
    [InlineData((int)MiniVideoResizeEdges.Left, -80, 100, (int)MiniVideoCorner.BottomRight)]
    [InlineData((int)MiniVideoResizeEdges.Right, 80, -100, (int)MiniVideoCorner.TopLeft)]
    [InlineData((int)MiniVideoResizeEdges.Top, 100, -45, (int)MiniVideoCorner.BottomLeft)]
    [InlineData((int)MiniVideoResizeEdges.Bottom, -100, 45, (int)MiniVideoCorner.TopRight)]
    public void EdgeAndCornerHandlesEnlargeThePictureAtTheSelectedCorner(
        int edgesValue, double dx, double dy, int cornerValue)
    {
        var edges = (MiniVideoResizeEdges)edgesValue;
        var corner = (MiniVideoCorner)cornerValue;
        var start = MiniVideoLayout.Fit(Workspace, 16d / 9, 320, corner);
        var longEdge = MiniVideoLayout.ResizeLongEdge(start.Bounds, edges, dx, dy);
        var result = MiniVideoLayout.Fit(Workspace, 16d / 9, longEdge, corner);

        AssertClose(400, result.Bounds.Width);
        AssertClose(225, result.Bounds.Height);
        AssertAtCorner(result.Bounds, Workspace, corner);
        AssertInside(result.Bounds, Workspace);
    }

    [Fact]
    public void DraggingTheShortSideOfAPortraitPictureChangesItsHeightProportionally()
    {
        var start = MiniVideoLayout.Fit(Workspace, 9d / 16, 320, MiniVideoCorner.BottomRight);
        var longEdge = MiniVideoLayout.ResizeLongEdge(start.Bounds, MiniVideoResizeEdges.Left, -45, 0);
        var result = MiniVideoLayout.Fit(Workspace, 9d / 16, longEdge, MiniVideoCorner.BottomRight);

        AssertClose(225, result.Bounds.Width);
        AssertClose(400, result.Bounds.Height);
        AssertAtCorner(result.Bounds, Workspace, MiniVideoCorner.BottomRight);
    }

    [Fact]
    public void CornerDragPerpendicularToThePictureDiagonalKeepsItsSize()
    {
        var start = MiniVideoLayout.Fit(Workspace, 16d / 9, 320, MiniVideoCorner.TopLeft);
        var longEdge = MiniVideoLayout.ResizeLongEdge(start.Bounds,
            MiniVideoResizeEdges.Right | MiniVideoResizeEdges.Bottom, 45, -80);

        AssertClose(320, longEdge);
    }

    [Theory]
    [InlineData(180, 100)]
    [InlineData(300, 160)]
    public void AvailableSpaceWinsOverTheRequestedSizeEvenBelowTheMinimum(double width, double height)
    {
        var available = new MiniVideoBounds(10, 20, width, height);
        var start = MiniVideoLayout.Fit(available, 16d / 9, 240, MiniVideoCorner.BottomRight);
        var longEdge = MiniVideoLayout.ResizeLongEdge(start.Bounds,
            MiniVideoResizeEdges.Left | MiniVideoResizeEdges.Top, -500, -500, maximumLongEdge: 480);
        var result = MiniVideoLayout.Fit(available, 16d / 9, longEdge, MiniVideoCorner.BottomRight);

        Assert.False(result.IsControlStrip);
        AssertClose(height, result.Bounds.Height);
        AssertClose(16d / 9, result.Bounds.Width / result.Bounds.Height);
        AssertAtCorner(result.Bounds, available, MiniVideoCorner.BottomRight);
        AssertInside(result.Bounds, available);
    }

    [Theory]
    [InlineData(-10000, 240)]
    [InlineData(10000, 560)]
    public void ResizeLimitsThePreferredLongEdge(double delta, double expected)
    {
        var start = MiniVideoLayout.Fit(Workspace, 16d / 9, 320, MiniVideoCorner.TopLeft);
        var longEdge = MiniVideoLayout.ResizeLongEdge(start.Bounds,
            MiniVideoResizeEdges.Right | MiniVideoResizeEdges.Bottom, delta, delta);

        AssertClose(expected, longEdge);
    }

    [Theory]
    [InlineData(400, 400)]
    [InlineData(480, 480)]
    [InlineData(0, 560)]
    [InlineData(-1, 560)]
    [InlineData(double.NaN, 560)]
    [InlineData(double.PositiveInfinity, 560)]
    public void ResizeHonorsCustomMaximumAndFallsBackForInvalidMaximum(double maximum, double expected)
    {
        var start = MiniVideoLayout.Fit(Workspace, 16d / 9, 320, MiniVideoCorner.TopLeft);
        var longEdge = MiniVideoLayout.ResizeLongEdge(start.Bounds,
            MiniVideoResizeEdges.Right | MiniVideoResizeEdges.Bottom, 10000, 10000, maximumLongEdge: maximum);

        AssertClose(expected, longEdge);
    }

    [Fact]
    public void RepeatedLayoutAndZeroDeltaResizeDoNotCauseSizeOrPositionDrift()
    {
        var available = new MiniVideoBounds(40, 30, 301, 167);
        var initial = MiniVideoLayout.Fit(available, 16d / 9, 352, MiniVideoCorner.BottomRight);
        var current = initial.Bounds;

        for (int index = 0; index < 100; index++)
        {
            var longEdge = MiniVideoLayout.ResizeLongEdge(current,
                MiniVideoResizeEdges.Left | MiniVideoResizeEdges.Top, 0, 0);
            current = MiniVideoLayout.Fit(available, 16d / 9, longEdge, MiniVideoCorner.BottomRight).Bounds;
        }

        AssertBoundsClose(initial.Bounds, current);
    }

    [Fact]
    public void NonfiniteResizeDeltasLeaveThePictureSizeUnchanged()
    {
        var start = MiniVideoLayout.Fit(Workspace, 16d / 9, 320, MiniVideoCorner.TopLeft);
        foreach (double delta in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
        {
            var longEdge = MiniVideoLayout.ResizeLongEdge(start.Bounds,
                MiniVideoResizeEdges.Right | MiniVideoResizeEdges.Bottom, delta, delta);
            AssertClose(start.Bounds.LongEdge, longEdge);
        }
    }

    [Fact]
    public void UnmeasuredOrInvalidWorkspacesNeverReturnNegativeOrNonfiniteSizes()
    {
        foreach (var available in new[]
        {
            new MiniVideoBounds(double.NaN, double.PositiveInfinity, double.NaN, -20),
            new MiniVideoBounds(0, 0, double.PositiveInfinity, double.NegativeInfinity),
            new MiniVideoBounds(5, 7, -100, -50)
        })
        {
            var result = MiniVideoLayout.Fit(available, double.NaN, double.NaN, MiniVideoCorner.BottomRight);
            AssertFinite(result.Bounds);
            Assert.True(result.Bounds.Width >= 0);
            Assert.True(result.Bounds.Height >= 0);
        }
    }

    [Theory]
    [InlineData(double.MaxValue)]
    [InlineData(double.Epsilon)]
    public void ExtremeFiniteRatiosAndSizesDoNotOverflow(double ratio)
    {
        var result = MiniVideoLayout.Fit(Workspace, ratio, double.MaxValue, MiniVideoCorner.BottomRight);

        Assert.True(result.IsControlStrip);
        AssertFinite(result.Bounds);
        AssertInside(result.Bounds, Workspace);
    }

    [Theory]
    [InlineData((int)MiniVideoCorner.TopLeft)]
    [InlineData((int)MiniVideoCorner.TopRight)]
    [InlineData((int)MiniVideoCorner.BottomLeft)]
    [InlineData((int)MiniVideoCorner.BottomRight)]
    public void APortraitPictureCanUseTheFullOverlayHeightAtEveryCorner(int cornerValue)
    {
        var corner = (MiniVideoCorner)cornerValue;
        var area = MiniVideoLayout.AvailableArea(480, 472, 12, 160, 48);
        var tile = MiniVideoLayout.Fit(area, 9d / 16, 560, corner);

        AssertBoundsClose(new(12, 12, 456, 448), area);
        Assert.False(tile.IsControlStrip);
        AssertClose(448, tile.Bounds.Height);
        AssertClose(252, tile.Bounds.Width);
        AssertAtCorner(tile.Bounds, area, corner);
    }

    [Theory]
    [InlineData(176, 144, 8, 12, 160, 120)]
    [InlineData(300, 60, 12, 6, 276, 48)]
    [InlineData(171, 59, 5.5, 5.5, 160, 48)]
    [InlineData(96, 40, 0, 0, 96, 40)]
    public void OverlayMarginsShrinkIndependentlyToPreserveTheControlStrip(
        double width, double height, double x, double y, double availableWidth, double availableHeight)
    {
        var area = MiniVideoLayout.AvailableArea(width, height, 12, 160, 48);
        var tile = MiniVideoLayout.Fit(area, 1d / 10, 352, MiniVideoCorner.BottomRight);

        AssertBoundsClose(new(x, y, availableWidth, availableHeight), area);
        Assert.True(tile.IsControlStrip);
        AssertClose(availableWidth, tile.Bounds.Width);
        AssertClose(Math.Min(48, availableHeight), tile.Bounds.Height);
        AssertAtCorner(tile.Bounds, area, MiniVideoCorner.BottomRight);
    }

    [Fact]
    public void CancelingResizeRestoresTheOriginalTileAtTheSameOverlayCorner()
    {
        var area = MiniVideoLayout.AvailableArea(1280, 752, 24, 160, 48);
        var corner = MiniVideoCorner.BottomRight;
        var original = MiniVideoLayout.Fit(area, 16d / 9, 352, corner).Bounds;
        var resized = MiniVideoLayout.ResizeLongEdge(original, MiniVideoResizeEdges.Left, -80, 0);
        var expanded = MiniVideoLayout.Fit(area, 16d / 9, resized, corner).Bounds;

        AssertClose(432, expanded.Width);
        AssertClose(1256, expanded.Right);
        AssertClose(728, expanded.Bottom);
        var restored = MiniVideoLayout.Fit(area, 16d / 9, original.LongEdge, corner).Bounds;
        AssertBoundsClose(original, restored);
    }

    private static void AssertInside(MiniVideoBounds value, MiniVideoBounds available)
    {
        const double tolerance = 0.000001;
        Assert.True(value.Width >= 0 && value.Height >= 0);
        Assert.InRange(value.X, available.X - tolerance, available.Right + tolerance);
        Assert.InRange(value.Y, available.Y - tolerance, available.Bottom + tolerance);
        Assert.True(value.Right <= available.Right + tolerance);
        Assert.True(value.Bottom <= available.Bottom + tolerance);
    }

    private static void AssertAtCorner(MiniVideoBounds first, MiniVideoBounds second, MiniVideoCorner corner)
    {
        bool left = corner is MiniVideoCorner.TopLeft or MiniVideoCorner.BottomLeft;
        bool top = corner is MiniVideoCorner.TopLeft or MiniVideoCorner.TopRight;
        AssertClose(left ? first.X : first.Right, left ? second.X : second.Right);
        AssertClose(top ? first.Y : first.Bottom, top ? second.Y : second.Bottom);
    }

    private static void AssertBoundsClose(MiniVideoBounds expected, MiniVideoBounds actual)
    {
        AssertClose(expected.X, actual.X);
        AssertClose(expected.Y, actual.Y);
        AssertClose(expected.Width, actual.Width);
        AssertClose(expected.Height, actual.Height);
    }

    private static void AssertFinite(MiniVideoBounds bounds)
    {
        Assert.True(double.IsFinite(bounds.X));
        Assert.True(double.IsFinite(bounds.Y));
        Assert.True(double.IsFinite(bounds.Width));
        Assert.True(double.IsFinite(bounds.Height));
        Assert.True(double.IsFinite(bounds.Right));
        Assert.True(double.IsFinite(bounds.Bottom));
    }

    private static void AssertClose(double expected, double actual)
        => Assert.Equal(expected, actual, precision: 6);
}
