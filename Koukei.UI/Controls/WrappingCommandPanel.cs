using System;
using System.Collections.Generic;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Koukei.UI.Controls;

/// <summary>Right-aligned command rows that wrap at the available width, including enlarged text.</summary>
public sealed class WrappingCommandPanel : Panel
{
    public static readonly DependencyProperty SpacingProperty = DependencyProperty.Register(
        nameof(Spacing), typeof(double), typeof(WrappingCommandPanel),
        new PropertyMetadata(0d, (sender, _) => ((WrappingCommandPanel)sender).InvalidateMeasure()));
    public double Spacing { get => (double)GetValue(SpacingProperty); set => SetValue(SpacingProperty, value); }

    /// <summary>Rows start at the left edge, for content such as an image gallery rather than commands.</summary>
    public static readonly DependencyProperty AlignLeftProperty = DependencyProperty.Register(
        nameof(AlignLeft), typeof(bool), typeof(WrappingCommandPanel),
        new PropertyMetadata(false, (sender, _) => ((WrappingCommandPanel)sender).InvalidateArrange()));
    public bool AlignLeft { get => (bool)GetValue(AlignLeftProperty); set => SetValue(AlignLeftProperty, value); }

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var child in Children) child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
        var rows = GetRows(availableSize.Width);
        double width = 0, height = 0;
        foreach (var row in rows) { width = Math.Max(width, row.Width); height += row.Height; }
        return new Size(width, height + Math.Max(0, rows.Count - 1) * Spacing);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double y = 0;
        foreach (var row in GetRows(finalSize.Width))
        {
            var x = AlignLeft ? 0 : Math.Max(0, finalSize.Width - row.Width);
            foreach (var child in row.Children)
            {
                var width = Math.Min(child.DesiredSize.Width, finalSize.Width);
                child.Arrange(new Rect(x, y, width, row.Height));
                x += width + Spacing;
            }
            y += row.Height + Spacing;
        }
        return finalSize;
    }

    private List<Row> GetRows(double width)
    {
        var rows = new List<Row>();
        var row = new Row();
        foreach (var child in Children)
        {
            if (child.Visibility == Visibility.Collapsed) continue;
            var childWidth = Math.Min(width, child.DesiredSize.Width);
            // WinUI rounds the arranged width to a float at non-integer DPI scales.
            // A sub-pixel difference must not create an unmeasured extra command row.
            if (row.Children.Count > 0 && row.Width + Spacing + childWidth > width + 0.01)
            { rows.Add(row); row = new Row(); }
            if (row.Children.Count > 0) row.Width += Spacing;
            row.Children.Add(child);
            row.Width += childWidth;
            row.Height = Math.Max(row.Height, child.DesiredSize.Height);
        }
        if (row.Children.Count > 0) rows.Add(row);
        return rows;
    }

    private sealed class Row
    {
        public List<UIElement> Children { get; } = [];
        public double Width;
        public double Height;
    }
}
