using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace Koukei.UI.Controls;

public enum ThemePreviewMode
{
    System,
    Light,
    Dark
}

/// <summary>A token-drawn miniature of the app in one theme, or both halves for the system setting.</summary>
public sealed partial class ThemePreview : UserControl
{
    public static readonly DependencyProperty ModeProperty = DependencyProperty.Register(
        nameof(Mode), typeof(ThemePreviewMode), typeof(ThemePreview),
        new PropertyMetadata(ThemePreviewMode.System, (sender, _) => ((ThemePreview)sender).UpdateScenes()));

    public ThemePreview()
    {
        InitializeComponent();
        UpdateScenes();
    }

    public ThemePreviewMode Mode
    {
        get => (ThemePreviewMode)GetValue(ModeProperty);
        set => SetValue(ModeProperty, value);
    }

    private void Surface_SizeChanged(object sender, SizeChangedEventArgs args) => UpdateScenes();

    private void UpdateScenes()
    {
        LightScene.Visibility = Mode == ThemePreviewMode.Dark ? Visibility.Collapsed : Visibility.Visible;
        DarkScene.Visibility = Mode == ThemePreviewMode.Light ? Visibility.Collapsed : Visibility.Visible;
        var width = Surface.ActualWidth;
        var height = Surface.ActualHeight;
        Surface.Clip = new RectangleGeometry { Rect = new Rect(0, 0, width, height) };
        // System: light on the left, dark on the right, meeting at the middle.
        DarkScene.Clip = Mode == ThemePreviewMode.System
            ? new RectangleGeometry { Rect = new Rect(width / 2, 0, width / 2, height) }
            : null;
    }
}
