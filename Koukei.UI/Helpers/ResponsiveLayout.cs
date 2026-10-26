using Microsoft.UI.Xaml;

namespace Koukei.UI.Helpers;

public enum UiBreakpoint
{
    Compact,
    Medium,
    Expanded,
    Wide
}

public readonly record struct HeaderCommandLayout(
    double SearchWidth,
    bool ShowSortLabel,
    bool ShowImportLabel);

public static class ResponsiveLayout
{
    public const double CompactUpperBound = 640;
    public const double MediaContentCompactUpperBound = 480;
    public const double MediumUpperBound = 960;
    public const double ExpandedUpperBound = 1280;
    public const double MainWindowMinimumWidth = MediaContentCompactUpperBound;
    public const double MainWindowMinimumHeight = 520;
    // 添加媒体 and 媒体管理 share one window frame (MediaWorkspaceWindowFrame): the same default and minimum size.
    public const double MediaWorkspaceWindowWidth = 1200;
    public const double MediaWorkspaceWindowHeight = 760;
    public const double MediaWorkspaceWindowMinimumWidth = 560;
    public const double MediaWorkspaceWindowMinimumHeight = 480;

    public static UiBreakpoint Resolve(double availableWidth)
    {
        if (availableWidth < CompactUpperBound)
        {
            return UiBreakpoint.Compact;
        }

        if (availableWidth < MediumUpperBound)
        {
            return UiBreakpoint.Medium;
        }

        return availableWidth < ExpandedUpperBound
            ? UiBreakpoint.Expanded
            : UiBreakpoint.Wide;
    }

    public static HeaderCommandLayout GetHeaderCommandLayout(UiBreakpoint breakpoint) =>
        breakpoint == UiBreakpoint.Compact
            ? new HeaderCommandLayout(SearchWidth: 180, ShowSortLabel: false, ShowImportLabel: false)
            : new HeaderCommandLayout(SearchWidth: 280, ShowSortLabel: true, ShowImportLabel: true);

    public static UiBreakpoint ResolveMediaContent(double availableWidth)
    {
        var breakpoint = Resolve(availableWidth);
        return breakpoint == UiBreakpoint.Compact &&
            availableWidth >= MediaContentCompactUpperBound
                ? UiBreakpoint.Medium
                : breakpoint;
    }

    public static string GetPagePaddingResourceKey(UiBreakpoint breakpoint) => breakpoint switch
    {
        UiBreakpoint.Compact => "KoukeiPagePaddingCompact",
        UiBreakpoint.Medium or UiBreakpoint.Expanded => "KoukeiPagePaddingMedium",
        _ => "KoukeiPagePaddingWide"
    };

    public static Thickness GetPagePadding(UiBreakpoint breakpoint)
    {
        var key = GetPagePaddingResourceKey(breakpoint);
        return Microsoft.UI.Xaml.Application.Current.Resources.TryGetValue(key, out var resource) && resource is Thickness padding
            ? padding
            : default;
    }
}
