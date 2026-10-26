using System;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Graphics;

namespace Koukei.UI.Helpers;

/// <summary>
/// The window frame shared by 添加媒体 and 媒体管理. Both windows show the same media workspace, so they
/// get the same owner, tall title bar, default size and minimum size.
/// </summary>
internal static class MediaWorkspaceWindowFrame
{
    public static void Apply(Window window, TitleBar titleBar, string title)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(titleBar);
        WindowOwnership.AttachToMainWindow(window);
        window.Title = title;
        window.AppWindow.Title = title;
        titleBar.Title = title;
        window.ExtendsContentIntoTitleBar = true;
        window.SetTitleBar(titleBar);
        window.AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        // In effective pixels; the helper scales to the display and keeps the window inside its work area.
        WindowOwnership.MoveAndResizeOnMainWindowDisplay(window, new SizeInt32(
            (int)ResponsiveLayout.MediaWorkspaceWindowWidth,
            (int)ResponsiveLayout.MediaWorkspaceWindowHeight));
        if (window.AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsMaximizable = true;
            presenter.IsMinimizable = true;
            presenter.IsResizable = true;
        }
    }

    /// <summary>Keeps the client area at least the workspace minimum; call on load and whenever the window changes.</summary>
    public static void ApplyMinimumSize(Window window, FrameworkElement root)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(root);
        var appWindow = window.AppWindow;
        if (appWindow.Presenter is not OverlappedPresenter presenter) return;
        var clientSize = appWindow.ClientSize;
        if (clientSize.Width <= 0 || clientSize.Height <= 0) return;

        var scale = root.XamlRoot?.RasterizationScale ?? 1d;
        var width = (int)Math.Ceiling(ResponsiveLayout.MediaWorkspaceWindowMinimumWidth * scale) + Math.Max(0, appWindow.Size.Width - clientSize.Width);
        var height = (int)Math.Ceiling(ResponsiveLayout.MediaWorkspaceWindowMinimumHeight * scale) + Math.Max(0, appWindow.Size.Height - clientSize.Height);
        if (presenter.PreferredMinimumWidth != width) presenter.PreferredMinimumWidth = width;
        if (presenter.PreferredMinimumHeight != height) presenter.PreferredMinimumHeight = height;
    }
}
