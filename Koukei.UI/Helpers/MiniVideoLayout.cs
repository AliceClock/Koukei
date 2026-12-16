using System;

namespace Koukei.UI.Helpers;

[Flags]
internal enum MiniVideoResizeEdges
{
    None = 0,
    Left = 1,
    Top = 2,
    Right = 4,
    Bottom = 8
}

internal enum MiniVideoCorner { TopLeft, TopRight, BottomLeft, BottomRight }

/// <summary>Geometry in content-area DIPs; no native window or rendering state is involved.</summary>
internal readonly record struct MiniVideoBounds(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public double LongEdge => Math.Max(Width, Height);
}

internal readonly record struct MiniVideoLayoutResult(MiniVideoBounds Bounds, bool IsControlStrip);

internal static class MiniVideoLayout
{
    private const double DefaultAspectRatio = 16d / 9d;

    public static bool IsTop(MiniVideoCorner corner) => corner is MiniVideoCorner.TopLeft or MiniVideoCorner.TopRight;
    public static bool IsLeft(MiniVideoCorner corner) => corner is MiniVideoCorner.TopLeft or MiniVideoCorner.BottomLeft;

    // Only the overlay bounds constrain the tile. Give up margins before reducing the control strip.
    public static MiniVideoBounds AvailableArea(
        double width, double height, double margin, double minimumStripWidth, double stripHeight)
    {
        var horizontal = Math.Min(margin, Math.Max(0, (width - minimumStripWidth) / 2));
        var vertical = Math.Min(margin, Math.Max(0, (height - stripHeight) / 2));
        return new(horizontal, vertical, width - 2 * horizontal, height - 2 * vertical);
    }

    public static MiniVideoLayoutResult Fit(
        MiniVideoBounds available, double aspectRatio, double preferredLongEdge, MiniVideoCorner corner,
        double minimumPictureWidth = 120, double minimumPictureHeight = 90,
        double controlStripHeight = 48, double minimumControlStripWidth = 160)
    {
        available = new(FiniteOrZero(available.X), FiniteOrZero(available.Y),
            Math.Max(0, FiniteOrZero(available.Width)), Math.Max(0, FiniteOrZero(available.Height)));
        var aspect = PositiveOrDefault(aspectRatio, DefaultAspectRatio);
        var preferred = PositiveOrDefault(preferredLongEdge, 352);
        var (unitWidth, unitHeight) = aspect >= 1 ? (1d, 1 / aspect) : (aspect, 1d);
        var edge = Math.Min(preferred, Math.Min(available.Width / unitWidth, available.Height / unitHeight));
        var width = edge * unitWidth;
        var height = edge * unitHeight;
        var strip = width < minimumPictureWidth || height < minimumPictureHeight;
        if (strip)
        {
            width = Math.Min(available.Width, Math.Max(preferred, minimumControlStripWidth));
            height = Math.Min(available.Height, controlStripHeight);
        }

        return new(new(IsLeft(corner) ? available.X : available.Right - width, IsTop(corner) ? available.Y : available.Bottom - height,
            width, height), strip);
    }

    // Project only the dragged axes onto the picture's aspect ratio. Fit owns the corner
    // and available-space constraints, including windows smaller than the minimum size.
    public static double ResizeLongEdge(
        MiniVideoBounds start, MiniVideoResizeEdges edges, double deltaX, double deltaY,
        double minimumLongEdge = 240, double maximumLongEdge = 560)
    {
        var x = edges.HasFlag(MiniVideoResizeEdges.Left) ? -start.Width :
            edges.HasFlag(MiniVideoResizeEdges.Right) ? start.Width : 0;
        var y = edges.HasFlag(MiniVideoResizeEdges.Top) ? -start.Height :
            edges.HasFlag(MiniVideoResizeEdges.Bottom) ? start.Height : 0;
        if (x == 0 && y == 0) return start.LongEdge;

        var scale = 1 + (FiniteOrZero(deltaX) * x + FiniteOrZero(deltaY) * y) / (x * x + y * y);
        var maximum = PositiveOrDefault(maximumLongEdge, 560);
        return Math.Clamp(start.LongEdge * scale, Math.Min(minimumLongEdge, maximum), maximum);
    }

    private static double FiniteOrZero(double value) => double.IsFinite(value) ? value : 0;
    private static double PositiveOrDefault(double value, double fallback) => double.IsFinite(value) && value > 0 ? value : fallback;
}
