using System;
using Microsoft.UI.Xaml;

namespace Koukei.UI.Helpers;

internal static class MediaCardLayout
{
    // Keep artwork proportions when the card reserves space around its content.
    public static double InsetArtworkHeight(double cardWidth, double fullWidthHeight)
    {
        if (cardWidth <= 0) return 0;
        var inset = Microsoft.UI.Xaml.Application.Current?.Resources.TryGetValue("KoukeiMediaCardInset", out var value) == true
            && value is Thickness padding ? padding.Left + padding.Right : 0;
        return Math.Max(0, cardWidth - inset) * fullWidthHeight / cardWidth;
    }
}
