using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Koukei.UI.Controls;

/// <summary>Show the media type until the corresponding image has actually decoded.</summary>
public sealed partial class ArtworkPlaceholder : UserControl
{
    public ArtworkPlaceholder() => InitializeComponent();

    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(ImageSource), typeof(ArtworkPlaceholder),
        new PropertyMetadata(null, (sender, args) =>
            ((ArtworkPlaceholder)sender).LoadImage((ImageSource?)args.NewValue)));

    public ImageSource? Source
    {
        get => (ImageSource?)GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    public Stretch ImageStretch
    {
        get => Photo.Stretch;
        set => Photo.Stretch = value;
    }

    public bool IsVideo
    {
        get => VideoTile.Visibility == Visibility.Visible;
        set
        {
            VideoTile.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            AudioTile.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    public UIElement? Badge
    {
        get => BadgeHost.Child;
        set => BadgeHost.Child = value;
    }

    public static readonly DependencyProperty PlaceholderOpacityProperty = DependencyProperty.Register(
        nameof(PlaceholderOpacity), typeof(double), typeof(ArtworkPlaceholder),
        new PropertyMetadata(1d, (sender, args) =>
            ((ArtworkPlaceholder)sender).Fallback.Opacity = (double)args.NewValue));

    public double PlaceholderOpacity
    {
        get => (double)GetValue(PlaceholderOpacityProperty);
        set => SetValue(PlaceholderOpacityProperty, value);
    }

    private void LoadImage(ImageSource? image)
    {
        // Reset recycled rows before assigning the next image, including a cached synchronous hit.
        BadgeHost.Visibility = Visibility.Collapsed;
        Fallback.Visibility = Visibility.Visible;
        Photo.Source = image;
    }

    private void Photo_Opened(object sender, RoutedEventArgs e)
    {
        Fallback.Visibility = Visibility.Collapsed;
        BadgeHost.Visibility = Visibility.Visible;
    }

    private void Photo_Failed(object sender, ExceptionRoutedEventArgs e) => Source = null;
}
