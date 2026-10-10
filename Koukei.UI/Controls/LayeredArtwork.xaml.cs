using Koukei.UI.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Automation.Peers;

namespace Koukei.UI.Controls;

public sealed partial class LayeredArtwork : UserControl
{
    public static readonly DependencyProperty FrontSourceProperty = DependencyProperty.Register(
        nameof(FrontSource), typeof(ImageSource), typeof(LayeredArtwork), new PropertyMetadata(null));

    public static readonly DependencyProperty MiddleSourceProperty = DependencyProperty.Register(
        nameof(MiddleSource), typeof(ImageSource), typeof(LayeredArtwork), new PropertyMetadata(null));

    public static readonly DependencyProperty BackSourceProperty = DependencyProperty.Register(
        nameof(BackSource), typeof(ImageSource), typeof(LayeredArtwork), new PropertyMetadata(null));

    public static readonly DependencyProperty AccessibleNameProperty = DependencyProperty.Register(
        nameof(AccessibleName), typeof(string), typeof(LayeredArtwork), new PropertyMetadata(string.Empty));

    public LayeredArtwork()
    {
        InitializeComponent();
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new ArtworkAutomationPeer(this);

    private sealed class ArtworkAutomationPeer(LayeredArtwork owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override string GetClassNameCore() => nameof(LayeredArtwork);
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Image;
    }

    public ImageSource? FrontSource
    {
        get => (ImageSource?)GetValue(FrontSourceProperty);
        set => SetValue(FrontSourceProperty, value);
    }

    public ImageSource? MiddleSource
    {
        get => (ImageSource?)GetValue(MiddleSourceProperty);
        set => SetValue(MiddleSourceProperty, value);
    }

    public ImageSource? BackSource
    {
        get => (ImageSource?)GetValue(BackSourceProperty);
        set => SetValue(BackSourceProperty, value);
    }

    public string AccessibleName
    {
        get => (string)GetValue(AccessibleNameProperty);
        set => SetValue(AccessibleNameProperty, value);
    }

    private void Root_PointerEntered(object sender, PointerRoutedEventArgs e) =>
        VisualStateManager.GoToState(this, "PointerOver", MotionHelper.AnimationsEnabled);

    private void Root_PointerExited(object sender, PointerRoutedEventArgs e) =>
        VisualStateManager.GoToState(this, "Resting", MotionHelper.AnimationsEnabled);
}
