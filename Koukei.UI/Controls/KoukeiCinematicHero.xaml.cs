using System;
using Koukei.UI.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Koukei.UI.Controls;

/// <summary>Scroll-free cinematic artwork and identity shared by media and credit details.</summary>
public sealed partial class KoukeiCinematicHero : UserControl
{
    public static readonly DependencyProperty ArtworkContentProperty = Slot(nameof(ArtworkContent));
    public static readonly DependencyProperty IdentityContentProperty = Slot(nameof(IdentityContent));
    public static readonly DependencyProperty ActionsContentProperty = Slot(nameof(ActionsContent));
    /// <summary>The poster or portrait shown left of the title.</summary>
    public static readonly DependencyProperty CoverContentProperty = Slot(nameof(CoverContent));
    public static readonly DependencyProperty BreakpointProperty = DependencyProperty.Register(nameof(Breakpoint), typeof(UiBreakpoint), typeof(KoukeiCinematicHero), new PropertyMetadata(UiBreakpoint.Compact, Changed));
    public static readonly DependencyProperty ViewportHeightProperty = DependencyProperty.Register(nameof(ViewportHeight), typeof(double), typeof(KoukeiCinematicHero), new PropertyMetadata(0d, Changed));
    public object? ArtworkContent { get => GetValue(ArtworkContentProperty); set => SetValue(ArtworkContentProperty, value); }
    public object? IdentityContent { get => GetValue(IdentityContentProperty); set => SetValue(IdentityContentProperty, value); }
    public object? ActionsContent { get => GetValue(ActionsContentProperty); set => SetValue(ActionsContentProperty, value); }
    public object? CoverContent { get => GetValue(CoverContentProperty); set => SetValue(CoverContentProperty, value); }
    public UiBreakpoint Breakpoint { get => (UiBreakpoint)GetValue(BreakpointProperty); set => SetValue(BreakpointProperty, value); }
    public double ViewportHeight { get => (double)GetValue(ViewportHeightProperty); set => SetValue(ViewportHeightProperty, value); }
    public KoukeiCinematicHero() => InitializeComponent();
    private static DependencyProperty Slot(string name) => DependencyProperty.Register(name, typeof(object), typeof(KoukeiCinematicHero), new PropertyMetadata(null));
    private static void Changed(DependencyObject sender, DependencyPropertyChangedEventArgs args) => ((KoukeiCinematicHero)sender).UpdateLayoutRules();
    private void Hero_Loaded(object sender, RoutedEventArgs args) => UpdateLayoutRules();
    private void Hero_SizeChanged(object sender, SizeChangedEventArgs args)
    { ArtworkLayer.Width = args.NewSize.Width; ArtworkLayer.Height = args.NewSize.Height; }
    private void UpdateLayoutRules()
    {
        if (Hero is null) return;
        var compact = Breakpoint == UiBreakpoint.Compact;
        var resources = Microsoft.UI.Xaml.Application.Current.Resources;
        var suffix = compact ? "Compact" : "Standard";
        Hero.MinHeight = Math.Clamp(ViewportHeight * (double)resources["KoukeiCinematicHeroViewportRatio"],
            (double)resources[$"KoukeiCinematicHeroMinimum{suffix}"], (double)resources[$"KoukeiCinematicHeroMaximum{suffix}"]);
        IdentityAxis.Padding = (Thickness)resources[compact ? "KoukeiDetailBannerPaddingCompact" : "KoukeiDetailBannerPaddingWide"];
    }
}
