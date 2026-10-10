using System;
using Koukei.UI.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Koukei.UI.Controls;

/// <summary>A full-width artwork banner shared by individual and collection detail pages.</summary>
public sealed partial class KoukeiDetailBanner : UserControl
{
    public static readonly DependencyProperty ArtworkContentProperty = RegisterSlot(nameof(ArtworkContent));
    public static readonly DependencyProperty IdentityContentProperty = RegisterSlot(nameof(IdentityContent));
    public static readonly DependencyProperty ActionsContentProperty = RegisterSlot(nameof(ActionsContent));
    public static readonly DependencyProperty BreakpointProperty = DependencyProperty.Register(
        nameof(Breakpoint), typeof(UiBreakpoint), typeof(KoukeiDetailBanner),
        new PropertyMetadata(UiBreakpoint.Compact, OnLayoutChanged));
    public static readonly DependencyProperty ViewportHeightProperty = DependencyProperty.Register(
        nameof(ViewportHeight), typeof(double), typeof(KoukeiDetailBanner),
        new PropertyMetadata(0d, OnLayoutChanged));
    public static readonly DependencyProperty HeightBudgetProperty = DependencyProperty.Register(
        nameof(HeightBudget), typeof(double), typeof(KoukeiDetailBanner),
        new PropertyMetadata(double.PositiveInfinity, OnLayoutChanged));

    public KoukeiDetailBanner() => InitializeComponent();

    public object? ArtworkContent { get => GetValue(ArtworkContentProperty); set => SetValue(ArtworkContentProperty, value); }
    public object? IdentityContent { get => GetValue(IdentityContentProperty); set => SetValue(IdentityContentProperty, value); }
    public object? ActionsContent { get => GetValue(ActionsContentProperty); set => SetValue(ActionsContentProperty, value); }
    public UiBreakpoint Breakpoint { get => (UiBreakpoint)GetValue(BreakpointProperty); set => SetValue(BreakpointProperty, value); }
    public double ViewportHeight { get => (double)GetValue(ViewportHeightProperty); set => SetValue(ViewportHeightProperty, value); }
    public double HeightBudget { get => (double)GetValue(HeightBudgetProperty); set => SetValue(HeightBudgetProperty, value); }

    private static DependencyProperty RegisterSlot(string name) => DependencyProperty.Register(
        name, typeof(object), typeof(KoukeiDetailBanner), new PropertyMetadata(null, OnLayoutChanged));

    private static void OnLayoutChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args) =>
        ((KoukeiDetailBanner)sender).ApplyLayout();

    private void BannerRoot_Loaded(object sender, RoutedEventArgs e) => ApplyLayout();

    private void BannerLayout_SizeChanged(object sender, SizeChangedEventArgs e)
        => UpdateArtworkSize();

    private void UpdateArtworkSize()
    {
        ArtworkHost.Width = BannerLayout.ActualWidth;
        ArtworkHost.Height = Math.Min(BannerLayout.ActualHeight,
            Math.Max(0, HeightBudget - Margin.Top - Margin.Bottom));
    }

    private void ApplyLayout()
    {
        if (BannerLayout is null) return;
        var resources = Microsoft.UI.Xaml.Application.Current.Resources;
        var targetHeight = (double)resources[$"KoukeiDetailHeroMinHeight{Breakpoint}"];
        var minimum = (double)resources["KoukeiDetailHeroMinimumViewportHeight"];
        var reserve = (double)resources["KoukeiDetailHeroViewportReserve"];
        // MinHeight preserves room for large text and wrapping commands; it never clips identity content.
        var requestedHeight = ViewportHeight > 0 && double.IsFinite(ViewportHeight)
            ? Math.Min(targetHeight, Math.Max(minimum, ViewportHeight - reserve))
            : targetHeight;
        var contentBudget = Math.Max(0, HeightBudget - Margin.Top - Margin.Bottom);
        BannerLayout.MinHeight = Math.Min(requestedHeight, contentBudget);
        ActionsHost.Visibility = ActionsContent is null ? Visibility.Collapsed : Visibility.Visible;
        IdentityAxis.VerticalAlignment = contentBudget < requestedHeight
            ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        IdentityAxis.Padding = (Thickness)resources[Breakpoint switch
        {
            UiBreakpoint.Compact => "KoukeiDetailBannerPaddingCompact",
            UiBreakpoint.Wide => "KoukeiDetailBannerPaddingWide",
            _ => "KoukeiDetailBannerPadding"
        }];
        UpdateArtworkSize();
    }
}
