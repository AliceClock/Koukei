using System;
using Koukei.UI.Helpers;
using Koukei.UI.Navigation;
using Koukei.UI.Pages;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.Windows.ApplicationModel.Resources;
using Windows.Graphics;

namespace Koukei.UI;

public sealed partial class MediaOrganizationWindow : Window
{
    private static MediaOrganizationWindow? _current;

    /// <summary>The open management window, so pickers it shows are owned by it rather than the main window.</summary>
    internal static Window? Active => _current;
    private readonly ResourceLoader _resourceLoader = new();
    private bool _isClosed;
    private bool _isNavigating;
    private bool _isClosePromptActive;
    private bool _allowClose;
    private bool _returnFocusAfterClose;
    private MediaOrganizationNavigationRoute? _pendingRoute;

    private MediaOrganizationWindow()
    {
        InitializeComponent();
        WindowOwnership.AttachToMainWindow(this);
        Title = GetResourceString("MediaOrganization_WindowTitle", "Media management");
        AppWindow.Title = Title;
        ManagementTitleBar.Title = Title;
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(ManagementTitleBar);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        WindowOwnership.MoveAndResizeOnMainWindowDisplay(this, new SizeInt32(1320, 840));
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsMaximizable = true;
            presenter.IsMinimizable = true;
            presenter.IsResizable = true;
        }

        WindowRoot.RequestedTheme = ThemeHelper.RootTheme;
        ThemeHelper.ThemeChanged += ThemeHelper_ThemeChanged;
        AppWindow.Closing += AppWindow_Closing;
        AppWindow.Changed += ManagementWindow_Changed;
        WindowRoot.Loaded += (_, _) => ApplyMinimumWindowSize();
        Closed += MediaOrganizationWindow_Closed;
    }

    public static void Show(MediaOrganizationNavigationRoute? route = null)
    {
        var window = _current;
        if (window is null || window._isClosed)
        {
            window = new MediaOrganizationWindow();
            _current = window;
        }

        window.Navigate(route ?? MediaOrganizationNavigationRoute.Inbox);
        window.Activate();
    }

    private async void Navigate(MediaOrganizationNavigationRoute route)
    {
        if (_isNavigating)
        {
            _pendingRoute = route;
            return;
        }

        if (OrganizationFrame.Content is MediaOrganizationPage { Route: { } currentRoute } &&
            (ReferenceEquals(route, currentRoute) ||
             route.IsGlobalInbox && currentRoute.IsGlobalInbox))
        {
            return;
        }

        _isNavigating = true;
        try
        {
            if (OrganizationFrame.Content is MediaOrganizationPage currentPage &&
                !await currentPage.ConfirmNavigationAsync())
            {
                return;
            }

            NavigationTransitionInfo transition = MotionHelper.AnimationsEnabled
                ? new EntranceNavigationTransitionInfo()
                : new SuppressNavigationTransitionInfo();
            OrganizationFrame.Navigate(typeof(MediaOrganizationPage), route, transition);
            OrganizationFrame.BackStack.Clear();
        }
        finally
        {
            _isNavigating = false;
            if (_pendingRoute is { } pending)
            {
                _pendingRoute = null;
                Navigate(pending);
            }
        }
    }

    private async void AppWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        _returnFocusAfterClose |= WindowOwnership.ShouldReturnFocusToMainWindow(this);
        if (_allowClose || _isClosed ||
            OrganizationFrame.Content is not MediaOrganizationPage page)
        {
            return;
        }

        args.Cancel = true;
        if (_isClosePromptActive)
        {
            return;
        }

        _isClosePromptActive = true;
        try
        {
            if (await page.ConfirmNavigationAsync())
            {
                _allowClose = true;
                Close();
            }
        }
        finally
        {
            _isClosePromptActive = false;
        }
    }

    private void ThemeHelper_ThemeChanged(object? sender, AppThemeChangedEventArgs args)
    {
        if (_isClosed)
        {
            return;
        }

        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_isClosed)
            {
                WindowRoot.RequestedTheme = args.RequestedTheme;
            }
        });
    }

    private void ManagementWindow_Changed(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (args.DidSizeChange || args.DidPositionChange || args.DidPresenterChange) ApplyMinimumWindowSize();
    }

    private void ApplyMinimumWindowSize()
    {
        if (AppWindow.Presenter is not OverlappedPresenter presenter || AppWindow.ClientSize.Width <= 0) return;
        var scale = WindowRoot.XamlRoot?.RasterizationScale ?? 1d;
        var width = (int)Math.Ceiling(ResponsiveLayout.MediaManagementWindowMinimumWidth * scale) + Math.Max(0, AppWindow.Size.Width - AppWindow.ClientSize.Width);
        var height = (int)Math.Ceiling(ResponsiveLayout.MediaManagementWindowMinimumHeight * scale) + Math.Max(0, AppWindow.Size.Height - AppWindow.ClientSize.Height);
        if (presenter.PreferredMinimumWidth != width) presenter.PreferredMinimumWidth = width;
        if (presenter.PreferredMinimumHeight != height) presenter.PreferredMinimumHeight = height;
    }

    private void MediaOrganizationWindow_Closed(object sender, WindowEventArgs args)
    {
        _isClosed = true;
        ThemeHelper.ThemeChanged -= ThemeHelper_ThemeChanged;
        AppWindow.Closing -= AppWindow_Closing;
        AppWindow.Changed -= ManagementWindow_Changed;
        Closed -= MediaOrganizationWindow_Closed;
        if (ReferenceEquals(_current, this))
        {
            _current = null;
        }
        if (_returnFocusAfterClose) WindowOwnership.ReturnFocusToMainWindow();
    }

    private string GetResourceString(string key, string fallback)
    {
        var value = _resourceLoader.GetString(key);
        return string.IsNullOrWhiteSpace(value) ? fallback : value;
    }
}
