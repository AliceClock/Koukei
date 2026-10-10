using Koukei.UI.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Koukei.UI.Controls;

public sealed partial class KoukeiPageHeader : UserControl
{
    public static readonly DependencyProperty BannerContentProperty = DependencyProperty.Register(
        nameof(BannerContent), typeof(object), typeof(KoukeiPageHeader),
        new PropertyMetadata(null, OnSlotContentChanged));

    public object? BannerContent { get => GetValue(BannerContentProperty); set => SetValue(BannerContentProperty, value); }
    private UiBreakpoint? _breakpointOverride;
    private UiBreakpoint? _appliedBreakpoint;
    private Thickness? _paddingOverride;

    public static readonly DependencyProperty TitleContentProperty = DependencyProperty.Register(
        nameof(TitleContent),
        typeof(object),
        typeof(KoukeiPageHeader),
        new PropertyMetadata(null, OnSlotContentChanged));

    public static readonly DependencyProperty PrimaryCommandsContentProperty = DependencyProperty.Register(
        nameof(PrimaryCommandsContent),
        typeof(object),
        typeof(KoukeiPageHeader),
        new PropertyMetadata(null, OnSlotContentChanged));

    public static readonly DependencyProperty UtilityCommandsContentProperty = DependencyProperty.Register(
        nameof(UtilityCommandsContent),
        typeof(object),
        typeof(KoukeiPageHeader),
        new PropertyMetadata(null, OnSlotContentChanged));

    public static readonly DependencyProperty OptionsContentProperty = DependencyProperty.Register(
        nameof(OptionsContent),
        typeof(object),
        typeof(KoukeiPageHeader),
        new PropertyMetadata(null, OnSlotContentChanged));

    public static readonly DependencyProperty SupplementalContentProperty = DependencyProperty.Register(
        nameof(SupplementalContent),
        typeof(object),
        typeof(KoukeiPageHeader),
        new PropertyMetadata(null, OnSlotContentChanged));

    public static readonly DependencyProperty SupplementalContentSpacingProperty = DependencyProperty.Register(
        nameof(SupplementalContentSpacing),
        typeof(double),
        typeof(KoukeiPageHeader),
        new PropertyMetadata(16d, OnSupplementalContentSpacingChanged));

    public static readonly DependencyProperty UseResponsivePaddingProperty = DependencyProperty.Register(
        nameof(UseResponsivePadding),
        typeof(bool),
        typeof(KoukeiPageHeader),
        new PropertyMetadata(true, OnUseResponsivePaddingChanged));

    public KoukeiPageHeader()
    {
        InitializeComponent();
        UpdateSlotVisibility();
    }

    public object? TitleContent
    {
        get => GetValue(TitleContentProperty);
        set => SetValue(TitleContentProperty, value);
    }

    public object? PrimaryCommandsContent
    {
        get => GetValue(PrimaryCommandsContentProperty);
        set => SetValue(PrimaryCommandsContentProperty, value);
    }

    public object? UtilityCommandsContent
    {
        get => GetValue(UtilityCommandsContentProperty);
        set => SetValue(UtilityCommandsContentProperty, value);
    }

    public object? OptionsContent
    {
        get => GetValue(OptionsContentProperty);
        set => SetValue(OptionsContentProperty, value);
    }

    public object? SupplementalContent
    {
        get => GetValue(SupplementalContentProperty);
        set => SetValue(SupplementalContentProperty, value);
    }

    public double SupplementalContentSpacing
    {
        get => (double)GetValue(SupplementalContentSpacingProperty);
        set => SetValue(SupplementalContentSpacingProperty, value);
    }

    public bool UseResponsivePadding
    {
        get => (bool)GetValue(UseResponsivePaddingProperty);
        set => SetValue(UseResponsivePaddingProperty, value);
    }

    internal void SetBreakpointOverride(UiBreakpoint breakpoint)
    {
        _breakpointOverride = breakpoint;
        ApplyResponsiveLayout(ActualWidth);
    }

    internal void SetPaddingOverride(Thickness? padding)
    {
        Thickness? normalizedPadding = padding is { } value
            ? new Thickness(value.Left, value.Top, value.Right, value.Top)
            : null;
        if (SameNullableThickness(_paddingOverride, normalizedPadding))
        {
            return;
        }

        _paddingOverride = normalizedPadding;
        ApplyResponsiveLayout(ActualWidth, force: true);
    }

    private static void OnSlotContentChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is KoukeiPageHeader header && header.LayoutRoot is not null)
        {
            header.UpdateSlotVisibility();
        }
    }

    private static void OnUseResponsivePaddingChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is KoukeiPageHeader header && header.LayoutRoot is not null)
        {
            header.ApplyResponsiveLayout(header.ActualWidth, force: true);
        }
    }

    private static void OnSupplementalContentSpacingChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is KoukeiPageHeader header && header.LayoutRoot is not null)
        {
            header.ApplyResponsiveLayout(header.ActualWidth, force: true);
        }
    }

    private void HeaderRoot_Loaded(object sender, RoutedEventArgs e)
    {
        UpdateSlotVisibility();
    }

    private void HeaderRoot_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        ApplyResponsiveLayout(e.NewSize.Width);
    }

    private void HeaderScrollViewer_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateBannerHeightBudget();
    }

    internal void SetHeightBudget(double height)
    {
        if (MaxHeight != height) MaxHeight = height;
        UpdateBannerHeightBudget();
    }

    private void UpdateBannerHeightBudget()
    {
        if (BannerContent is KoukeiDetailBanner banner && LayoutRoot is not null)
            banner.HeightBudget = System.Math.Max(0, MaxHeight - LayoutRoot.ActualHeight
                - HeaderScrollViewer.Margin.Top - HeaderScrollViewer.Margin.Bottom);
    }

    private void ApplyResponsiveLayout(double width, bool force = false)
    {
        var hasAnySlot = TitleContent is not null || PrimaryCommandsContent is not null ||
            UtilityCommandsContent is not null || OptionsContent is not null || SupplementalContent is not null;
        if (!hasAnySlot)
        {
            Padding = default;
            LayoutRoot.Visibility = Visibility.Collapsed;
            return;
        }

        LayoutRoot.Visibility = Visibility.Visible;
        var breakpoint = _breakpointOverride ?? ResponsiveLayout.Resolve(width);
        if (!force && _appliedBreakpoint == breakpoint)
        {
            return;
        }

        _appliedBreakpoint = breakpoint;
        var stackPrimaryCommands = breakpoint is UiBreakpoint.Compact or UiBreakpoint.Medium;
        Grid.SetRow(PrimaryCommandsHost, stackPrimaryCommands ? 1 : 0);
        Grid.SetColumn(PrimaryCommandsHost, stackPrimaryCommands ? 0 : 1);
        Grid.SetColumnSpan(PrimaryCommandsHost, stackPrimaryCommands ? 2 : 1);
        PrimaryCommandsHost.Margin = SlotMargin(
            PrimaryCommandsContent is not null,
            stackPrimaryCommands ? TitleContent is not null : false,
            stackPrimaryCommands ? 12 : 16,
            horizontal: !stackPrimaryCommands);

        Grid.SetRow(UtilityCommandsScroller, stackPrimaryCommands ? 2 : 1);
        OptionsScroller.SetValue(Grid.RowProperty, stackPrimaryCommands ? 3 : 2);
        SupplementalContentHost.SetValue(Grid.RowProperty, stackPrimaryCommands ? 4 : 3);
        UtilityCommandsScroller.Margin = SlotMargin(
            UtilityCommandsContent is not null,
            TitleContent is not null || PrimaryCommandsContent is not null,
            16);
        OptionsScroller.Margin = SlotMargin(
            OptionsContent is not null,
            TitleContent is not null || PrimaryCommandsContent is not null || UtilityCommandsContent is not null,
            16);
        SupplementalContentHost.Margin = SlotMargin(
            SupplementalContent is not null,
            TitleContent is not null || PrimaryCommandsContent is not null || UtilityCommandsContent is not null || OptionsContent is not null,
            System.Math.Max(0, SupplementalContentSpacing));

        if (_paddingOverride is { } paddingOverride)
        {
            Padding = paddingOverride;
            return;
        }

        if (!UseResponsivePadding)
        {
            Padding = new Thickness(0);
            return;
        }

        var paddingKey = ResponsiveLayout.GetPagePaddingResourceKey(breakpoint);
        var pagePadding = (Thickness)Microsoft.UI.Xaml.Application.Current.Resources[paddingKey];
        Padding = new Thickness(pagePadding.Left, pagePadding.Top, pagePadding.Right, pagePadding.Top);
    }

    private static bool SameNullableThickness(Thickness? first, Thickness? second)
    {
        if (first is null || second is null)
        {
            return first is null && second is null;
        }

        return first.Value.Left == second.Value.Left &&
            first.Value.Top == second.Value.Top &&
            first.Value.Right == second.Value.Right &&
            first.Value.Bottom == second.Value.Bottom;
    }

    private static Thickness SlotMargin(bool hasContent, bool hasPrecedingContent, double spacing, bool horizontal = false)
    {
        if (!hasContent || !hasPrecedingContent)
        {
            return default;
        }

        return horizontal ? new Thickness(spacing, 0, 0, 0) : new Thickness(0, spacing, 0, 0);
    }

    private void UpdateSlotVisibility()
    {
        BannerHost.Visibility = BannerContent is null ? Visibility.Collapsed : Visibility.Visible;
        if (BannerContent is not null && ScrollableContent.Children.Contains(LayoutRoot))
        {
            ScrollableContent.Children.Remove(LayoutRoot);
            FixedCommandsHost.Content = LayoutRoot;
        }
        else if (BannerContent is null && FixedCommandsHost.Content is not null)
        {
            FixedCommandsHost.Content = null;
            ScrollableContent.Children.Add(LayoutRoot);
        }
        TitleContentHost.Visibility = TitleContent is null ? Visibility.Collapsed : Visibility.Visible;
        PrimaryCommandsHost.Visibility = PrimaryCommandsContent is null ? Visibility.Collapsed : Visibility.Visible;
        UtilityCommandsScroller.Visibility = UtilityCommandsContent is null ? Visibility.Collapsed : Visibility.Visible;
        OptionsScroller.Visibility = OptionsContent is null ? Visibility.Collapsed : Visibility.Visible;
        SupplementalContentHost.Visibility = SupplementalContent is null ? Visibility.Collapsed : Visibility.Visible;
        ApplyResponsiveLayout(ActualWidth, force: true);
    }
}
