using Koukei.UI.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Koukei.UI.Controls;

public sealed partial class KoukeiPageToolbar : UserControl
{
    public static readonly DependencyProperty SearchContentProperty = RegisterSlot(nameof(SearchContent));
    public static readonly DependencyProperty FilterContentProperty = RegisterSlot(nameof(FilterContent));
    public static readonly DependencyProperty SortContentProperty = RegisterSlot(nameof(SortContent));
    public static readonly DependencyProperty TrailingContentProperty = RegisterSlot(nameof(TrailingContent));

    public KoukeiPageToolbar()
    {
        InitializeComponent();
        UpdateSlots();
    }

    public object? SearchContent { get => GetValue(SearchContentProperty); set => SetValue(SearchContentProperty, value); }
    public object? FilterContent { get => GetValue(FilterContentProperty); set => SetValue(FilterContentProperty, value); }
    public object? SortContent { get => GetValue(SortContentProperty); set => SetValue(SortContentProperty, value); }
    public object? TrailingContent { get => GetValue(TrailingContentProperty); set => SetValue(TrailingContentProperty, value); }

    private static DependencyProperty RegisterSlot(string name) => DependencyProperty.Register(
        name, typeof(object), typeof(KoukeiPageToolbar), new PropertyMetadata(null, OnSlotChanged));

    private static void OnSlotChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is KoukeiPageToolbar toolbar && toolbar.LayoutRoot is not null)
        {
            toolbar.UpdateSlots();
        }
    }

    private void ToolbarRoot_Loaded(object sender, RoutedEventArgs e) => ApplyLayout(ActualWidth);
    private void ToolbarRoot_SizeChanged(object sender, SizeChangedEventArgs e) => ApplyLayout(e.NewSize.Width);

    private void ApplyLayout(double width)
    {
        var breakpoint = ResponsiveLayout.Resolve(width);
        var compact = breakpoint == UiBreakpoint.Compact;
        var stackFilters = compact && (FilterContent is not null || TrailingContent is not null);
        SearchColumn.Width = compact
            ? new GridLength(1, GridUnitType.Star)
            : new GridLength(breakpoint == UiBreakpoint.Medium ? 240 : 320);

        Grid.SetRow(SearchHost, 0);
        Grid.SetColumn(SearchHost, 0);
        Grid.SetColumnSpan(SearchHost, stackFilters ? 4 : compact ? 2 : 1);

        var secondaryRow = stackFilters ? 1 : 0;
        Grid.SetRow(FilterHost, secondaryRow);
        Grid.SetRow(SortHost, secondaryRow);
        Grid.SetRow(TrailingHost, secondaryRow);
        Grid.SetColumn(FilterHost, compact ? 0 : 1);
        Grid.SetColumnSpan(FilterHost, compact ? 2 : 1);
        Grid.SetColumn(SortHost, 2);
        Grid.SetColumn(TrailingHost, 3);
        FilterHost.Margin = stackFilters && SearchContent is not null ? new Thickness(0, 12, 0, 0) : default;
        SortHost.Margin = FilterHost.Margin;
        TrailingHost.Margin = FilterHost.Margin;
    }

    private void UpdateSlots()
    {
        SearchHost.Visibility = SearchContent is null ? Visibility.Collapsed : Visibility.Visible;
        FilterHost.Visibility = FilterContent is null ? Visibility.Collapsed : Visibility.Visible;
        SortHost.Visibility = SortContent is null ? Visibility.Collapsed : Visibility.Visible;
        TrailingHost.Visibility = TrailingContent is null ? Visibility.Collapsed : Visibility.Visible;
        ApplyLayout(ActualWidth);
    }
}
