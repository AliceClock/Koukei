using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace Koukei.UI.Helpers;

internal static class TitleBarHelper
{
    public static void ApplySystemThemeToCaptionButtons(Window window, ElementTheme currentTheme)
    {
        var palette = ThemeHelper.Palette(currentTheme);
        Windows.UI.Color Read(string key) => ((SolidColorBrush)palette[key]).Color;
        var bar = window.AppWindow.TitleBar;
        bar.ButtonForegroundColor = Read("KoukeiTextPrimaryBrush");
        bar.ButtonInactiveForegroundColor = Read("KoukeiTextSecondaryBrush");
        bar.ButtonHoverForegroundColor = bar.ButtonPressedForegroundColor = Read("KoukeiSubtleHoverForegroundBrush");
        bar.ButtonHoverBackgroundColor = Read("KoukeiSubtleHoverBrush");
        bar.ButtonPressedBackgroundColor = Read("KoukeiSubtlePressedBrush");
    }
}
