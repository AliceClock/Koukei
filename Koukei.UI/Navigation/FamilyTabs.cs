using Koukei.Application.Models;
using Koukei.UI.Helpers;
using Koukei.UI.Pages;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;

namespace Koukei.UI.Navigation;

/// <summary>
/// Switches between the tabs of the 视频 / 音频 pages. A tab switch replaces the current
/// tab in the back stack, so Back leaves the family instead of stepping through tabs.
/// </summary>
internal static class FamilyTabs
{
    public static void Open(Frame frame, MediaLibraryItemKind family, MediaLibraryCategory? category)
    {
        var transition = MotionHelper.AnimationsEnabled
            ? new EntranceNavigationTransitionInfo()
            : (NavigationTransitionInfo)new SuppressNavigationTransitionInfo();
        var navigated = category is { } concrete
            ? frame.Navigate(typeof(MediaCategoryPage), new MediaLibraryNavigationRoute(family, concrete), transition)
            : frame.Navigate(typeof(PlaylistsPage), new PlaylistsNavigationRoute(family), transition);
        if (navigated && frame.BackStack.Count > 0 &&
            frame.BackStack[^1].SourcePageType is { } previous &&
            (previous == typeof(MediaCategoryPage) || previous == typeof(PlaylistsPage)))
        {
            frame.BackStack.RemoveAt(frame.BackStack.Count - 1);
        }
    }
}
