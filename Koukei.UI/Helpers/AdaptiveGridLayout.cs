using System;

namespace Koukei.UI.Helpers;

public readonly record struct AdaptiveGridMetrics(
    int ColumnCount,
    double SlotWidth,
    double ItemWidth);

/// <summary>
/// Calculates stable, bounded media-card widths while allowing each wrap-grid slot
/// to absorb the remaining viewport width as quiet, even spacing.
/// </summary>
public static class AdaptiveGridLayout
{
    public static AdaptiveGridMetrics Calculate(
        double availableWidth,
        double preferredItemWidth,
        double minimumItemWidth,
        double maximumItemWidth,
        double minimumSpacing,
        int minimumColumns = 1)
    {
        if (!double.IsFinite(availableWidth) || availableWidth <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(availableWidth),
                "The grid width must be finite and greater than zero.");
        }

        if (!double.IsFinite(minimumItemWidth) || minimumItemWidth <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(minimumItemWidth),
                "The minimum item width must be finite and greater than zero.");
        }

        if (!double.IsFinite(maximumItemWidth) || maximumItemWidth < minimumItemWidth)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maximumItemWidth),
                "The maximum item width must be finite and no smaller than the minimum width.");
        }

        if (!double.IsFinite(preferredItemWidth) ||
            preferredItemWidth < minimumItemWidth ||
            preferredItemWidth > maximumItemWidth)
        {
            throw new ArgumentOutOfRangeException(
                nameof(preferredItemWidth),
                "The preferred item width must be inside the configured range.");
        }

        if (!double.IsFinite(minimumSpacing) || minimumSpacing < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(minimumSpacing),
                "The minimum spacing must be finite and non-negative.");
        }

        if (minimumColumns < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(minimumColumns),
                "At least one column is required.");
        }

        var preferredSlotWidth = preferredItemWidth + minimumSpacing;
        var calculatedColumns = Math.Max(
            1,
            (int)Math.Floor((availableWidth + minimumSpacing) / preferredSlotWidth));
        var columnCount = Math.Max(minimumColumns, calculatedColumns);
        var slotWidth = availableWidth / columnCount;
        var availableItemWidth = Math.Max(1, slotWidth - minimumSpacing);
        var itemWidth = Math.Min(maximumItemWidth, availableItemWidth);

        // The minimum-column guarantee wins at an extremely narrow width so the
        // layout shrinks proportionally instead of overflowing the viewport.
        if (availableItemWidth >= minimumItemWidth)
        {
            itemWidth = Math.Max(minimumItemWidth, itemWidth);
        }

        return new AdaptiveGridMetrics(columnCount, slotWidth, itemWidth);
    }

    /// <summary>
    /// Keeps an item at a fixed target width while the calculated column count fits,
    /// shrinking it only when a forced minimum column count cannot fit the viewport.
    /// </summary>
    public static double CalculateFixedItemWidth(
        double availableWidth,
        int columnCount,
        double targetItemWidth,
        double minimumSpacing)
    {
        if (!double.IsFinite(availableWidth) || availableWidth <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(availableWidth),
                "The grid width must be finite and greater than zero.");
        }

        if (columnCount < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(columnCount),
                "At least one column is required.");
        }

        if (!double.IsFinite(targetItemWidth) || targetItemWidth <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(targetItemWidth),
                "The target item width must be finite and greater than zero.");
        }

        if (!double.IsFinite(minimumSpacing) || minimumSpacing < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(minimumSpacing),
                "The minimum spacing must be finite and non-negative.");
        }

        var totalSpacing = minimumSpacing * (columnCount - 1);
        var availableItemWidth = Math.Max(1, availableWidth - totalSpacing) / columnCount;
        return Math.Min(targetItemWidth, availableItemWidth);
    }
}
