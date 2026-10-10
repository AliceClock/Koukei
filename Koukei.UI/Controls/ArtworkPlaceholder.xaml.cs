using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace Koukei.UI.Controls;

/// <summary>Shared, theme-aware vector artwork; never contributes intrinsic image dimensions to layout.</summary>
public sealed partial class ArtworkPlaceholder : UserControl
{
    public ArtworkPlaceholder() => InitializeComponent();

    private void Surface_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        Landscape.Width = e.NewSize.Width;
        Landscape.Height = e.NewSize.Height;
        Surface.Clip = new RectangleGeometry { Rect = new Rect(0, 0, e.NewSize.Width, e.NewSize.Height) };
    }
}
