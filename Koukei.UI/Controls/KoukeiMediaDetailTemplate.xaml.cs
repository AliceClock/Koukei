using System;
using Koukei.UI.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Koukei.UI.Controls;

/// <summary>
/// Shared cinematic detail layout for movies and television structures.
/// The page supplies media-specific content while this control owns the
/// cinematic hero and summary sections, using the owning scaffold's breakpoint.
/// </summary>
public sealed partial class KoukeiMediaDetailTemplate : UserControl
{
    public static readonly DependencyProperty BreakpointProperty = DependencyProperty.Register(
        nameof(Breakpoint), typeof(UiBreakpoint), typeof(KoukeiMediaDetailTemplate),
        new PropertyMetadata(UiBreakpoint.Compact, OnLayoutPropertyChanged));

    // A virtualized list can own scrolling and use this same layout as its header.
    public static readonly DependencyProperty IsScrollEnabledProperty = DependencyProperty.Register(
        nameof(IsScrollEnabled), typeof(bool), typeof(KoukeiMediaDetailTemplate),
        new PropertyMetadata(true, OnLayoutPropertyChanged));

    public static readonly DependencyProperty ViewportHeightProperty = DependencyProperty.Register(
        nameof(ViewportHeight), typeof(double), typeof(KoukeiMediaDetailTemplate),
        new PropertyMetadata(0d, OnLayoutPropertyChanged));

    public static readonly DependencyProperty HasHeroProperty = DependencyProperty.Register(
        nameof(HasHero), typeof(bool), typeof(KoukeiMediaDetailTemplate),
        new PropertyMetadata(true, OnLayoutPropertyChanged));

    public static readonly DependencyProperty HeroArtworkContentProperty = RegisterSlot(nameof(HeroArtworkContent));
    public static readonly DependencyProperty HeroIdentityContentProperty = RegisterSlot(nameof(HeroIdentityContent));
    public static readonly DependencyProperty HeroActionsContentProperty = RegisterSlot(nameof(HeroActionsContent));
    public static readonly DependencyProperty HeroCoverContentProperty = RegisterSlot(nameof(HeroCoverContent));
    public static readonly DependencyProperty OverviewContentProperty = RegisterSlot(nameof(OverviewContent));
    public static readonly DependencyProperty VersionContentProperty = RegisterSlot(nameof(VersionContent));
    public static readonly DependencyProperty FactsContentProperty = RegisterSlot(nameof(FactsContent));
    public static readonly DependencyProperty HasFactsProperty = DependencyProperty.Register(
        nameof(HasFacts), typeof(bool), typeof(KoukeiMediaDetailTemplate), new PropertyMetadata(true, OnLayoutPropertyChanged));

    public static readonly DependencyProperty SectionsContentProperty = RegisterSlot(nameof(SectionsContent));

    public static readonly DependencyProperty HasOverviewProperty = DependencyProperty.Register(
        nameof(HasOverview), typeof(bool), typeof(KoukeiMediaDetailTemplate),
        new PropertyMetadata(true, OnLayoutPropertyChanged));

    public static readonly DependencyProperty HasVersionProperty = DependencyProperty.Register(
        nameof(HasVersion), typeof(bool), typeof(KoukeiMediaDetailTemplate),
        new PropertyMetadata(true, OnLayoutPropertyChanged));

    public KoukeiMediaDetailTemplate()
    {
        InitializeComponent();
        ApplyResponsiveLayout();
    }

    public object? HeroArtworkContent { get => GetValue(HeroArtworkContentProperty); set => SetValue(HeroArtworkContentProperty, value); }
    public object? HeroIdentityContent { get => GetValue(HeroIdentityContentProperty); set => SetValue(HeroIdentityContentProperty, value); }
    public object? HeroActionsContent { get => GetValue(HeroActionsContentProperty); set => SetValue(HeroActionsContentProperty, value); }
    public object? HeroCoverContent { get => GetValue(HeroCoverContentProperty); set => SetValue(HeroCoverContentProperty, value); }
    public object? OverviewContent { get => GetValue(OverviewContentProperty); set => SetValue(OverviewContentProperty, value); }
    public object? VersionContent { get => GetValue(VersionContentProperty); set => SetValue(VersionContentProperty, value); }
    public object? FactsContent { get => GetValue(FactsContentProperty); set => SetValue(FactsContentProperty, value); }
    public bool HasFacts { get => (bool)GetValue(HasFactsProperty); set => SetValue(HasFactsProperty, value); }
    public bool HasHero { get => (bool)GetValue(HasHeroProperty); set => SetValue(HasHeroProperty, value); }
    public object? SectionsContent { get => GetValue(SectionsContentProperty); set => SetValue(SectionsContentProperty, value); }
    public bool HasOverview { get => (bool)GetValue(HasOverviewProperty); set => SetValue(HasOverviewProperty, value); }
    public bool HasVersion { get => (bool)GetValue(HasVersionProperty); set => SetValue(HasVersionProperty, value); }
    public UiBreakpoint Breakpoint { get => (UiBreakpoint)GetValue(BreakpointProperty); set => SetValue(BreakpointProperty, value); }
    public bool IsScrollEnabled { get => (bool)GetValue(IsScrollEnabledProperty); set => SetValue(IsScrollEnabledProperty, value); }
    public double ViewportHeight { get => (double)GetValue(ViewportHeightProperty); set => SetValue(ViewportHeightProperty, value); }

    private static DependencyProperty RegisterSlot(string name) => DependencyProperty.Register(
        name, typeof(object), typeof(KoukeiMediaDetailTemplate), new PropertyMetadata(null));

    private static void OnLayoutPropertyChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is KoukeiMediaDetailTemplate template && template.IntroGrid is not null)
        {
            template.ApplyResponsiveLayout();
        }
    }

    private void DetailTemplateRoot_Loaded(object sender, RoutedEventArgs e)
    {
        ApplyResponsiveLayout();
    }

    private void DetailTemplateRoot_SizeChanged(object sender, SizeChangedEventArgs e) =>
        ApplyResponsiveLayout();

    private void ApplyResponsiveLayout()
    {
        if (Hero is null || IntroGrid is null || DetailScrollViewer is null)
        {
            return;
        }

        // Keep named visual-state targets in their original XAML namescope.
        // As a ListView header, let the outer list own scrolling without reparenting content.
        DetailScrollViewer.VerticalScrollMode = IsScrollEnabled ? ScrollMode.Enabled : ScrollMode.Disabled;
        DetailScrollViewer.VerticalScrollBarVisibility = IsScrollEnabled
            ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;

        Hero.Visibility = HasHero ? Visibility.Visible : Visibility.Collapsed;
        Hero.ViewportHeight = IsScrollEnabled ? ActualHeight : ViewportHeight;
        // The information column sits beside the main column only in wide layouts.
        var useTwoColumns = HasFacts && Breakpoint is UiBreakpoint.Expanded or UiBreakpoint.Wide;
        IntroPrimaryColumn.Width = new GridLength(1, GridUnitType.Star);
        IntroSecondaryColumn.Width = useTwoColumns
            ? new GridLength((double)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiDetailSidebarWidth"])
            : new GridLength(0);
        Grid.SetRow(FactsHost, useTwoColumns ? 0 : 1);
        Grid.SetColumn(FactsHost, useTwoColumns ? 1 : 0);
        OverviewHost.Visibility = HasOverview ? Visibility.Visible : Visibility.Collapsed;
        FactsHost.Visibility = HasFacts ? Visibility.Visible : Visibility.Collapsed;
        VersionHost.Visibility = HasVersion ? Visibility.Visible : Visibility.Collapsed;
    }

}
