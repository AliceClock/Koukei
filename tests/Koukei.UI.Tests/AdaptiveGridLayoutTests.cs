using Koukei.UI.Helpers;

namespace Koukei.UI.Tests;

public sealed class AdaptiveGridLayoutTests
{
    [Theory]
    [InlineData(1383, 6)]
    [InlineData(1384, 7)]
    [InlineData(1520, 7)]
    public void Poster_layout_keeps_a_fixed_comfortable_width_across_column_changes(
        double availableWidth,
        int expectedColumns)
    {
        var metrics = AdaptiveGridLayout.Calculate(
            availableWidth,
            preferredItemWidth: 184,
            minimumItemWidth: 112,
            maximumItemWidth: 184,
            minimumSpacing: 16,
            minimumColumns: 2);
        var itemWidth = AdaptiveGridLayout.CalculateFixedItemWidth(
            availableWidth,
            metrics.ColumnCount,
            targetItemWidth: 184,
            minimumSpacing: 16);

        Assert.Equal(expectedColumns, metrics.ColumnCount);
        Assert.Equal(184, itemWidth, precision: 3);
    }

    [Fact]
    public void Poster_layout_shrinks_only_when_two_columns_cannot_fit()
    {
        var metrics = AdaptiveGridLayout.Calculate(
            availableWidth: 300,
            preferredItemWidth: 184,
            minimumItemWidth: 112,
            maximumItemWidth: 184,
            minimumSpacing: 16,
            minimumColumns: 2);
        var itemWidth = AdaptiveGridLayout.CalculateFixedItemWidth(
            availableWidth: 300,
            metrics.ColumnCount,
            targetItemWidth: 184,
            minimumSpacing: 16);

        Assert.Equal(2, metrics.ColumnCount);
        Assert.Equal(142, itemWidth, precision: 3);
    }

    [Fact]
    public void Landscape_layout_caps_cards_instead_of_stretching_them_to_the_slot()
    {
        var metrics = AdaptiveGridLayout.Calculate(
            availableWidth: 1520,
            preferredItemWidth: 220,
            minimumItemWidth: 184,
            maximumItemWidth: 240,
            minimumSpacing: 12);

        Assert.Equal(6, metrics.ColumnCount);
        Assert.True(metrics.SlotWidth > metrics.ItemWidth);
        Assert.Equal(240, metrics.ItemWidth, precision: 3);
    }

    [Fact]
    public void Minimum_column_count_shrinks_items_without_overflowing_a_narrow_viewport()
    {
        var metrics = AdaptiveGridLayout.Calculate(
            availableWidth: 300,
            preferredItemWidth: 168,
            minimumItemWidth: 112,
            maximumItemWidth: 168,
            minimumSpacing: 16,
            minimumColumns: 2);

        Assert.Equal(2, metrics.ColumnCount);
        Assert.Equal(150, metrics.SlotWidth, precision: 3);
        Assert.Equal(134, metrics.ItemWidth, precision: 3);
        Assert.True(metrics.ItemWidth + 16 <= metrics.SlotWidth);
    }

    [Fact]
    public void Invalid_width_range_is_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => AdaptiveGridLayout.Calculate(
            availableWidth: 800,
            preferredItemWidth: 220,
            minimumItemWidth: 240,
            maximumItemWidth: 200,
            minimumSpacing: 12));
    }
}
