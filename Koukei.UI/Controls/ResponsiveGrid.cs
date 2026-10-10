using System;
using System.Collections.Generic;
using Koukei.UI.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Koukei.UI.Controls;

/// <summary>Lets item templates adapt to their own allocated width, including in recycled containers.</summary>
public sealed class ResponsiveGrid : Grid
{
    public static readonly DependencyProperty CompactRowProperty = RegisterIndex("CompactRow");
    public static readonly DependencyProperty CompactColumnProperty = RegisterIndex("CompactColumn");
    public static readonly DependencyProperty CompactColumnSpanProperty = RegisterIndex("CompactColumnSpan");
    public static readonly DependencyProperty CompactMaxWidthProperty = DependencyProperty.RegisterAttached(
        "CompactMaxWidth", typeof(double), typeof(ResponsiveGrid), new PropertyMetadata(double.NaN));

    private readonly Dictionary<(UIElement Child, DependencyProperty Property), object> _originalValues = new();
    private bool? _isCompact;

    public static int GetCompactRow(DependencyObject element) => (int)element.GetValue(CompactRowProperty);
    public static void SetCompactRow(DependencyObject element, int value) => element.SetValue(CompactRowProperty, value);
    public static int GetCompactColumn(DependencyObject element) => (int)element.GetValue(CompactColumnProperty);
    public static void SetCompactColumn(DependencyObject element, int value) => element.SetValue(CompactColumnProperty, value);
    public static int GetCompactColumnSpan(DependencyObject element) => (int)element.GetValue(CompactColumnSpanProperty);
    public static void SetCompactColumnSpan(DependencyObject element, int value) => element.SetValue(CompactColumnSpanProperty, value);
    public static double GetCompactMaxWidth(DependencyObject element) => (double)element.GetValue(CompactMaxWidthProperty);
    public static void SetCompactMaxWidth(DependencyObject element, double value) => element.SetValue(CompactMaxWidthProperty, value);

    private static DependencyProperty RegisterIndex(string name) => DependencyProperty.RegisterAttached(
        name, typeof(int), typeof(ResponsiveGrid), new PropertyMetadata(-1));

    public ResponsiveGrid()
    {
        Loaded += (_, _) => ApplyLayout(ActualWidth, force: true);
        SizeChanged += (_, args) => ApplyLayout(args.NewSize.Width);
    }

    private void ApplyLayout(double width, bool force = false)
    {
        if (width <= 0 || !double.IsFinite(width)) return;
        var compact = ResponsiveLayout.Resolve(width) == UiBreakpoint.Compact;
        if (!force && _isCompact == compact) return;
        _isCompact = compact;
        foreach (var child in Children)
        {
            Apply(child, RowProperty, GetCompactRow(child), compact);
            Apply(child, ColumnProperty, GetCompactColumn(child), compact);
            Apply(child, ColumnSpanProperty, GetCompactColumnSpan(child), compact);
            var maxWidth = GetCompactMaxWidth(child);
            if (child is FrameworkElement && double.IsFinite(maxWidth) && maxWidth >= 0)
                ApplyValue(child, MaxWidthProperty, maxWidth, compact);
        }
    }

    private void Apply(UIElement child, DependencyProperty property, int value, bool compact)
    {
        if (value >= 0) ApplyValue(child, property, value, compact);
    }

    private void ApplyValue(UIElement child, DependencyProperty property, object value, bool compact)
    {
        var key = (child, property);
        if (!_originalValues.TryGetValue(key, out var original))
            _originalValues[key] = original = child.GetValue(property);
        child.SetValue(property, compact ? value : original);
    }
}
