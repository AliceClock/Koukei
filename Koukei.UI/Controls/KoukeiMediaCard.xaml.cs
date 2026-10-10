using System;
using Koukei.UI.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.Windows.ApplicationModel.Resources;

namespace Koukei.UI.Controls;

public enum MediaCardVariant
{
    Poster,
    Landscape,
    Square
}

public sealed partial class KoukeiMediaCard : UserControl
{
    public static readonly DependencyProperty ArtworkProperty = RegisterSlot(nameof(Artwork));
    public static readonly DependencyProperty OverlayProperty = RegisterSlot(nameof(Overlay));
    public static readonly DependencyProperty BadgeProperty = RegisterSlot(nameof(Badge));
    public static readonly DependencyProperty TitleProperty = RegisterSlot(nameof(Title));
    public static readonly DependencyProperty MetadataProperty = RegisterSlot(nameof(Metadata));
    public static readonly DependencyProperty StatusProperty = RegisterSlot(nameof(Status));
    public static readonly DependencyProperty VariantProperty = DependencyProperty.Register(
        nameof(Variant), typeof(MediaCardVariant), typeof(KoukeiMediaCard), new PropertyMetadata(MediaCardVariant.Poster));
    public static readonly DependencyProperty IsSelectedProperty = DependencyProperty.Register(
        nameof(IsSelected), typeof(bool), typeof(KoukeiMediaCard), new PropertyMetadata(false, OnSelectedChanged));

    public KoukeiMediaCard()
    {
        InitializeComponent();
        UpdateSlots();
        UpdateSelection();
    }

    public object? Artwork { get => GetValue(ArtworkProperty); set => SetValue(ArtworkProperty, value); }
    public object? Overlay { get => GetValue(OverlayProperty); set => SetValue(OverlayProperty, value); }
    public object? Badge { get => GetValue(BadgeProperty); set => SetValue(BadgeProperty, value); }
    public object? Title { get => GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public object? Metadata { get => GetValue(MetadataProperty); set => SetValue(MetadataProperty, value); }
    public object? Status { get => GetValue(StatusProperty); set => SetValue(StatusProperty, value); }
    public MediaCardVariant Variant { get => (MediaCardVariant)GetValue(VariantProperty); set => SetValue(VariantProperty, value); }
    public bool IsSelected { get => (bool)GetValue(IsSelectedProperty); set => SetValue(IsSelectedProperty, value); }

    private static DependencyProperty RegisterSlot(string name) => DependencyProperty.Register(
        name, typeof(object), typeof(KoukeiMediaCard), new PropertyMetadata(null, OnSlotChanged));

    private static void OnSlotChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is KoukeiMediaCard card && card.CardBorder is not null)
        {
            card.UpdateSlots();
        }
    }

    private static void OnSelectedChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is KoukeiMediaCard card && card.CardBorder is not null)
        {
            card.UpdateSelection();
        }
    }

    private void UpdateSlots()
    {
        OverlayHost.Visibility = Overlay is null ? Visibility.Collapsed : Visibility.Visible;
        BadgeHost.Visibility = Badge is null ? Visibility.Collapsed : Visibility.Visible;
        TitleHost.Visibility = Title is null ? Visibility.Collapsed : Visibility.Visible;
        MetadataHost.Visibility = Metadata is null ? Visibility.Collapsed : Visibility.Visible;
        StatusHost.Visibility = Status is null ? Visibility.Collapsed : Visibility.Visible;
        TextRegion.Visibility = Title is null && Metadata is null && Status is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateSelection()
    {
        CardBorder.BorderBrush = IsSelected
            ? (Microsoft.UI.Xaml.Media.Brush)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiAccentBrush"]
            : (Microsoft.UI.Xaml.Media.Brush)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiStrokeBrush"];
        CardBorder.BorderThickness = IsSelected ? new Thickness(2) : new Thickness(1);
        SelectionSignal.Visibility = IsSelected ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetItemStatus(this, IsSelected ? SelectedStatusText() : string.Empty);
    }

    private void CardRoot_PointerEntered(object sender, PointerRoutedEventArgs e) => AnimateTo(-2, 1.015, 120);
    private void CardRoot_PointerExited(object sender, PointerRoutedEventArgs e) => AnimateTo(0, 1, 120);
    private void CardRoot_PointerPressed(object sender, PointerRoutedEventArgs e) => AnimateTo(0, 0.99, 80);
    private void CardRoot_PointerReleased(object sender, PointerRoutedEventArgs e) => AnimateTo(e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse ? -2 : 0, e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse ? 1.015 : 1, 80);

    private void AnimateTo(double offsetY, double scale, double milliseconds)
    {
        if (!MotionHelper.AnimationsEnabled)
        {
            CardTranslation.Y = offsetY;
            ArtworkScale.ScaleX = scale;
            ArtworkScale.ScaleY = scale;
            return;
        }

        var duration = new Duration(TimeSpan.FromMilliseconds(milliseconds));
        var storyboard = new Storyboard();
        AddAnimation(storyboard, CardTranslation, nameof(CardTranslation.Y), offsetY, duration);
        AddAnimation(storyboard, ArtworkScale, nameof(ArtworkScale.ScaleX), scale, duration);
        AddAnimation(storyboard, ArtworkScale, nameof(ArtworkScale.ScaleY), scale, duration);
        storyboard.Begin();
    }

    private static void AddAnimation(Storyboard storyboard, DependencyObject target, string property, double value, Duration duration)
    {
        var animation = new DoubleAnimation { To = value, Duration = duration, EnableDependentAnimation = true };
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, property);
        storyboard.Children.Add(animation);
    }

    private static string SelectedStatusText()
    {
        try
        {
            var value = new ResourceLoader().GetString("Common_Selected");
            return string.IsNullOrWhiteSpace(value) ? "Selected" : value;
        }
        catch
        {
            return "Selected";
        }
    }
}
