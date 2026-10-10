using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Koukei.UI.Controls;

public sealed partial class CreditArtwork : UserControl
{
    public static readonly DependencyProperty ImagePathProperty = DependencyProperty.Register(nameof(ImagePath), typeof(string), typeof(CreditArtwork), new PropertyMetadata(null, OnImageChanged));
    public static readonly DependencyProperty StretchProperty = DependencyProperty.Register(nameof(Stretch), typeof(Stretch), typeof(CreditArtwork), new PropertyMetadata(Stretch.UniformToFill));
    public CreditArtwork() => InitializeComponent();
    public static readonly DependencyProperty DecodeWidthProperty = DependencyProperty.Register(nameof(DecodeWidth), typeof(double), typeof(CreditArtwork), new PropertyMetadata(0d, OnImageChanged));
    public double DecodeWidth { get => (double)GetValue(DecodeWidthProperty); set => SetValue(DecodeWidthProperty, value); }
    public string? ImagePath { get => (string?)GetValue(ImagePathProperty); set => SetValue(ImagePathProperty, value); }
    public Stretch Stretch { get => (Stretch)GetValue(StretchProperty); set => SetValue(StretchProperty, value); }
    private static void OnImageChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var control = (CreditArtwork)sender;
        if (control.IsLoaded) control.LoadPicture();
    }
    private void Artwork_Loaded(object sender, RoutedEventArgs e) => LoadPicture();
    private void Artwork_Unloaded(object sender, RoutedEventArgs e) => Picture.Source = null;
    private void Picture_ImageFailed(object sender, ExceptionRoutedEventArgs e) { Picture.Source = null; Placeholder.Visibility = Visibility.Visible; }
    private void Picture_ImageOpened(object sender, RoutedEventArgs e) => Placeholder.Visibility = Visibility.Collapsed;
    private void LoadPicture()
    {
        Picture.Source = null;
        Placeholder.Visibility = Visibility.Visible;
        // The catalog is local-only. Do not fetch remote artwork while browsing.
        if (!Uri.TryCreate(ImagePath, UriKind.Absolute, out var uri) || !uri.IsFile) return;
        try
        {
            var size = DecodeWidth > 0 ? DecodeWidth : (double)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiCreditDecodeWidth"];
            Picture.Source = new BitmapImage { DecodePixelWidth = (int)size, UriSource = uri };
        }
        catch (ArgumentException) { }
    }
}
