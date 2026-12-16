using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Koukei.UI.Helpers;

// Native caption buttons and the seek bars need colours from the video's theme,
// even when the containing window is light. XAML controls use ThemeResource directly.
internal sealed class PlayerThemePalette
{
    private readonly ResourceDictionary _theme = ThemeHelper.Palette(ElementTheme.Dark);

    private Color Read(string key) => ((SolidColorBrush)_theme[key]).Color;

    public Color Foreground => Read("KoukeiOnImageTextBrush");
    public Color MutedForeground => Read("KoukeiVideoMutedBrush");
    public Color ButtonHoverBackground => Read("KoukeiSubtleHoverBrush");
    public Color ButtonPressedBackground => Read("KoukeiSubtlePressedBrush");
    public Color ButtonHoverForeground => Read("KoukeiSubtleHoverForegroundBrush");
    public Color SliderTrack => Read("KoukeiTimelineTrackBrush");
    public Color SliderTrackHover => Read("KoukeiVideoTrackHoverBrush");
    public Color Progress => Read("KoukeiTimelineProgressBrush");
    public Color ProgressHover => Read("KoukeiVideoProgressHoverBrush");
    public Color AccentHover => Read("KoukeiAccentHoverBrush");
}
