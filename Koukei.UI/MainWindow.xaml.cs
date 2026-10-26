using Koukei.Audio;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.UI.Controls;
using Koukei.UI.Helpers;
using Koukei.UI.Navigation;
using Koukei.UI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.Windows.ApplicationModel.Resources;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Koukei.UI.Pages;
using Microsoft.UI.Dispatching;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using VirtualKey = Windows.System.VirtualKey;

namespace Koukei.UI;

public sealed class HorizontalResizeHandle : ContentControl
{
    public HorizontalResizeHandle()
    {
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);
    }
}

public sealed partial class MainWindow : Window
{
    private readonly record struct PlaybackQueueFocusSnapshot(string? FilePath, int Index);

    private enum AudioShortcutCommand
    {
        TogglePlayback,
        SeekBackward,
        SeekForward,
        VolumeUp,
        VolumeDown,
        ToggleMute,
        Previous,
        Next,
        ToggleShuffle,
        CycleRepeat
    }

    private const double PlaybackQueueDefaultWidth = 340;
    private const double PlaybackQueueMinimumWidth = 260;
    private const double PlaybackQueueMaximumWidth = 640;
    private const double PlaybackQueueResizeHandleWidth = 8;
    private const string PlaybackQueueWidthSettingKey = "PlaybackQueueSidebarWidth";
    private static readonly TimeSpan PlaybackLoadingFeedbackDelay = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan PlaybackLoadingMinimumVisibleDuration = TimeSpan.FromMilliseconds(180);
    private const double AudioShortcutVolumeStep = 5;
    private const int VirtualKeyMediaNextTrack = 0xB0;
    private const int VirtualKeyMediaPreviousTrack = 0xB1;
    private const int VirtualKeyVolumeMute = 0xAD;
    private const int VirtualKeyVolumeDown = 0xAE;
    private const int VirtualKeyVolumeUp = 0xAF;
    private const int VirtualKeyMediaPlayPause = 0xB3;
    private readonly PlaybackCoordinator _playbackCoordinator;
    private readonly SystemMediaSession _systemMedia;
    private readonly PlaybackPowerSession _playbackPower;
    private readonly ResourceLoader _resourceLoader = new();
    private readonly UISettings _uiSettings = new();
    private AudioPlaybackState _audioPlaybackState = AudioPlaybackState.Empty;
    private CancellationTokenSource? _audioPlayerBarMotionCancellation;
    private CancellationTokenSource? _audioLoadingFeedbackCancellation;
    private DateTimeOffset? _audioLoadingFeedbackShownAt;
    private bool _isAudioExpanded => RootFrame.Content is AudioPlayerPage;
    private readonly AudioPlayerSession _audioSession;
    private bool _isClosed;
    private bool _isAudioPlayerBarVisible;
    private bool _isAudioPlayerReady;
    private bool _isAudioSeekDragging;
    private bool _isAudioVolumeAdjusting;
    private bool _isAudioVolumeSliderInputHooked;
    private bool _isUpdatingAudioControls;
    private bool _isAudioLoadingFeedbackRequested;
    private bool _isAudioLoadingFeedbackEnding;
    private bool _isSystemColorsSubscribed;
    private bool _isPlaybackQueueSidebarOpen => PlaybackQueuePopup?.IsOpen == true;
    private bool _isPlaybackQueueSidebarBusy;
    private bool _playbackQueueShowsItems;
    private int _trackedPlaybackQueueCurrentIndex = -1;
    private string? _trackedPlaybackQueueCurrentPath;
    private int _playbackQueueDragOriginalIndex = -1;
    private double _playbackQueueSidebarWidth = PlaybackQueueDefaultWidth;
    private double _shellResponsiveWidth;
    private uint? _playbackQueueResizePointerId;
    private double _playbackQueueResizeStartX;
    private double _playbackQueueResizeStartWidth;
    private long _audioMetadataVersion;
    private long _audioArtworkMotionVersion;
    private string? _audioArtworkPath;
    private string? _displayedAudioMediaPath;
    private long _displayedAudioPositionSecond = -1;
    private string _requestedAudioPlayPauseGlyph = "\uE768";
    private string _requestedAudioMuteGlyph = "\uE767";
    private bool _displayedShuffleEnabled;
    private AudioRepeatMode _displayedRepeatMode = AudioRepeatMode.Off;
    private PlaybackQueueSidebarItem? _playbackQueueDraggedItem;
    private Control? _playbackQueueFocusRestoreElement;


    public ObservableCollection<PlaybackQueueSidebarItem> PlaybackQueueSidebarItems { get; } = [];

    public DispatcherQueue DispatchQueue;

    public NavigationView NavigationView => NavigationViewControl;

    public Action? NavigationViewLoaded;

    private OverlappedPresenter? WindowPresenter { get; }

    private OverlappedPresenterState CurrentWindowState { get; set; }

    // Flag to track if navigation was triggered by NavigationView to avoid circular updates
    private bool _isNavigatingFromNavView = false;
    private bool _isSynchronizingNavigationSelection;

    // Playlist library instance
    //private readonly PlaylistLibrary _playlistLibrary;

    public MainWindow()
    {
        this.InitializeComponent();
        InitializeMediaWorkspaces();
        NavigationViewControl.CompactModeThresholdWidth = ResponsiveLayout.CompactUpperBound;
        NavigationViewControl.ExpandedModeThresholdWidth = ResponsiveLayout.MediumUpperBound;
        MainRoot.AddHandler(
            UIElement.KeyDownEvent,
            new KeyEventHandler(MainRoot_KeyDown),
            handledEventsToo: true);
        MotionHelper.SetInstant(AudioPlayerBar, 0, new Vector3(0, 12, 0));
        MotionHelper.SetVisibleInstant(PlaybackQueueSidebarList, isVisible: false);
        MotionHelper.SetVisibleInstant(PlaybackQueueSidebarEmptyPanel, isVisible: true);
        _playbackCoordinator = App.Services.GetRequiredService<PlaybackCoordinator>();
        _audioSession = App.Services.GetRequiredService<AudioPlayerSession>();
        _audioSession.Start(DispatcherQueue);
        _audioSession.StateChanged += AudioSession_StateChanged;
        _audioSession.PositionChanged += AudioSession_PositionChanged;
        _audioSession.MediaChanged += AudioSession_MediaChanged;
        _playbackCoordinator.PlaybackQueueChanged += PlaybackCoordinator_PlaybackQueueChanged;
        _playbackCoordinator.AudioPlaybackOptionsChanged += PlaybackCoordinator_AudioPlaybackOptionsChanged;
        Closed += MainWindow_Closed;
        AppWindow.Closing += MainWindow_Closing;
        MainRoot.ActualThemeChanged += MainRoot_ActualThemeChanged;
        SubscribeSystemAppearanceEvents();
        ApplyAudioSeekBarPalette();
        InitializeAudioPlayerAccessibility();
        RestorePlaybackQueueSidebarWidth();
        _isAudioPlayerReady = true;
        RefreshPlaybackQueue();
        SetWindowProperties();
        _systemMedia = new SystemMediaSession(WinRT.Interop.WindowNative.GetWindowHandle(this), DispatcherQueue, _playbackCoordinator, _audioSession);
        _playbackPower = new PlaybackPowerSession(DispatcherQueue, _playbackCoordinator, _audioSession);
        DispatchQueue = DispatcherQueue.GetForCurrentThread();

        // Initialize playlist library
        //_playlistLibrary = new PlaylistLibrary();

        RootFrame.Navigated += OnRootFrameNavigated;
        RootFrame.NavigationFailed += OnNavigationFailed;
        NavigationViewControl.SelectedItem = Home;

        if (AppWindow.Presenter is not OverlappedPresenter windowPresenter)
        {
            return;
        }
        WindowPresenter = windowPresenter;
        CurrentWindowState = WindowPresenter.State;
        ApplyMinimumWindowSize();
        AdjustNavigationViewMargin(force: true);
        AppWindow.Changed += MainWindow_AppWindowChanged;
    }

    private void MainWindow_AppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        AdjustNavigationViewMargin();
        if (args.DidPositionChange || args.DidPresenterChange)
        {
            ApplyMinimumWindowSize();
        }
    }

    private void ApplyMinimumWindowSize()
    {
        if (WindowPresenter is null)
        {
            return;
        }

        var rasterizationScale = MainRoot.XamlRoot?.RasterizationScale ?? 1d;
        var nonClientWidth = Math.Max(0, AppWindow.Size.Width - AppWindow.ClientSize.Width);
        var nonClientHeight = Math.Max(0, AppWindow.Size.Height - AppWindow.ClientSize.Height);
        var minimumWidth = (int)Math.Ceiling(
            ResponsiveLayout.MainWindowMinimumWidth * rasterizationScale) + nonClientWidth;
        var minimumHeight = (int)Math.Ceiling(
            ResponsiveLayout.MainWindowMinimumHeight * rasterizationScale) + nonClientHeight;

        if (WindowPresenter.PreferredMinimumWidth != minimumWidth)
        {
            WindowPresenter.PreferredMinimumWidth = minimumWidth;
        }

        if (WindowPresenter.PreferredMinimumHeight != minimumHeight)
        {
            WindowPresenter.PreferredMinimumHeight = minimumHeight;
        }
    }

    private void AdjustNavigationViewMargin(bool? force = null)
    {
        if (WindowPresenter is null ||
            (WindowPresenter.State == CurrentWindowState && force is not true))
        {
            return;
        }

        NavigationView.Margin = WindowPresenter.State == OverlappedPresenterState.Maximized
            ? new Thickness(0, -1, 0, 0)
            : new Thickness(0, -2, 0, 0);
        CurrentWindowState = WindowPresenter.State;
    }

    private void SetWindowProperties()
    {
        this.Title = "Koukei";
        this.ExtendsContentIntoTitleBar = true;
        this.SetTitleBar(TitleBar);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
    }

    private void OnPaneDisplayModeChanged(NavigationView sender, NavigationViewDisplayModeChangedEventArgs args)
    {
        TitleBar.IsPaneToggleButtonVisible = sender.PaneDisplayMode != NavigationViewPaneDisplayMode.Top;
        // Like the NavigationView's own content grid: the card is rounded and outlined on the
        // left only while a pane sits beside it.
        var paneBeside = args.DisplayMode != NavigationViewDisplayMode.Minimal;
        PageCard.CornerRadius = paneBeside ? new CornerRadius(8, 0, 0, 0) : new CornerRadius(0);
        PageCard.BorderThickness = paneBeside ? new Thickness(1, 1, 0, 0) : new Thickness(0, 1, 0, 0);
        RefreshAudioPlayerNavigationLayout();
    }

    private void OnNavigationPaneVisibilityChanged(NavigationView sender, object args)
    {
        RefreshAudioPlayerNavigationLayout();
    }

    private void RefreshAudioPlayerNavigationLayout()
    {
        if (!_isClosed && CompactPlayerLayout is not null && RootFrame is not null)
        {
            UpdateAudioPlayerResponsiveLayout(RootFrame.ActualWidth);
        }
    }

    public Frame GetRootFrame()
    {
        RootFrame.Language = Windows.Globalization.ApplicationLanguages.Languages[0];
        return RootFrame;
    }

    private static void OnNavigationFailed(object sender, NavigationFailedEventArgs e)
    {
        App.WriteStartupDiagnostic("Failed to load Page " + e.SourcePageType.FullName, e.Exception);
        throw new InvalidOperationException("Failed to load Page " + e.SourcePageType.FullName, e.Exception);
    }

    public void Navigate(Type pageType, object? targetPageArguments = null, NavigationTransitionInfo? navigationTransitionInfo = null)
    {
        if (IsCurrentNavigationTarget(pageType, targetPageArguments))
        {
            return;
        }

        var transition = !MotionHelper.AnimationsEnabled
            ? new SuppressNavigationTransitionInfo()
            : navigationTransitionInfo ?? new EntranceNavigationTransitionInfo();
        RootFrame.Navigate(pageType, targetPageArguments, transition);
    }

    private bool IsCurrentNavigationTarget(Type pageType, object? targetPageArguments)
    {
        if (RootFrame.CurrentSourcePageType != pageType)
        {
            return false;
        }

        if (targetPageArguments is MediaLibraryNavigationRoute requestedRoute)
        {
            return RootFrame.Content is MediaCategoryPage { Route: { } currentRoute } &&
                currentRoute == requestedRoute;
        }

        if (targetPageArguments is MediaCollectionNavigationRoute requestedCollectionRoute)
        {
            return RootFrame.Content is MediaCollectionDetailPage { Route: { } currentCollectionRoute } &&
                currentCollectionRoute == requestedCollectionRoute;
        }


        if (targetPageArguments is MediaDetailNavigationRoute requestedDetailRoute)
        {
            return RootFrame.Content is MediaDetailPage { Route: { } currentDetailRoute } &&
                currentDetailRoute == requestedDetailRoute;
        }

        if (targetPageArguments is VideoDetailNavigationRoute requestedVideoRoute)
        {
            return RootFrame.Content is VideoDetailPage { Route: { } currentVideoRoute } &&
                currentVideoRoute == requestedVideoRoute;
        }

        return true;
    }

    //#region Playlist Navigation Management

    ///// <summary>
    ///// Refreshes playlist navigation sub-items
    ///// </summary>
    //public void RefreshPlaylistNavItems(IEnumerable<(Guid Id, string Name)> playlists)
    //{
    //    Playlists.MenuItems.Clear();
    //    foreach (var (id, name) in playlists)
    //    {
    //        var item = new NavigationViewItem
    //        {
    //            Content = name,
    //            Tag = id,
    //            Icon = new FontIcon { Glyph = "\uE90B" }
    //        };
    //        Playlists.MenuItems.Add(item);
    //    }
    //}

    ///// <summary>
    ///// Adds a single playlist navigation item
    ///// </summary>
    //public void AddPlaylistNavItem(Guid id, string name)
    //{
    //    var item = new NavigationViewItem
    //    {
    //        Content = name,
    //        Tag = id,
    //        Icon = new FontIcon { Glyph = "\uE90B" }
    //    };
    //    Playlists.MenuItems.Add(item);
    //}

    ///// <summary>
    ///// Removes a single playlist navigation item
    ///// </summary>
    //public void RemovePlaylistNavItem(Guid id)
    //{
    //    var item = Playlists.MenuItems
    //        .OfType<NavigationViewItem>()
    //        .FirstOrDefault(i => i.Tag is Guid tag && tag == id);
    //    if (item != null)
    //    {
    //        Playlists.MenuItems.Remove(item);
    //    }
    //}

    ///// <summary>
    ///// Updates the name of a playlist navigation item
    ///// </summary>
    //public void UpdatePlaylistNavItemName(Guid id, string newName)
    //{
    //    var item = Playlists.MenuItems
    //        .OfType<NavigationViewItem>()
    //        .FirstOrDefault(i => i.Tag is Guid tag && tag == id);
    //    if (item != null)
    //    {
    //        item.Content = newName;
    //    }
    //}

    ///// <summary>
    ///// Selects the specified playlist navigation item
    ///// </summary>
    //public void SelectPlaylistNavItem(Guid id)
    //{
    //    var item = Playlists.MenuItems
    //        .OfType<NavigationViewItem>()
    //        .FirstOrDefault(i => i.Tag is Guid tag && tag == id);
    //    if (item == null) return;
    //    Playlists.IsExpanded = true;
    //    _isNavigatingFromNavView = true;
    //    NavigationViewControl.SelectedItem = item;
    //}

    //#endregion

    public void EnsureNavigationSelection(string id)
    {
        if (string.IsNullOrWhiteSpace(id) ||
            !TryFindNavigationItem(NavigationView.MenuItems, id, out var item, out var ancestors))
        {
            return;
        }

        foreach (var ancestor in ancestors)
        {
            ancestor.IsExpanded = true;
        }

        SynchronizeNavigationSelection(item);
    }

    private static bool TryFindNavigationItem(
        IList<object> items,
        string id,
        out NavigationViewItem item,
        out IReadOnlyList<NavigationViewItem> ancestors)
    {
        var path = new List<NavigationViewItem>();
        if (TryFindNavigationItem(items, id, path, out item))
        {
            ancestors = path;
            return true;
        }

        ancestors = [];
        item = null!;
        return false;
    }

    private static bool TryFindNavigationItem(
        IList<object> items,
        string id,
        List<NavigationViewItem> path,
        out NavigationViewItem result)
    {
        foreach (var rawItem in items)
        {
            if (rawItem is not NavigationViewItem item)
            {
                continue;
            }

            var itemNavigationKey = item.Tag as string;
            if (string.Equals(itemNavigationKey, id, StringComparison.Ordinal))
            {
                result = item;
                return true;
            }

            path.Add(item);
            if (TryFindNavigationItem(item.MenuItems, id, path, out result))
            {
                return true;
            }

            path.RemoveAt(path.Count - 1);
        }

        result = null!;
        return false;
    }

    private void OnNavigationViewControlLoaded(object sender, RoutedEventArgs e)
    {
        // Follow the shell's actual corner shape, including Minimal/Top visual states.
        // Clip the page host, not individual banners, so full-bleed artwork stays inside it.
        for (DependencyObject parent = VisualTreeHelper.GetParent(RootFrame);
             parent is not null && parent != NavigationViewControl;
             parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is Grid { Name: "ContentGrid" })
            {
                RootFrame.SetBinding(RoundedClip.CornerRadiusProperty, new Microsoft.UI.Xaml.Data.Binding
                {
                    Source = PageCard,
                    Path = new PropertyPath(nameof(Grid.CornerRadius)),
                    Mode = Microsoft.UI.Xaml.Data.BindingMode.OneWay
                });
                break;
            }
        }

        // Delay necessary to ensure NavigationView visual state can match navigation
        Task.Delay(500).ContinueWith(_ => this.NavigationViewLoaded?.Invoke(), TaskScheduler.FromCurrentSynchronizationContext());

        var navigationView = sender as NavigationView;
        if (navigationView?.SettingsItem is DependencyObject settingsItem)
        {
            AutomationProperties.SetAutomationId(settingsItem, "NavSettings");
        }
        navigationView?.RegisterPropertyChangedCallback(NavigationView.IsPaneOpenProperty, OnIsPaneOpenChanged);
        if (navigationView is not null)
        {
            UpdateShellResponsiveLayout(navigationView.ActualWidth);
        }

        // Load playlists after NavigationView is loaded
        //_ = LoadPlaylistsAsync();
    }

    /// <summary>
    /// Loads playlists and displays them in NavigationView
    /// </summary>
    //private async Task LoadPlaylistsAsync()
    //{
    //    try
    //    {
    //        var playlists = await _playlistLibrary.GetAllPlaylistsAsync(loadItems: false);
    //        var playlistItems = playlists.Select(p => (p.Id, p.Name)).ToList();

    //        // Update NavigationView on UI thread
    //        DispatcherQueue.TryEnqueue(() =>
    //        {
    //            RefreshPlaylistNavItems(playlistItems);
    //        });
    //    }
    //    catch (Exception ex)
    //    {
    //        System.Diagnostics.Debug.WriteLine($"Failed to load playlists: {ex.Message}");
    //    }
    //}

    private static void OnIsPaneOpenChanged(DependencyObject sender, DependencyProperty dp)
    {
        if (sender is not NavigationView navigationView)
        {
            return;
        }

        var announcementText = navigationView.IsPaneOpen ? "Navigation Pane Opened" : "Navigation Pane Closed";
    }

    private void OnNavigationViewSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (_isSynchronizingNavigationSelection)
        {
            return;
        }

        if (args.IsSettingsSelected)
        {
            if (RootFrame.CurrentSourcePageType == typeof(SettingsPage))
            {
                return;
            }
            _isNavigatingFromNavView = true;
            Navigate(typeof(SettingsPage));
        }
        else
        {
            var selectedItem = args.SelectedItemContainer;
            if (selectedItem?.Tag is "all-playlists")
            {
                _isNavigatingFromNavView = true;
                Navigate(typeof(PlaylistsPage), new PlaylistsNavigationRoute(MediaLibraryItemKind.Unknown));
                return;
            }
            if (selectedItem?.Tag is string primary && PrimaryMediaCategories.All.Contains(primary))
            {
                _isNavigatingFromNavView = true;
                Navigate(typeof(MediaCategoryPage), new MediaLibraryNavigationRoute(primary));
                return;
            }
            if (selectedItem == VideoLibrary || selectedItem == AudioLibrary)
            {
                // 视频 and 音频 open on the tab the user last had open in that family.
                var family = selectedItem == AudioLibrary
                    ? MediaLibraryItemKind.Audio
                    : MediaLibraryItemKind.Video;
                if (CurrentFamily() == family)
                {
                    return;
                }

                _isNavigatingFromNavView = true;
                if (_lastFamilyTarget.TryGetValue(family, out var target) && target is PlaylistsNavigationRoute)
                {
                    Navigate(typeof(PlaylistsPage), target);
                }
                else
                {
                    Navigate(typeof(MediaCategoryPage), target ?? new MediaLibraryNavigationRoute(
                        family,
                        family == MediaLibraryItemKind.Audio ? MediaLibraryCategory.Music : MediaLibraryCategory.Movie));
                }

                return;
            }

            if (selectedItem == Home)
            {
                if (RootFrame.CurrentSourcePageType == typeof(HomePage))
                {
                    return;
                }
                _isNavigatingFromNavView = true;
                Navigate(typeof(HomePage));
            }
            //else if (selectedItem?.Tag is Guid playlistId)
            //{
            //    // Playlist sub-item clicked
            //    _isNavigatingFromNavView = true;
            //    Navigate(typeof(PlaylistDetailPage), playlistId);
            //}
        }
    }

    private void OnRootFrameNavigated(object sender, NavigationEventArgs e)
    {
        // Update back button visibility
        TitleBar.IsBackButtonVisible = RootFrame.CanGoBack;
        ApplyAudioPlaybackState(_audioSession.State, 0);

        // If navigation was not triggered by NavigationView (e.g., back navigation), 
        // need to sync NavigationView's selected item
        if (!_isNavigatingFromNavView)
        {
            var pageType = e.SourcePageType;

            if (pageType == typeof(MediaCategoryPage) &&
                e.Parameter is MediaLibraryNavigationRoute mediaRoute)
            {
                SynchronizeMediaNavigationSelection(mediaRoute);
            }
            else if (pageType == typeof(MediaCategoryPage) &&
                e.Parameter is MediaCollectionAddItemsNavigationRoute addItemsRoute)
            {
                SynchronizeCollectionOwnerNavigationSelection(addItemsRoute.OwnerRoute);
            }
            else if (pageType == typeof(MediaCollectionDetailPage) &&
                e.Parameter is MediaCollectionNavigationRoute collectionRoute)
            {
                SynchronizeCollectionOwnerNavigationSelection(collectionRoute.OwnerRoute);
            }
            else if (pageType == typeof(MediaDetailPage) &&
                e.Parameter is MediaDetailNavigationRoute detailRoute)
            {
                SynchronizeCollectionOwnerNavigationSelection(detailRoute.OwnerRoute);
            }
            else if (pageType == typeof(VideoDetailPage) &&
                e.Parameter is VideoDetailNavigationRoute videoRoute)
            {
                SynchronizeCollectionOwnerNavigationSelection(videoRoute.OwnerRoute);
            }
            else if (pageType == typeof(PersonDetailPage) &&
                e.Parameter is PersonDetailNavigationRoute personRoute)
            {
                SynchronizeMediaNavigationSelection(personRoute.LibraryRoute);
            }
            else if (pageType == typeof(HomePage))
            {
                SynchronizeNavigationSelection(Home);
            }
            else if (pageType == typeof(StudioDetailPage) && e.Parameter is StudioDetailNavigationRoute studioRoute)
            {
                SynchronizeMediaNavigationSelection(studioRoute.LibraryRoute);
            }
            else if (pageType == typeof(PlaylistsPage) && e.Parameter is PlaylistsNavigationRoute playlistsRoute)
            {
                SynchronizeNavigationSelection(playlistsRoute.Family == MediaLibraryItemKind.Unknown ? _allPlaylists : FamilyNavigationItem(playlistsRoute.Family));
            }
            //else if (pageType == typeof(PlaylistDetailPage))
            //{
            //    // Select the corresponding playlist sub-item
            //    if (e.Parameter is Guid playlistId)
            //    {
            //        var subItem = Playlists.MenuItems
            //            .OfType<NavigationViewItem>()
            //            .FirstOrDefault(i => i.Tag is Guid tag && tag == playlistId);
            //        if (subItem != null)
            //        {
            //            Playlists.IsExpanded = true;
            //            NavigationViewControl.SelectedItem = subItem;
            //        }
            //        else
            //        {
            //            NavigationViewControl.SelectedItem = Playlists;
            //        }
            //    }
            //    else
            //    {
            //        NavigationViewControl.SelectedItem = Playlists;
            //    }
            //}
            else if (pageType == typeof(SettingsPage))
            {
                SynchronizeNavigationSelection(NavigationViewControl.SettingsItem);
            }
        }

        // 需处理 has no navigation item; nothing stays highlighted while it is open.
        if (e.SourcePageType == typeof(MediaAttentionPage))
        {

            _isSynchronizingNavigationSelection = true;
            try { NavigationViewControl.SelectedItem = null; }
            finally { _isSynchronizingNavigationSelection = false; }
        }

        // Reset flag
        _isNavigatingFromNavView = false;
        RememberFamilyTarget(e.Parameter);
        UpdateShellPageBar();
        // Frame.Navigated runs before the page's OnNavigatedTo, where pages build their bar.
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.High, UpdateShellPageBar);
        ApplyShellResponsiveLayoutToCurrentPage();
    }

    private void SynchronizeMediaNavigationSelection(MediaLibraryNavigationRoute route) =>
        SynchronizeNavigationSelection(route.PrimaryCategory is { } key && _workspaces.TryGetValue(key, out var workspace) ? workspace : FamilyNavigationItem(route.Family));

    private NavigationViewItem FamilyNavigationItem(MediaLibraryItemKind family) =>
        family == MediaLibraryItemKind.Audio ? AudioLibrary : VideoLibrary;

    private readonly Dictionary<MediaLibraryItemKind, object> _lastFamilyTarget = [];

    private MediaLibraryItemKind? CurrentFamily() => RootFrame.Content switch
    {
        MediaCategoryPage { Route: { } route } => route.Family,
        PlaylistsPage { Route: { } route } => route.Family,
        _ => null
    };

    /// <summary>Remembers the tab a family page was left on, so 视频 / 音频 reopen it.</summary>
    private void RememberFamilyTarget(object? parameter)
    {
        switch (parameter)
        {
            case MediaLibraryNavigationRoute { Category: not null } route:
                _lastFamilyTarget[route.Family] = route;
                break;
            case PlaylistsNavigationRoute route:
                _lastFamilyTarget[route.Family] = route;
                break;
        }
    }

    /// <summary>
    /// Shows the current page's tabs and commands on the window surface above the content
    /// card. Pages without a bar get the card right below the title bar.
    /// </summary>
    private void UpdateShellPageBar()
    {
        var bar = (RootFrame.Content as IShellPageBarProvider)?.ShellPageBar;
        if (!ReferenceEquals(ShellPageBarHost.Content, bar))
        {
            ShellPageBarHost.Content = bar;
        }

        ShellPageBarHost.Visibility = bar is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SynchronizeCollectionOwnerNavigationSelection(object ownerRoute)
    {
        if (ownerRoute is MediaLibraryNavigationRoute mediaRoute)
        {
            SynchronizeMediaNavigationSelection(mediaRoute);
        }
    }

    private void SynchronizeNavigationSelection(object? item)
    {
        if (item is null || ReferenceEquals(NavigationViewControl.SelectedItem, item))
        {
            return;
        }

        _isSynchronizingNavigationSelection = true;
        try
        {
            NavigationViewControl.SelectedItem = item;
            if (item is NavigationViewItem navigationItem)
            {
                navigationItem.IsSelected = true;
            }
        }
        finally
        {
            _isSynchronizingNavigationSelection = false;
        }
    }

    private void TitleBar_PaneToggleRequested(TitleBar sender, object args)
    {
        NavigationViewControl.IsPaneOpen = !NavigationViewControl.IsPaneOpen;
    }

    private void TitleBar_BackRequested(TitleBar sender, object args)
    {
        if (this.RootFrame.CanGoBack)
        {
            NavigationTransitionInfo transition = MotionHelper.AnimationsEnabled
                ? new SlideNavigationTransitionInfo
                {
                    Effect = SlideNavigationTransitionEffect.FromLeft
                }
                : new SuppressNavigationTransitionInfo();
            this.RootFrame.GoBack(transition);
        }
    }

    private void MainRoot_ActualThemeChanged(FrameworkElement sender, object args)
    {
        ApplyAudioSeekBarPalette();
    }

    private void MainWindow_SystemColorsChanged(UISettings sender, object args)
    {
        ReapplyAudioPaletteFromSystem();
    }

    private void SubscribeSystemAppearanceEvents()
    {
        try
        {
            _uiSettings.ColorValuesChanged += MainWindow_SystemColorsChanged;
            _isSystemColorsSubscribed = true;
        }
        catch (System.Runtime.InteropServices.COMException ex)
        {
            Debug.WriteLine($"UISettings.ColorValuesChanged is unavailable: 0x{ex.HResult:X8}");
        }
    }

    private void UnsubscribeSystemAppearanceEvents()
    {
        if (_isSystemColorsSubscribed)
        {
            try
            {
                _uiSettings.ColorValuesChanged -= MainWindow_SystemColorsChanged;
            }
            catch (System.Runtime.InteropServices.COMException ex)
            {
                Debug.WriteLine($"Failed to remove UISettings.ColorValuesChanged: 0x{ex.HResult:X8}");
            }
            finally
            {
                _isSystemColorsSubscribed = false;
            }
        }
    }

    private void ReapplyAudioPaletteFromSystem()
    {
        if (_isClosed)
        {
            return;
        }

        _ = DispatcherQueue.TryEnqueue(() =>
        {
            if (!_isClosed)
            {
                ApplyAudioSeekBarPalette();
            }
        });
    }

    private void ApplyAudioSeekBarPalette()
    {
        var resolvedTheme = MainRoot.ActualTheme is ElementTheme.Light or ElementTheme.Dark
            ? MainRoot.ActualTheme
            : ThemeHelper.ActualTheme;
        var palette = resolvedTheme == ElementTheme.Light
            ? PlayerThemePalette.Light
            : PlayerThemePalette.Dark;
        palette = palette.WithSystemAccent();

        CompactAudioSeekBar.ApplyPalette(
            palette.SliderTrack,
            palette.Accent,
            palette.SliderThumb,
            palette.ChapterMarker,
            palette.AccentHover);
        // Playback progress carries the brand gradient (AGENTS §5.2, §14.1); solid in high contrast.
        if (Microsoft.UI.Xaml.Application.Current.Resources["KoukeiBrandGradientBrush"] is Brush progress)
        {
            CompactAudioSeekBar.ProgressBrush = progress;
        }
    }

    private void InitializeAudioPlayerAccessibility()
    {
        SetButtonDescription(
            CompactPlayPauseButton,
            "AudioPlayer_Play",
            "Play",
            "AudioPlayer_ShortcutPlayPause",
            "Space / Ctrl+P");
        SetButtonDescription(
            CompactShuffleButton,
            "AudioPlayer_Shuffle",
            "Shuffle",
            "AudioPlayer_ShortcutShuffle",
            "S / Ctrl+Shift+S");
        SetButtonDescription(
            CompactPreviousButton,
            "AudioPlayer_Previous",
            "Previous",
            "AudioPlayer_ShortcutPrevious",
            "Page Up / Ctrl+Left");
        SetButtonDescription(
            CompactNextButton,
            "AudioPlayer_Next",
            "Next",
            "AudioPlayer_ShortcutNext",
            "Page Down / Ctrl+Right");
        SetButtonDescription(
            CompactRepeatButton,
            "AudioPlayer_Repeat",
            "Repeat",
            "AudioPlayer_ShortcutRepeat",
            "R / Ctrl+Shift+R");
        UpdateAudioVolumeButtonDescription();
        SetButtonDescription(CompactMoreButton, "AudioPlayer_More", "More playback options");
        SetButtonDescription(AudioNowPlayingButton, "AudioPlayer_Expand", "Open player details");
        SetButtonDescription(AudioCloseButton, "AudioPlayer_Close", "Close audio player");

        AutomationProperties.SetName(
            CompactAudioSeekBar,
            GetAudioPlayerString("AudioPlayer_Seek", "Playback position"));
        ToolTipService.SetToolTip(
            CompactAudioSeekBar,
            FormatAudioShortcutToolTip(
                GetAudioPlayerString("AudioPlayer_Seek", "Playback position"),
                GetAudioPlayerString(
                    "AudioPlayer_ShortcutSeek",
                    "Left / Right")));
    }

    private void SetButtonDescription(
        FrameworkElement element,
        string resourceKey,
        string fallback,
        string? shortcutResourceKey = null,
        string? shortcutFallback = null)
    {
        var value = GetAudioPlayerString(resourceKey, fallback);
        var toolTip = shortcutResourceKey is null
            ? value
            : FormatAudioShortcutToolTip(
                value,
                GetAudioPlayerString(shortcutResourceKey, shortcutFallback ?? string.Empty));
        ToolTipService.SetToolTip(element, toolTip);
        AutomationProperties.SetName(element, value);
    }

    private static string FormatAudioShortcutToolTip(string action, string shortcut)
    {
        return string.IsNullOrWhiteSpace(shortcut)
            ? action
            : $"{action}  ({shortcut})";
    }

    private string GetAudioPlayerString(string resourceKey, string fallback)
    {
        var value = _resourceLoader.GetString(resourceKey);
        return string.IsNullOrWhiteSpace(value) ? fallback : value;
    }

    private void PlaybackCoordinator_PlaybackQueueChanged(object? sender, EventArgs args)
    {
        if (!_isClosed)
        {
            _ = DispatcherQueue.TryEnqueue(RefreshPlaybackQueue);
        }
    }

    private void PlaybackCoordinator_AudioPlaybackOptionsChanged(object? sender, EventArgs args)
    {
        if (!_isClosed)
        {
            _ = DispatcherQueue.TryEnqueue(UpdateAudioPlaybackModeControls);
        }
    }

    private void RefreshPlaybackQueue()
    {
        if (_isClosed)
        {
            return;
        }

        UpdateAudioPlaybackModeControls();
        RefreshCurrentAudioTitleFromQueue();
        if (_isPlaybackQueueSidebarOpen)
        {
            RefreshPlaybackQueueSidebar();
        }
    }

    private void RefreshCurrentAudioTitleFromQueue()
    {
        var currentItem = _playbackCoordinator.PlaybackQueue.FirstOrDefault(
            item => item.IsCurrent && item.Kind == MediaLibraryItemKind.Audio);
        if (currentItem is not null)
        {
            ApplyAudioTitle(currentItem.Title, currentItem.FilePath);
            if (currentItem.MediaId is not null)
            {
                ApplyAudioArtistAndAlbum(
                    string.IsNullOrWhiteSpace(currentItem.Artist)
                        ? GetAudioPlayerString("AudioPlayer_UnknownArtist", "Unknown artist")
                        : currentItem.Artist,
                    string.IsNullOrWhiteSpace(currentItem.Album)
                        ? GetAudioPlayerString("AudioPlayer_UnknownAlbum", "Unknown album")
                        : currentItem.Album);

                var artworkAlreadyMatches = string.Equals(
                        _audioArtworkPath,
                        currentItem.ThumbnailPath,
                        StringComparison.OrdinalIgnoreCase) &&
                    CompactArtworkImage.Source is not null;
                if (!artworkAlreadyMatches)
                {
                    ClearAudioArtwork();
                    _ = ApplyAudioArtworkFromPathAsync(
                        currentItem.ThumbnailPath,
                        _audioMetadataVersion);
                }
            }
        }
    }

    private void UpdateAudioPlaybackModeControls()
    {
        if (_isClosed)
        {
            return;
        }

        var isShuffleEnabled = _playbackCoordinator.IsShuffleEnabled;
        var repeatMode = _playbackCoordinator.RepeatMode;
        var isRepeatEnabled = repeatMode != AudioRepeatMode.Off;

        if (_displayedShuffleEnabled != isShuffleEnabled)
        {
            _displayedShuffleEnabled = isShuffleEnabled;
            _ = MotionHelper.CrossFadeAsync(
                isShuffleEnabled ? CompactShuffleInactiveIcon : CompactShuffleActiveIcon,
                isShuffleEnabled ? CompactShuffleActiveIcon : CompactShuffleInactiveIcon,
                MotionPreset.Fast,
                MotionDirection.None);
        }

        var repeatGlyph = repeatMode == AudioRepeatMode.One ? "\uE8ED" : "\uE8EE";
        if (_displayedRepeatMode != repeatMode)
        {
            _displayedRepeatMode = repeatMode;
            if (!string.Equals(CompactRepeatActiveGlyph.Glyph, repeatGlyph, StringComparison.Ordinal))
            {
                _ = MotionHelper.SwapContentAsync(
                    CompactRepeatActiveGlyph,
                    () => CompactRepeatActiveGlyph.Glyph = repeatGlyph,
                    MotionPreset.Fast);
            }

            _ = MotionHelper.CrossFadeAsync(
                isRepeatEnabled ? CompactRepeatInactiveIcon : CompactRepeatActiveIcon,
                isRepeatEnabled ? CompactRepeatActiveIcon : CompactRepeatInactiveIcon,
                MotionPreset.Fast,
                MotionDirection.None);
        }

        CompactMoreRepeatIcon.Glyph = repeatMode == AudioRepeatMode.One
            ? "\uE8ED"
            : "\uE8EE";
        CompactShuffleButton.IsEnabled = _playbackCoordinator.PlaybackQueue.Count > 0;
        CompactRepeatButton.IsEnabled = _playbackCoordinator.PlaybackQueue.Count > 0;
        CompactPreviousButton.IsEnabled = _playbackCoordinator.CanPlayPrevious;
        CompactNextButton.IsEnabled = _playbackCoordinator.CanPlayNext;
        CompactMoreShuffleItem.IsEnabled = CompactShuffleButton.IsEnabled;
        CompactMoreRepeatItem.IsEnabled = CompactRepeatButton.IsEnabled;
        CompactMorePreviousItem.IsEnabled = CompactPreviousButton.IsEnabled;
        CompactMoreNextItem.IsEnabled = CompactNextButton.IsEnabled;

        AutomationProperties.SetName(
            CompactShuffleButton,
            GetAudioPlayerString("AudioPlayer_Shuffle", "Shuffle"));
        var shuffleAction = GetAudioPlayerString(
            isShuffleEnabled ? "AudioPlayer_ShuffleDisable" : "AudioPlayer_ShuffleEnable",
            isShuffleEnabled ? "Turn shuffle off" : "Turn shuffle on");
        ToolTipService.SetToolTip(
            CompactShuffleButton,
            FormatAudioShortcutToolTip(
                shuffleAction,
                GetAudioPlayerString(
                    "AudioPlayer_ShortcutShuffle",
                    "S / Ctrl+Shift+S")));
        CompactMoreShuffleItem.Text = shuffleAction;
        AutomationProperties.SetItemStatus(
            CompactShuffleButton,
            GetAudioPlayerString(
                isShuffleEnabled ? "AudioPlayer_StateOn" : "AudioPlayer_StateOff",
                isShuffleEnabled ? "On" : "Off"));

        AutomationProperties.SetName(
            CompactRepeatButton,
            GetAudioPlayerString("AudioPlayer_Repeat", "Repeat"));
        var repeatAction = GetAudioPlayerString(
            repeatMode switch
            {
                AudioRepeatMode.All => "AudioPlayer_RepeatOneEnable",
                AudioRepeatMode.One => "AudioPlayer_RepeatDisable",
                _ => "AudioPlayer_RepeatEnable"
            },
            repeatMode switch
            {
                AudioRepeatMode.All => "Switch to repeat one",
                AudioRepeatMode.One => "Turn repeat off",
                _ => "Turn repeat all on"
            });
        ToolTipService.SetToolTip(
            CompactRepeatButton,
            FormatAudioShortcutToolTip(
                repeatAction,
                GetAudioPlayerString(
                    "AudioPlayer_ShortcutRepeat",
                    "R / Ctrl+Shift+R")));
        CompactMoreRepeatItem.Text = repeatAction;
        AutomationProperties.SetItemStatus(
            CompactRepeatButton,
            GetAudioPlayerString(
                repeatMode switch
                {
                    AudioRepeatMode.All => "AudioPlayer_RepeatStateAll",
                    AudioRepeatMode.One => "AudioPlayer_RepeatStateOne",
                    _ => "AudioPlayer_StateOff"
                },
                repeatMode switch
                {
                    AudioRepeatMode.All => "Repeat all",
                    AudioRepeatMode.One => "Repeat one",
                    _ => "Off"
                }));
    }

    private void ApplyAudioPlaybackState(AudioPlaybackState state, long stateTimestamp)
    {
        if (_isClosed) return;
        _audioPlaybackState = state;
        UpdateAudioLoadingFeedback(state.Status == AudioPlaybackStatus.Loading);
        SetAudioPlayerBarVisible(_audioSession.HasMedia && RootFrame.Content is not AudioPlayerPage, animate: false);
        if (!_audioSession.HasMedia) { ClearAudioArtwork(); return; }
        _isUpdatingAudioControls = true;
        try
        {
            CompactAudioSeekBar.Maximum = Math.Max(1, state.Duration);
            CompactAudioSeekBar.IsEnabled = _audioSession.CanSeek;
            if (!_isAudioSeekDragging) UpdateAudioSeekVisual(_audioSession.Position);
            CompactDurationText.Text = FormatMediaTime(state.Duration);
            if (CompactVolumeSlider is not null) CompactVolumeSlider.Value = _audioSession.Volume;
            if (CompactVolumeValueText is not null) CompactVolumeValueText.Text = $"{_audioSession.Volume:0}%";
            var playing = state.Status == AudioPlaybackStatus.Playing;
            SetAudioPlayPauseGlyph(playing ? "\uE769" : "\uE768");
            SetDynamicButtonDescription(CompactPlayPauseButton,
                GetAudioPlayerString(playing ? "AudioPlayer_Pause" : "AudioPlayer_Play", playing ? "Pause" : "Play"),
                GetAudioPlayerString("AudioPlayer_ShortcutPlayPause", "Space / Ctrl+P"));
            SetAudioMuteGlyph(state.IsMuted || _audioSession.Volume <= 0 ? "\uE74F" : "\uE767");
            UpdateAudioVolumeButtonDescription();
            CompactPlayPauseButton.IsEnabled = CompactMuteButton.IsEnabled = _audioSession.CanControl;
            if (CompactVolumeSlider is not null) CompactVolumeSlider.IsEnabled = _audioSession.CanControl;
        }
        finally { _isUpdatingAudioControls = false; }
    }

    private void SetAudioPlayPauseGlyph(string glyph)
    {
        if (string.Equals(_requestedAudioPlayPauseGlyph, glyph, StringComparison.Ordinal))
        {
            return;
        }

        _requestedAudioPlayPauseGlyph = glyph;
        _ = MotionHelper.SwapContentAsync(
            CompactPlayPauseIcon,
            () =>
            {
                if (string.Equals(_requestedAudioPlayPauseGlyph, glyph, StringComparison.Ordinal))
                {
                    CompactPlayPauseIcon.Glyph = glyph;
                }
            },
            MotionPreset.Fast);
    }

    private void SetAudioMuteGlyph(string glyph)
    {
        if (string.Equals(_requestedAudioMuteGlyph, glyph, StringComparison.Ordinal))
        {
            return;
        }

        _requestedAudioMuteGlyph = glyph;
        _ = MotionHelper.SwapContentAsync(
            CompactMuteIcon,
            () =>
            {
                if (string.Equals(_requestedAudioMuteGlyph, glyph, StringComparison.Ordinal))
                {
                    CompactMuteIcon.Glyph = glyph;
                }
            },
            MotionPreset.Fast);
    }

    private void UpdateAudioLoadingFeedback(bool isLoading)
    {
        _isAudioLoadingFeedbackRequested = isLoading;
        if (isLoading)
        {
            if (_audioLoadingFeedbackCancellation is not null &&
                !_isAudioLoadingFeedbackEnding)
            {
                return;
            }

            if (_audioLoadingFeedbackCancellation is { } previousCancellation)
            {
                _audioLoadingFeedbackCancellation = null;
                previousCancellation.Cancel();
                previousCancellation.Dispose();
            }

            _isAudioLoadingFeedbackEnding = false;
            var cancellation = new CancellationTokenSource();
            _audioLoadingFeedbackCancellation = cancellation;
            if (CompactPlaybackLoadingRing.Visibility == Visibility.Visible)
            {
                _audioLoadingFeedbackShownAt ??= DateTimeOffset.UtcNow;
                CompactPlaybackLoadingRing.IsActive = true;
            }
            else
            {
                _audioLoadingFeedbackShownAt = null;
                _ = ShowAudioLoadingFeedbackAfterDelayAsync(cancellation);
            }

            return;
        }

        if (!_isAudioLoadingFeedbackEnding &&
            _audioLoadingFeedbackCancellation is { } activeCancellation)
        {
            _isAudioLoadingFeedbackEnding = true;
            _ = EndAudioLoadingFeedbackAsync(activeCancellation);
        }
    }

    private async Task ShowAudioLoadingFeedbackAfterDelayAsync(
        CancellationTokenSource cancellation)
    {
        try
        {
            await Task.Delay(PlaybackLoadingFeedbackDelay, cancellation.Token);
            if (!ReferenceEquals(_audioLoadingFeedbackCancellation, cancellation) ||
                cancellation.IsCancellationRequested ||
                _isClosed)
            {
                return;
            }

            _audioLoadingFeedbackShownAt = DateTimeOffset.UtcNow;
            CompactPlaybackLoadingRing.IsActive = true;
            await MotionHelper.CrossFadeAsync(
                CompactPlayPauseIcon,
                CompactPlaybackLoadingRing,
                MotionPreset.Fast,
                MotionDirection.None,
                cancellation.Token);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task EndAudioLoadingFeedbackAsync(
        CancellationTokenSource cancellation)
    {
        if (!ReferenceEquals(_audioLoadingFeedbackCancellation, cancellation))
        {
            return;
        }

        cancellation.Cancel();
        var loadingWasShown =
            _audioLoadingFeedbackShownAt is not null &&
            CompactPlaybackLoadingRing.Visibility == Visibility.Visible;
        if (loadingWasShown && _audioLoadingFeedbackShownAt is { } shownAt)
        {
            var elapsed = DateTimeOffset.UtcNow - shownAt;
            var remaining = PlaybackLoadingMinimumVisibleDuration - elapsed;
            if (remaining > TimeSpan.Zero)
            {
                await Task.Delay(remaining);
            }
        }

        if (!ReferenceEquals(_audioLoadingFeedbackCancellation, cancellation))
        {
            return;
        }

        if (_isAudioLoadingFeedbackRequested)
        {
            _isAudioLoadingFeedbackEnding = false;
            return;
        }

        if (loadingWasShown)
        {
            CompactPlayPauseIcon.Glyph = _requestedAudioPlayPauseGlyph;
            await MotionHelper.CrossFadeAsync(
                CompactPlaybackLoadingRing,
                CompactPlayPauseIcon,
                MotionPreset.Fast,
                MotionDirection.None);
        }

        if (!ReferenceEquals(_audioLoadingFeedbackCancellation, cancellation))
        {
            return;
        }

        CompactPlaybackLoadingRing.IsActive = false;
        MotionHelper.SetVisibleInstant(CompactPlaybackLoadingRing, isVisible: false);
        _audioLoadingFeedbackShownAt = null;
        _audioLoadingFeedbackCancellation = null;
        _isAudioLoadingFeedbackEnding = false;
        cancellation.Dispose();
    }

    private static void SetDynamicButtonDescription(
        FrameworkElement element,
        string value,
        string? shortcut = null)
    {
        ToolTipService.SetToolTip(
            element,
            shortcut is null
                ? value
                : FormatAudioShortcutToolTip(value, shortcut));
        AutomationProperties.SetName(element, value);
    }

    private void UpdateAudioVolumeButtonDescription()
    {
        SetDynamicButtonDescription(
            CompactMuteButton,
            GetAudioPlayerString(
                "AudioPlayer_OpenVolume",
                "Open volume controls"),
            GetAudioPlayerString(
                "AudioPlayer_ShortcutVolume",
                "Up / Down · M"));
        AutomationProperties.SetItemStatus(CompactMuteButton, string.Empty);
    }

    private static void SetLiveRegionText(TextBlock element, string value)
    {
        if (string.Equals(element.Text, value, StringComparison.Ordinal))
        {
            return;
        }

        element.Text = value;
        var peer = FrameworkElementAutomationPeer.FromElement(element) ??
            FrameworkElementAutomationPeer.CreatePeerForElement(element);
        peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private async Task ApplyAudioMetadataAsync(AudioMediaMetadata metadata)
    {
        if (_isClosed)
        {
            return;
        }

        var version = ++_audioMetadataVersion;
        var hadPreviousMetadata = !string.IsNullOrWhiteSpace(_displayedAudioMediaPath);
        var mediaChanged = !string.Equals(
            _displayedAudioMediaPath,
            metadata.FilePath,
            StringComparison.OrdinalIgnoreCase);
        _displayedAudioMediaPath = metadata.FilePath;
        var currentQueueItem = _playbackCoordinator.PlaybackQueue.FirstOrDefault(
            item => item.IsCurrent &&
                item.Kind == MediaLibraryItemKind.Audio &&
                string.Equals(item.FilePath, metadata.FilePath, StringComparison.OrdinalIgnoreCase));
        var unknownArtist = GetAudioPlayerString("AudioPlayer_UnknownArtist", "Unknown artist");
        var artistSource = currentQueueItem?.MediaId is not null
            ? currentQueueItem.Artist
            : metadata.Artist;
        var albumSource = currentQueueItem?.MediaId is not null
            ? currentQueueItem.Album
            : metadata.Album;
        var artist = string.IsNullOrWhiteSpace(artistSource) ? unknownArtist : artistSource;
        var album = string.IsNullOrWhiteSpace(albumSource)
            ? GetAudioPlayerString("AudioPlayer_UnknownAlbum", "Unknown album")
            : albumSource;
        ApplyAudioMetadataText(
            currentQueueItem?.Title ?? metadata.Title,
            metadata.FilePath,
            artist,
            album,
            animate: mediaChanged,
            hadPreviousMetadata: hadPreviousMetadata);

        ClearAudioArtwork();

        if (currentQueueItem?.MediaId is { } mediaId)
        {
            var thumbnailPath = currentQueueItem.ThumbnailPath;
            if (string.IsNullOrWhiteSpace(thumbnailPath) ||
                !File.Exists(thumbnailPath))
            {
                thumbnailPath = await MediaThumbnailResolver.TryCreateAudioFromPlaybackMetadataAsync(
                    metadata.FilePath,
                    metadata);
                if (_isClosed || version != _audioMetadataVersion)
                {
                    return;
                }

                if (!string.Equals(
                        currentQueueItem.ThumbnailPath,
                        thumbnailPath,
                        StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        using var scope = App.Services.CreateScope();
                        var files = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
                        await files.SetThumbnailFileAsync(mediaId, thumbnailPath);
                        _playbackCoordinator.UpdateQueueItemThumbnail(
                            mediaId,
                            metadata.FilePath,
                            thumbnailPath);
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine(
                            $"Failed to persist audio artwork for '{metadata.FilePath}': {ex.Message}");
                    }
                }
            }

            await ApplyAudioArtworkFromPathAsync(thumbnailPath, version);
            return;
        }

        if (metadata.AlbumArt is not { Length: > 0 })
        {
            return;
        }

        try
        {
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(metadata.AlbumArt.AsBuffer());
            stream.Seek(0);
            var source = new BitmapImage
            {
                DecodePixelWidth = 440
            };
            await source.SetSourceAsync(stream);
            if (_isClosed || version != _audioMetadataVersion)
            {
                return;
            }

            ApplyAudioArtworkSource(source, artworkPath: null);
        }
        catch
        {
        }
    }

    private async Task ApplyAudioArtworkFromPathAsync(string? thumbnailPath, long version)
    {
        if (string.IsNullOrWhiteSpace(thumbnailPath) ||
            !File.Exists(thumbnailPath))
        {
            return;
        }

        try
        {
            var file = await StorageFile.GetFileFromPathAsync(thumbnailPath);
            using var stream = await file.OpenReadAsync();
            var source = new BitmapImage
            {
                DecodePixelWidth = 440
            };
            await source.SetSourceAsync(stream);
            if (_isClosed || version != _audioMetadataVersion)
            {
                return;
            }

            ApplyAudioArtworkSource(source, thumbnailPath);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(
                $"Failed to load persisted audio artwork '{thumbnailPath}': {ex.Message}");
        }
    }

    private void ApplyAudioArtistAndAlbum(string artist, string album)
    {
        CompactAudioArtistText.Text = artist;
        LongTextToolTip.SetText(CompactAudioArtistText, artist);
    }

    private void ApplyAudioMetadataText(string? title, string filePath, string artist, string album, bool animate, bool hadPreviousMetadata)
    {
        ApplyAudioTitle(title, filePath);
        ApplyAudioArtistAndAlbum(artist, album);
        MotionHelper.SetVisibleInstant(CompactAudioMetadataPanel, true);
    }

    private void ApplyAudioTitle(string? title, string filePath)
    {
        var displayTitle = string.IsNullOrWhiteSpace(title)
            ? Path.GetFileNameWithoutExtension(filePath)
            : title.Trim();
        CompactAudioTitleText.Text = displayTitle;
        var titleToolTipText = LongTextToolTip.CreateMediaText(displayTitle, filePath);
        LongTextToolTip.SetText(CompactAudioTitleText, titleToolTipText);
    }

    private void ClearAudioArtwork()
    {
        _audioArtworkMotionVersion++;
        _audioArtworkPath = null;
        CompactArtworkImage.Source = null;
        MotionHelper.SetVisibleInstant(CompactArtworkImage, false);
        MotionHelper.SetVisibleInstant(CompactArtworkFallback, true);
    }

    private void ApplyAudioArtworkSource(BitmapImage source, string? artworkPath)
    {
        _audioArtworkMotionVersion++;
        _audioArtworkPath = artworkPath;
        CompactArtworkImage.Source = source;
        _ = MotionHelper.CrossFadeAsync(CompactArtworkFallback, CompactArtworkImage, MotionPreset.Standard, MotionDirection.None);
    }

    private async void AudioPlayPauseButton_Click(object sender, RoutedEventArgs args)
    {
        await RunAudioCommandAsync(ToggleAudioPlaybackAsync);
    }

    private Task ToggleAudioPlaybackAsync() => _audioSession.TogglePlaybackAsync();

    private async void AudioMuteButton_Click(object sender, RoutedEventArgs args)
    {
        await RunAudioCommandAsync(ToggleAudioMuteAsync);
    }

    private Task ToggleAudioMuteAsync() => _audioSession.ToggleMuteAsync();

    private async void AudioPreviousButton_Click(object sender, RoutedEventArgs args)
    {
        await RunAudioCommandAsync(() => _playbackCoordinator.PlayPreviousAsync());
    }

    private async void AudioNextButton_Click(object sender, RoutedEventArgs args)
    {
        await RunAudioCommandAsync(() => _playbackCoordinator.PlayNextAsync());
    }

    private void AudioShuffleButton_Click(object sender, RoutedEventArgs args)
    {
        _playbackCoordinator.IsShuffleEnabled = !_playbackCoordinator.IsShuffleEnabled;
        UpdateAudioPlaybackModeControls();
    }

    private void AudioRepeatButton_Click(object sender, RoutedEventArgs args)
    {
        _playbackCoordinator.RepeatMode = _playbackCoordinator.RepeatMode switch
        {
            AudioRepeatMode.Off => AudioRepeatMode.All,
            AudioRepeatMode.All => AudioRepeatMode.One,
            _ => AudioRepeatMode.Off
        };
        UpdateAudioPlaybackModeControls();
    }

    public void TogglePlaybackQueueSidebar(MediaLibraryItemKind kind)
    {
        if (_isPlaybackQueueSidebarOpen)
        {
            SetPlaybackQueueSidebarVisible(false);
            return;
        }

        RefreshPlaybackQueueSidebar();
        SetPlaybackQueueSidebarVisible(true);
    }

    private void PlaybackQueueNavigationItem_Tapped(
        object sender,
        TappedRoutedEventArgs args)
    {
        ToggleDefaultPlaybackQueueSidebar();
        args.Handled = true;
    }

    private void PlaybackQueueNavigationItem_KeyDown(
        object sender,
        KeyRoutedEventArgs args)
    {
        if (args.Key is not (Windows.System.VirtualKey.Enter or Windows.System.VirtualKey.Space))
        {
            return;
        }

        ToggleDefaultPlaybackQueueSidebar();
        args.Handled = true;
    }

    private void ToggleDefaultPlaybackQueueSidebar()
    {
        TogglePlaybackQueueSidebar(MediaLibraryItemKind.Audio);
    }

    private void SetPlaybackQueueSidebarVisible(bool isVisible)
    {
        if (isVisible == _isPlaybackQueueSidebarOpen)
        {
            return;
        }

        if (isVisible)
        {
            _playbackQueueFocusRestoreElement =
                FocusManager.GetFocusedElement(MainRoot.XamlRoot) as Control ??
                PlaybackQueueNavigationItem;
            PlaybackQueuePopup.XamlRoot = MainRoot.XamlRoot;
            UpdatePlaybackQueueLayout(MainRoot.ActualWidth);
        }

        PlaybackQueuePopup.IsOpen = isVisible;
    }

    private void PlaybackQueuePopup_Opened(object sender, object args)
    {
        _ = DispatcherQueue.TryEnqueue(() =>
        {
            if (_isClosed || !_isPlaybackQueueSidebarOpen)
            {
                return;
            }

            var focusTarget = PlaybackQueueSidebarList.Visibility == Visibility.Visible
                ? (Control)PlaybackQueueSidebarList
                : PlaybackQueueSidebarCloseButton;
            focusTarget.Focus(FocusState.Programmatic);
            ScrollPlaybackQueueSidebarToCurrentItem(MotionIntent.InitialPosition);
        });
    }

    private void PlaybackQueuePopup_Closed(object sender, object args)
    {
        CompletePlaybackQueueResize();
        if (!_isClosed && !_isPlaybackQueueSidebarOpen)
        {
            RestorePlaybackQueueFocus();
        }
    }

    private void PlaybackQueuePopupRoot_KeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (!args.Handled && args.Key == VirtualKey.Escape)
        {
            SetPlaybackQueueSidebarVisible(false);
            args.Handled = true;
        }

        if (PlaybackQueuePopup.IsLightDismissEnabled)
        {
            return;
        }

        if (args.Handled || args.Key != VirtualKey.Tab)
        {
            return;
        }

        // Popup keeps its own tab scope even without light dismissal. Let keyboard users
        // leave this modeless panel at either end without closing the queue.
        var backwards = (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift) &
            CoreVirtualKeyStates.Down) != 0;
        var edge = backwards
            ? FocusManager.FindFirstFocusableElement(PlaybackQueuePopupRoot)
            : FocusManager.FindLastFocusableElement(PlaybackQueuePopupRoot);
        if (FocusManager.GetFocusedElement(MainRoot.XamlRoot) is not DependencyObject focused ||
            edge is not DependencyObject boundary || !IsDescendantOf(focused, boundary))
        {
            return;
        }

        var target = backwards
            ? FocusManager.FindLastFocusableElement(MainSurfaceBorder)
            : FocusManager.FindFirstFocusableElement(RootFrame);
        if (target is Control control && control.Focus(FocusState.Keyboard))
        {
            args.Handled = true;
        }
    }

    private void UpdatePlaybackQueueLayout(double availableWidth)
    {
        if (PlaybackQueuePopupRoot is null || RootFrame.ActualWidth <= 0 || RootFrame.ActualHeight <= 0)
        {
            return;
        }

        var hostWidth = RootFrame.ActualWidth;
        var isCompact = ResponsiveLayout.Resolve(availableWidth) is
            UiBreakpoint.Compact or UiBreakpoint.Medium;
        // Enter narrow mode with a fresh popup session so native light dismissal
        // installs its input handling before the queue is opened again.
        if (isCompact && !PlaybackQueuePopup.IsLightDismissEnabled && _isPlaybackQueueSidebarOpen)
        {
            SetPlaybackQueueSidebarVisible(false);
        }
        PlaybackQueuePopup.IsLightDismissEnabled = isCompact;
        PlaybackQueuePopup.LightDismissOverlayMode = isCompact
            ? LightDismissOverlayMode.On : LightDismissOverlayMode.Off;
        PlaybackQueuePopupRoot.TabFocusNavigation = isCompact
            ? KeyboardNavigationMode.Cycle : KeyboardNavigationMode.Local;
        var resizeWidth = PlaybackQueueResizeHandleWidth;
        PlaybackQueueSidebar.Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources[
            isCompact ? "KoukeiQueueDrawerStyle" : "KoukeiQueueDockStyle"];
        PlaybackQueueResizeColumn.Width = new GridLength(resizeWidth);
        PlaybackQueueResizeHandle.Visibility = Visibility.Visible;
        // The stored width describes the visible rounded panel in both modes.
        // Margins and the resize grip belong to the popup's surrounding space.
        var panelMargin = PlaybackQueueSidebar.Margin;
        var panelWidth = Math.Min(_playbackQueueSidebarWidth, GetPlaybackQueueMaximumPanelWidth(hostWidth, isCompact));
        PlaybackQueuePopupRoot.Width = Math.Min(hostWidth,
            panelWidth + panelMargin.Left + panelMargin.Right + resizeWidth);
        PlaybackQueuePopupRoot.Height = Math.Max(0, RootFrame.ActualHeight - GetAudioPlayerBottomInset());
        var origin = RootFrame.TransformToVisual(MainRoot).TransformPoint(default);
        PlaybackQueuePopup.HorizontalOffset = origin.X + hostWidth - PlaybackQueuePopupRoot.Width;
        PlaybackQueuePopup.VerticalOffset = origin.Y;
    }

    private void PlaybackQueueHost_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        UpdateAudioPlayerResponsiveLayout(args.NewSize.Width);
        UpdateAudioOverlayLayout();
    }

    private void RestorePlaybackQueueFocus()
    {
        _ = DispatcherQueue.TryEnqueue(() =>
        {
            if (_isClosed || _isPlaybackQueueSidebarOpen)
            {
                return;
            }

            var focusTarget = _playbackQueueFocusRestoreElement;
            _playbackQueueFocusRestoreElement = null;
            if (!TryFocusControl(focusTarget))
            {
                FocusMainSurface();
            }
        });
    }

    private static double GetPlaybackQueueMaximumPanelWidth(double hostWidth, bool isCompact)
    {
        var resources = Microsoft.UI.Xaml.Application.Current.Resources;
        var margin = (Thickness)resources[isCompact ? "KoukeiQueueDrawerMargin" : "KoukeiQueueDockMargin"];
        var outsideWidth = isCompact ? (double)resources["KoukeiQueueLightDismissMinimumWidth"] : 0;
        var resizeWidth = PlaybackQueueResizeHandleWidth;
        return Math.Max(0, Math.Min(PlaybackQueueMaximumWidth,
            hostWidth - margin.Left - margin.Right - resizeWidth - outsideWidth));
    }

    private static double ClampPlaybackQueueSidebarWidth(
        double requestedWidth,
        double windowWidth,
        bool isCompact)
    {
        var maximumWidth = GetPlaybackQueueMaximumPanelWidth(windowWidth, isCompact);
        return Math.Clamp(requestedWidth, Math.Min(PlaybackQueueMinimumWidth, maximumWidth), maximumWidth);
    }

    private void PlaybackQueueResizeHandle_PointerPressed(
        object sender,
        PointerRoutedEventArgs args)
    {
        var point = args.GetCurrentPoint(MainRoot);
        if (!point.Properties.IsLeftButtonPressed ||
            sender is not UIElement resizeHandle)
        {
            return;
        }

        _playbackQueueResizePointerId = args.Pointer.PointerId;
        _playbackQueueResizeStartX = point.Position.X;
        _playbackQueueResizeStartWidth = PlaybackQueueSidebar.ActualWidth;
        resizeHandle.CapturePointer(args.Pointer);
        PlaybackQueueResizeIndicator.Width = 2;
        args.Handled = true;
    }

    private void PlaybackQueueResizeHandle_KeyDown(
        object sender,
        KeyRoutedEventArgs args)
    {
        var widthDelta = args.Key switch
        {
            Windows.System.VirtualKey.Left => 24,
            Windows.System.VirtualKey.Right => -24,
            _ => 0
        };
        if (widthDelta == 0)
        {
            return;
        }

        _playbackQueueSidebarWidth = ClampPlaybackQueueSidebarWidth(
            PlaybackQueueSidebar.ActualWidth + widthDelta,
            RootFrame.ActualWidth,
            PlaybackQueuePopup.IsLightDismissEnabled);
        UpdatePlaybackQueueLayout(MainContentGrid.ActualWidth);
        SavePlaybackQueueSidebarWidth();
        args.Handled = true;
    }

    private void PlaybackQueueResizeHandle_PointerMoved(
        object sender,
        PointerRoutedEventArgs args)
    {
        if (_playbackQueueResizePointerId != args.Pointer.PointerId)
        {
            return;
        }

        var point = args.GetCurrentPoint(MainRoot);
        var requestedWidth = _playbackQueueResizeStartWidth +
            _playbackQueueResizeStartX -
            point.Position.X;
        _playbackQueueSidebarWidth = ClampPlaybackQueueSidebarWidth(
            requestedWidth,
            RootFrame.ActualWidth,
            PlaybackQueuePopup.IsLightDismissEnabled);
        UpdatePlaybackQueueLayout(MainContentGrid.ActualWidth);
        args.Handled = true;
    }

    private void PlaybackQueueResizeHandle_PointerReleased(
        object sender,
        PointerRoutedEventArgs args)
    {
        if (sender is UIElement resizeHandle)
        {
            resizeHandle.ReleasePointerCapture(args.Pointer);
        }
        CompletePlaybackQueueResize();
        args.Handled = true;
    }

    private void PlaybackQueueResizeHandle_PointerCanceled(
        object sender,
        PointerRoutedEventArgs args)
    {
        if (sender is UIElement resizeHandle)
        {
            resizeHandle.ReleasePointerCapture(args.Pointer);
        }
        CompletePlaybackQueueResize();
    }

    private void PlaybackQueueResizeHandle_PointerCaptureLost(
        object sender,
        PointerRoutedEventArgs args)
    {
        if (_playbackQueueResizePointerId == args.Pointer.PointerId)
        {
            CompletePlaybackQueueResize();
        }
    }

    private void CompletePlaybackQueueResize()
    {
        if (_playbackQueueResizePointerId is null)
        {
            return;
        }

        _playbackQueueResizePointerId = null;
        PlaybackQueueResizeIndicator.Width = 1;
        SavePlaybackQueueSidebarWidth();
    }

    private void RestorePlaybackQueueSidebarWidth()
    {
        try
        {
            if (Windows.Storage.ApplicationData.Current.LocalSettings.Values[
                    PlaybackQueueWidthSettingKey] is double savedWidth)
            {
                _playbackQueueSidebarWidth = double.IsFinite(savedWidth)
                    ? Math.Clamp(savedWidth, PlaybackQueueMinimumWidth, PlaybackQueueMaximumWidth)
                    : PlaybackQueueDefaultWidth;
            }
        }
        catch
        {
            _playbackQueueSidebarWidth = PlaybackQueueDefaultWidth;
        }
    }

    private void SavePlaybackQueueSidebarWidth()
    {
        try
        {
            Windows.Storage.ApplicationData.Current.LocalSettings.Values[
                PlaybackQueueWidthSettingKey] = _playbackQueueSidebarWidth;
        }
        catch
        {
            // Sidebar sizing remains usable even when persistence is unavailable.
        }
    }

    private void RefreshPlaybackQueueSidebar()
    {
        var focusSnapshot = CapturePlaybackQueueItemFocus();
        var selectedStableKey =
            (PlaybackQueueSidebarList.SelectedItem as PlaybackQueueSidebarItem)?.StableKey;
        var currentIndex = -1;
        string? currentPath = null;

        var queue = _playbackCoordinator.PlaybackQueue;
        var desiredItems = new List<PlaybackQueueSidebarItem>(queue.Count);
        for (var index = 0; index < queue.Count; index++)
        {
            var item = queue[index];
            desiredItems.Add(new PlaybackQueueSidebarItem(
                item.QueueEntryId.ToString("N"),
                item.Title,
                item.FilePath,
                item.IsCurrent,
                item.Kind,
                canRemove: true));
            if (item.IsCurrent)
            {
                currentIndex = index;
                currentPath = item.FilePath;
            }
        }
        ReconcilePlaybackQueueSidebarItems(desiredItems);
        PlaybackQueueSidebarList.SelectedItem = string.IsNullOrWhiteSpace(selectedStableKey)
            ? null
            : PlaybackQueueSidebarItems.FirstOrDefault(item =>
                string.Equals(
                    item.StableKey,
                    selectedStableKey,
                    StringComparison.OrdinalIgnoreCase));

        var currentItemChanged =
            _trackedPlaybackQueueCurrentIndex != currentIndex ||
            !string.Equals(
                _trackedPlaybackQueueCurrentPath,
                currentPath,
                StringComparison.OrdinalIgnoreCase);
        _trackedPlaybackQueueCurrentIndex = currentIndex;
        _trackedPlaybackQueueCurrentPath = currentPath;
        SetLiveRegionText(
            PlaybackQueueSidebarCountText,
            string.Format(
                GetAudioPlayerString("PlaybackQueueSidebar_CountFormat", "{0} items"),
                PlaybackQueueSidebarItems.Count));
        var hasItems = PlaybackQueueSidebarItems.Count > 0;
        UpdatePlaybackQueueBodyState(hasItems);
        PlaybackQueueSidebarSaveButton.IsEnabled = hasItems && !_isPlaybackQueueSidebarBusy;
        PlaybackQueueSidebarClearButton.IsEnabled = hasItems && !_isPlaybackQueueSidebarBusy;

        if (currentItemChanged)
        {
            ScrollPlaybackQueueSidebarToCurrentItem(MotionIntent.PlaybackFollow);
        }
        else
        {
            RestorePlaybackQueueItemFocus(focusSnapshot);
        }
    }

    private void ReconcilePlaybackQueueSidebarItems(
        IReadOnlyList<PlaybackQueueSidebarItem> desiredItems)
    {
        for (var targetIndex = 0; targetIndex < desiredItems.Count; targetIndex++)
        {
            var desiredItem = desiredItems[targetIndex];
            if (targetIndex < PlaybackQueueSidebarItems.Count &&
                string.Equals(
                    PlaybackQueueSidebarItems[targetIndex].StableKey,
                    desiredItem.StableKey,
                    StringComparison.OrdinalIgnoreCase))
            {
                PlaybackQueueSidebarItems[targetIndex].ApplySnapshot(desiredItem);
                continue;
            }

            var currentIndex = -1;
            for (var index = targetIndex + 1;
                 index < PlaybackQueueSidebarItems.Count;
                 index++)
            {
                if (string.Equals(
                        PlaybackQueueSidebarItems[index].StableKey,
                        desiredItem.StableKey,
                        StringComparison.OrdinalIgnoreCase))
                {
                    currentIndex = index;
                    break;
                }
            }

            if (currentIndex >= 0)
            {
                var existingItem = PlaybackQueueSidebarItems[currentIndex];
                PlaybackQueueSidebarItems.Move(currentIndex, targetIndex);
                existingItem.ApplySnapshot(desiredItem);
            }
            else
            {
                PlaybackQueueSidebarItems.Insert(targetIndex, desiredItem);
            }
        }

        while (PlaybackQueueSidebarItems.Count > desiredItems.Count)
        {
            PlaybackQueueSidebarItems.RemoveAt(PlaybackQueueSidebarItems.Count - 1);
        }
    }

    private void UpdatePlaybackQueueBodyState(bool hasItems)
    {
        if (_playbackQueueShowsItems == hasItems)
        {
            return;
        }

        _playbackQueueShowsItems = hasItems;
        if (!_isPlaybackQueueSidebarOpen || !MotionHelper.AnimationsEnabled)
        {
            MotionHelper.SetVisibleInstant(PlaybackQueueSidebarList, hasItems);
            MotionHelper.SetVisibleInstant(PlaybackQueueSidebarEmptyPanel, !hasItems);
            return;
        }

        _ = MotionHelper.CrossFadeAsync(
            hasItems ? PlaybackQueueSidebarEmptyPanel : PlaybackQueueSidebarList,
            hasItems ? PlaybackQueueSidebarList : PlaybackQueueSidebarEmptyPanel,
            MotionPreset.Standard,
            MotionDirection.Down);
    }

    private PlaybackQueueFocusSnapshot? CapturePlaybackQueueItemFocus()
    {
        if (!_isPlaybackQueueSidebarOpen ||
            FocusManager.GetFocusedElement(MainRoot.XamlRoot) is not DependencyObject focusedElement ||
            !IsDescendantOf(focusedElement, PlaybackQueueSidebarList))
        {
            return null;
        }

        DependencyObject? current = focusedElement;
        while (current is not null && !ReferenceEquals(current, PlaybackQueueSidebarList))
        {
            var item = current switch
            {
                ListViewItem { Content: PlaybackQueueSidebarItem containerItem } => containerItem,
                FrameworkElement { Tag: PlaybackQueueSidebarItem taggedItem } => taggedItem,
                FrameworkElement { DataContext: PlaybackQueueSidebarItem dataItem } => dataItem,
                _ => null
            };
            if (item is not null)
            {
                var index = PlaybackQueueSidebarItems.IndexOf(item);
                return index >= 0
                    ? new PlaybackQueueFocusSnapshot(item.FilePath, index)
                    : null;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return null;
    }

    private void RestorePlaybackQueueItemFocus(PlaybackQueueFocusSnapshot? snapshot)
    {
        if (snapshot is not { } requestedFocus)
        {
            return;
        }

        _ = DispatcherQueue.TryEnqueue(() =>
        {
            if (_isClosed || !_isPlaybackQueueSidebarOpen)
            {
                return;
            }

            var item = !string.IsNullOrWhiteSpace(requestedFocus.FilePath)
                ? PlaybackQueueSidebarItems.FirstOrDefault(candidate =>
                    string.Equals(
                        candidate.FilePath,
                        requestedFocus.FilePath,
                        StringComparison.OrdinalIgnoreCase))
                : null;
            if (item is null && PlaybackQueueSidebarItems.Count > 0)
            {
                item = PlaybackQueueSidebarItems[
                    Math.Clamp(requestedFocus.Index, 0, PlaybackQueueSidebarItems.Count - 1)];
            }

            if (item is null)
            {
                PlaybackQueueSidebarCloseButton.Focus(FocusState.Programmatic);
                return;
            }

            MotionHelper.BringIntoView(
                PlaybackQueueSidebarList,
                item,
                MotionIntent.FocusRestore,
                ScrollIntoViewAlignment.Default);
            _ = DispatcherQueue.TryEnqueue(() =>
            {
                if (PlaybackQueueSidebarList.ContainerFromItem(item) is not Control container ||
                    !container.Focus(FocusState.Programmatic))
                {
                    PlaybackQueueSidebarList.Focus(FocusState.Programmatic);
                }
            });
        });
    }

    private void ScrollPlaybackQueueSidebarToCurrentItem(MotionIntent intent)
    {
        if (_isClosed ||
            !_isPlaybackQueueSidebarOpen ||
            PlaybackQueueSidebarList.Visibility != Visibility.Visible)
        {
            return;
        }

        _ = DispatcherQueue.TryEnqueue(() =>
        {
            if (_isClosed ||
                !_isPlaybackQueueSidebarOpen ||
                PlaybackQueueSidebarList.Visibility != Visibility.Visible)
            {
                return;
            }

            var currentItem = PlaybackQueueSidebarItems.FirstOrDefault(item => item.IsCurrent);
            if (currentItem is not null)
            {
                MotionHelper.BringIntoView(
                    PlaybackQueueSidebarList,
                    currentItem,
                    intent,
                    ScrollIntoViewAlignment.Leading,
                    verticalAlignmentRatio: 0);
            }
        });
    }

    private void PlaybackQueueSidebarCloseButton_Click(object sender, RoutedEventArgs args)
    {
        SetPlaybackQueueSidebarVisible(false);
    }

    private async void PlaybackQueueSidebarPlayButton_Click(object sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: PlaybackQueueSidebarItem item })
        {
            await PlayPlaybackQueueSidebarItemAsync(item);
        }
    }

    private async void PlaybackQueueSidebarList_DoubleTapped(
        object sender,
        DoubleTappedRoutedEventArgs args)
    {
        if (GetPlaybackQueueSidebarItemFromOriginalSource(args.OriginalSource) is not { } item)
        {
            return;
        }

        args.Handled = true;
        await PlayPlaybackQueueSidebarItemAsync(item);
    }

    private PlaybackQueueSidebarItem? GetPlaybackQueueSidebarItemFromOriginalSource(
        object originalSource)
    {
        var current = originalSource as DependencyObject;
        PlaybackQueueSidebarItem? item = null;
        while (current is not null && !ReferenceEquals(current, PlaybackQueueSidebarList))
        {
            if (current is Button)
            {
                return null;
            }

            item ??= current switch
            {
                ListViewItem { Content: PlaybackQueueSidebarItem containerItem } => containerItem,
                FrameworkElement { Tag: PlaybackQueueSidebarItem taggedItem } => taggedItem,
                FrameworkElement { DataContext: PlaybackQueueSidebarItem dataItem } => dataItem,
                _ => null
            };
            current = VisualTreeHelper.GetParent(current);
        }

        return item;
    }

    private async Task PlayPlaybackQueueSidebarItemAsync(PlaybackQueueSidebarItem item)
    {
        if (_isPlaybackQueueSidebarBusy)
        {
            return;
        }

        var index = PlaybackQueueSidebarItems.IndexOf(item);
        if (index < 0)
        {
            return;
        }

        _isPlaybackQueueSidebarBusy = true;
        try
        {
            await _playbackCoordinator.PlayQueueItemAsync(Guid.Parse(item.StableKey));

            RefreshPlaybackQueueSidebar();
        }
        catch (Exception ex)
        {
            SetLiveRegionText(PlaybackQueueSidebarCountText, ex.Message);
        }
        finally
        {
            _isPlaybackQueueSidebarBusy = false;
        }
    }

    private async void PlaybackQueueSidebarRemoveButton_Click(object sender, RoutedEventArgs args)
    {
        if (sender is not Button { Tag: PlaybackQueueSidebarItem item } ||
            _isPlaybackQueueSidebarBusy)
        {
            return;
        }

        var index = PlaybackQueueSidebarItems.IndexOf(item);
        if (index < 0)
        {
            return;
        }

        _isPlaybackQueueSidebarBusy = true;
        try
        {
            await _playbackCoordinator.RemoveQueueItemAsync(Guid.Parse(item.StableKey));

            RefreshPlaybackQueueSidebar();
        }
        catch (Exception ex)
        {
            SetLiveRegionText(PlaybackQueueSidebarCountText, ex.Message);
        }
        finally
        {
            _isPlaybackQueueSidebarBusy = false;
        }
    }

    private async void PlaybackQueueSidebarClearButton_Click(object sender, RoutedEventArgs args)
    {
        if (_isPlaybackQueueSidebarBusy || PlaybackQueueSidebarItems.Count == 0)
        {
            return;
        }

        _isPlaybackQueueSidebarBusy = true;
        PlaybackQueueSidebarClearButton.IsEnabled = false;
        try
        {
            await _playbackCoordinator.ClearQueueAsync();

            RefreshPlaybackQueueSidebar();
        }
        catch (Exception ex)
        {
            SetLiveRegionText(PlaybackQueueSidebarCountText, ex.Message);
        }
        finally
        {
            _isPlaybackQueueSidebarBusy = false;
            PlaybackQueueSidebarClearButton.IsEnabled = PlaybackQueueSidebarItems.Count > 0;
        }
    }

    private async void PlaybackQueueSidebarSaveButton_Click(object sender, RoutedEventArgs args)
    {
        if (_isPlaybackQueueSidebarBusy || App.Services is null)
        {
            return;
        }

        var mediaIds = _playbackCoordinator.PlaybackQueue
            .Where(item => item.MediaId is not null)
            .Select(item => item.MediaId!.Value)
            .Distinct()
            .ToArray();
        if (mediaIds.Length == 0)
        {
            SetLiveRegionText(
                PlaybackQueueSidebarCountText,
                GetAudioPlayerString(
                    "PlaybackQueueSidebar_NoLibraryItems",
                    "The queue has no media-library items to save."));
            return;
        }

        _isPlaybackQueueSidebarBusy = true;
        PlaybackQueueSidebarSaveButton.IsEnabled = false;
        PlaybackQueueSidebarClearButton.IsEnabled = false;
        try
        {
            using var scope = App.Services.CreateScope();
            var playlistBus = scope.ServiceProvider.GetRequiredService<IPlaylistBus>();
            var playlist = await PlaylistPickerHelper.ChooseOrCreateAsync(
                MainRoot.XamlRoot,
                playlistBus,
                scope.ServiceProvider.GetRequiredService<IMediaLifecycleBus>(),
                GetAudioPlayerString);
            if (playlist is null)
            {
                return;
            }

            var result = await playlistBus.AddItemsAsync(playlist.Id, mediaIds, playlist.Revision);
            SetLiveRegionText(
                PlaybackQueueSidebarCountText,
                string.Format(
                    GetAudioPlayerString(
                        "PlaybackQueueSidebar_SavedToPlaylist",
                        "Added {0} items to \"{1}\"; {2} already present"),
                    result.AddedCount,
                    playlist.Name,
                    result.DuplicateCount));
        }
        catch (Exception ex)
        {
            SetLiveRegionText(
                PlaybackQueueSidebarCountText,
                string.Format(
                    GetAudioPlayerString(
                        "PlaybackQueueSidebar_SaveFailed",
                        "Could not save the queue: {0}"),
                    ex.Message));
        }
        finally
        {
            _isPlaybackQueueSidebarBusy = false;
            var hasItems = PlaybackQueueSidebarItems.Count > 0;
            PlaybackQueueSidebarSaveButton.IsEnabled = hasItems;
            PlaybackQueueSidebarClearButton.IsEnabled = hasItems;
        }
    }

    private void PlaybackQueueSidebarList_DragItemsStarting(
        object sender,
        DragItemsStartingEventArgs args)
    {
        ResetPlaybackQueueDrag();
        if (_isPlaybackQueueSidebarBusy ||
            args.Items.Count != 1 ||
            args.Items[0] is not PlaybackQueueSidebarItem item)
        {
            args.Cancel = true;
            return;
        }

        var index = PlaybackQueueSidebarItems.IndexOf(item);
        if (index < 0)
        {
            args.Cancel = true;
            return;
        }

        _playbackQueueDraggedItem = item;
        _playbackQueueDragOriginalIndex = index;
    }

    private async void PlaybackQueueSidebarList_DragItemsCompleted(
        ListViewBase sender,
        DragItemsCompletedEventArgs args)
    {
        var item = _playbackQueueDraggedItem;
        var originalIndex = _playbackQueueDragOriginalIndex;
        ResetPlaybackQueueDrag();

        if (item is null ||
            originalIndex < 0 ||
            _isPlaybackQueueSidebarBusy)
        {
            RefreshPlaybackQueueSidebar();
            return;
        }

        var targetIndex = PlaybackQueueSidebarItems.IndexOf(item);
        if (targetIndex < 0 || targetIndex == originalIndex)
        {
            return;
        }

        _isPlaybackQueueSidebarBusy = true;
        try
        {
            await _playbackCoordinator.MoveQueueItemAsync(
                Guid.Parse(item.StableKey),
                Guid.Parse(PlaybackQueueSidebarItems[targetIndex > originalIndex ? targetIndex - 1 : targetIndex + 1].StableKey),
                targetIndex > originalIndex ? QueuePlacement.After : QueuePlacement.Before);

            RefreshPlaybackQueueSidebar();
        }
        catch (Exception ex)
        {
            SetLiveRegionText(PlaybackQueueSidebarCountText, ex.Message);
        }
        finally
        {
            _isPlaybackQueueSidebarBusy = false;
        }
    }

    private void ResetPlaybackQueueDrag()
    {
        _playbackQueueDraggedItem = null;
        _playbackQueueDragOriginalIndex = -1;
    }

    private void CompactMuteButton_Click(object sender, RoutedEventArgs args)
    {
        ShowCompactVolumeFlyout();
    }

    private void ShowCompactVolumeFlyout()
    {
        if (!CompactVolumeFlyout.IsOpen)
        {
            CompactVolumeFlyout.ShowAt(
                CompactMuteButton,
                new FlyoutShowOptions
                {
                    Placement = FlyoutPlacementMode.Top,
                    ShowMode = FlyoutShowMode.Transient
                });
        }
    }

    private void CompactVolumeFlyout_Opened(object? sender, object args)
    {
        UpdateAudioVolumeButtonDescription();
    }

    private void CompactVolumeFlyout_Closed(object? sender, object args)
    {
        UpdateAudioVolumeButtonDescription();
    }

    private async void AudioCloseButton_Click(object sender, RoutedEventArgs args)
    {
        CancelPendingAudioSeek();
        SetAudioExpanded(false, animate: false);
        await RunAudioCommandAsync(() => _playbackCoordinator.CloseAudioPlaybackAsync());
    }

    private void SetAudioPlayerBarVisible(bool isVisible, bool animate)
    {
        if (_isAudioPlayerBarVisible == isVisible &&
            (_audioPlayerBarMotionCancellation is not null ||
             AudioPlayerBar.Visibility == (isVisible ? Visibility.Visible : Visibility.Collapsed)))
        {
            return;
        }

        _isAudioPlayerBarVisible = isVisible;
        CancelMotion(ref _audioPlayerBarMotionCancellation);

        if (!isVisible)
        {
            MoveFocusOutsideAudioSurfaces();
        }

        if (!animate || !MotionHelper.AnimationsEnabled)
        {
            MotionHelper.SetVisibleInstant(AudioPlayerBar, isVisible);
            UpdateAudioOverlayLayout();
            return;
        }

        if (!isVisible && AudioPlayerBar.Visibility != Visibility.Visible)
        {
            MotionHelper.SetVisibleInstant(AudioPlayerBar, isVisible: false);
            UpdateAudioOverlayLayout();
            return;
        }

        var motionCancellation = new CancellationTokenSource();
        _audioPlayerBarMotionCancellation = motionCancellation;
        _ = AnimateAudioPlayerBarAsync(isVisible, motionCancellation);
        UpdateAudioOverlayLayout();
    }

    private async Task AnimateAudioPlayerBarAsync(
        bool isVisible,
        CancellationTokenSource motionCancellation)
    {
        try
        {
            if (isVisible)
            {
                await MotionHelper.ShowAsync(
                    AudioPlayerBar,
                    MotionPreset.Standard,
                    MotionDirection.Down,
                    distance: 12,
                    cancellationToken: motionCancellation.Token);
            }
            else
            {
                await MotionHelper.HideAsync(
                    AudioPlayerBar,
                    MotionPreset.Fast,
                    MotionDirection.Down,
                    distance: 12,
                    cancellationToken: motionCancellation.Token);
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            if (ReferenceEquals(_audioPlayerBarMotionCancellation, motionCancellation))
            {
                _audioPlayerBarMotionCancellation = null;
                motionCancellation.Dispose();
                UpdateAudioOverlayLayout();
            }
        }
    }

    private void AudioArtworkButton_Click(object sender, RoutedEventArgs args)
    {
        SetAudioExpanded(!_isAudioExpanded, animate: true);
    }

    private void SetAudioExpanded(bool isExpanded, bool animate)
    {
        if (isExpanded) Navigate(typeof(AudioPlayerPage));
        else if (RootFrame.Content is AudioPlayerPage) ReturnFromAudioPlayer();
    }

    internal void ReturnFromAudioPlayer()
    {
        if (RootFrame.CanGoBack) RootFrame.GoBack();
        else Navigate(typeof(MediaCategoryPage), new MediaLibraryNavigationRoute(MediaLibraryItemKind.Audio, MediaLibraryCategory.Music));
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_isClosed && !_isAudioExpanded && _audioSession.HasMedia)
                AudioNowPlayingButton.Focus(FocusState.Programmatic);
        });
    }

    private void AudioSession_StateChanged(object? sender, EventArgs args)
    {
        ApplyAudioPlaybackState(_audioSession.State, 0);
        UpdateAudioPlaybackModeControls();
    }

    private void AudioSession_PositionChanged(object? sender, EventArgs args)
    {
        if (!_isAudioSeekDragging) UpdateAudioSeekVisual(_audioSession.Position);
    }

    private void AudioSession_MediaChanged(object? sender, EventArgs args)
    {
        _isAudioSeekDragging = false;
        if (_audioSession.Metadata is { } metadata) _ = ApplyAudioMetadataAsync(metadata);
    }

    private void MoveFocusOutsideAudioSurfaces()
    {
        if (!_isClosed && FocusManager.GetFocusedElement(MainRoot.XamlRoot) is DependencyObject focused &&
            IsDescendantOf(focused, AudioPlayerBar)) _ = DispatcherQueue.TryEnqueue(FocusMainSurface);
    }

    private void FocusMainSurface()
    {
        var firstPageControl = FocusManager.FindFirstFocusableElement(RootFrame) as Control;
        if (TryFocusControl(firstPageControl))
        {
            return;
        }

        if (TryFocusControl(NavigationViewControl.SelectedItem as Control))
        {
            return;
        }

        _ = TryFocusControl(NavigationViewControl);
    }

    private static bool TryFocusControl(Control? control)
    {
        return control is
        {
            XamlRoot: not null,
            Visibility: Visibility.Visible,
            IsEnabled: true
        } && control.Focus(FocusState.Programmatic);
    }

    private static bool IsDescendantOf(DependencyObject element, DependencyObject ancestor)
    {
        for (DependencyObject? current = element; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (ReferenceEquals(current, ancestor))
            {
                return true;
            }
        }

        return false;
    }

    private static void CancelMotion(ref CancellationTokenSource? motionCancellation)
    {
        motionCancellation?.Cancel();
        motionCancellation?.Dispose();
        motionCancellation = null;
    }

    private void AudioSeekBar_SeekStarted(object? sender, EventArgs args)
    {
        _isAudioSeekDragging = true;
    }

    private void AudioSeekBar_SeekCanceled(object? sender, EventArgs args)
    {
        _isAudioSeekDragging = false;
        _audioSession.CancelPreview();
    }

    private async void AudioSeekBar_SeekCompleted(
        object? sender,
        PlayerSeekBarSeekCompletedEventArgs args)
    {
        if (!_isAudioSeekDragging)
        {
            return;
        }

        _isAudioSeekDragging = false;
        await QueueAudioSeekAsync(args.Value);
    }

    private void AudioSeekBar_ValueChanged(
        object? sender,
        PlayerSeekBarValueChangedEventArgs args)
    {
        if (_isUpdatingAudioControls || !_isAudioSeekDragging)
        {
            return;
        }

        _audioSession.PreviewSeek(args.NewValue);
        UpdateAudioSeekVisual(args.NewValue);
    }

    private Task QueueAudioSeekAsync(double seconds) => _audioSession.SeekAsync(seconds);

    private void CancelPendingAudioSeek() => _audioSession.CancelPreview();

    private void UpdateAudioSeekVisual(double seconds)
    {
        var maximum = Math.Max(CompactAudioSeekBar.Minimum, CompactAudioSeekBar.Maximum);
        var position = Math.Clamp(seconds, CompactAudioSeekBar.Minimum, maximum);
        var wasUpdating = _isUpdatingAudioControls;
        _isUpdatingAudioControls = true;
        try
        {
            CompactAudioSeekBar.Value = position;
            var positionSecond = (long)Math.Floor(position);
            if (_displayedAudioPositionSecond != positionSecond)
            {
                _displayedAudioPositionSecond = positionSecond;
                CompactCurrentTimeText.Text = FormatMediaTime(position);
            }
        }
        finally
        {
            _isUpdatingAudioControls = wasUpdating;
        }

    }

    private async void AudioVolumeSlider_ValueChanged(
        object sender,
        RangeBaseValueChangedEventArgs args)
    {
        var targetVolume = Math.Clamp(args.NewValue, 0, 100);
        if (CompactVolumeValueText is not null)
        {
            CompactVolumeValueText.Text = $"{targetVolume:0}%";
        }
        if (!_isAudioPlayerReady || _isUpdatingAudioControls)
        {
            return;
        }

        await QueueAudioVolumeAsync(targetVolume);
    }

    private Task QueueAudioVolumeAsync(double volume, bool commitImmediately = false) => _audioSession.SetVolumeAsync(volume, commitImmediately);

    private void CancelPendingAudioVolume() { _isAudioVolumeAdjusting = false; }

    private void CompactVolumeFlyout_Loaded(object sender, RoutedEventArgs args)
    {
        _isUpdatingAudioControls = true;
        try
        {
            var displayedVolume = Math.Clamp(
                _audioSession.Volume,
                0,
                100);
            CompactVolumeSlider.Value = displayedVolume;
            CompactVolumeValueText.Text = $"{displayedVolume:0}%";
        }
        finally
        {
            _isUpdatingAudioControls = false;
        }

        CompactVolumeSlider.ValueChanged -= AudioVolumeSlider_ValueChanged;
        CompactVolumeSlider.ValueChanged += AudioVolumeSlider_ValueChanged;
        HookAudioVolumeSliderInput();
    }

    private void HookAudioVolumeSliderInput()
    {
        if (_isAudioVolumeSliderInputHooked)
        {
            return;
        }

        CompactVolumeSlider.AddHandler(
            UIElement.PointerPressedEvent,
            new PointerEventHandler(AudioVolumeSlider_PointerPressed),
            handledEventsToo: true);
        CompactVolumeSlider.AddHandler(
            UIElement.PointerReleasedEvent,
            new PointerEventHandler(AudioVolumeSlider_PointerAdjustmentCompleted),
            handledEventsToo: true);
        CompactVolumeSlider.AddHandler(
            UIElement.PointerCanceledEvent,
            new PointerEventHandler(AudioVolumeSlider_PointerAdjustmentCompleted),
            handledEventsToo: true);
        CompactVolumeSlider.AddHandler(
            UIElement.PointerCaptureLostEvent,
            new PointerEventHandler(AudioVolumeSlider_PointerAdjustmentCompleted),
            handledEventsToo: true);
        _isAudioVolumeSliderInputHooked = true;
    }

    private void AudioVolumeSlider_PointerPressed(
        object sender,
        PointerRoutedEventArgs args)
    {
        _isAudioVolumeAdjusting = true;
    }

    private void AudioVolumeSlider_PointerAdjustmentCompleted(
        object sender,
        PointerRoutedEventArgs args)
    {
        if (!_isAudioVolumeAdjusting)
        {
            return;
        }

        _isAudioVolumeAdjusting = false;
        var targetVolume = Math.Clamp(CompactVolumeSlider.Value, 0, 100);
        _ = QueueAudioVolumeAsync(targetVolume, commitImmediately: true);
    }

    private Task RunAudioCommandAsync(Func<Task> command) => _audioSession.RunAsync(command);

    private static string FormatMediaTime(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0)
        {
            seconds = 0;
        }

        var time = TimeSpan.FromSeconds(seconds);
        return time.TotalHours >= 1
            ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}"
            : $"{(int)time.TotalMinutes}:{time.Seconds:00}";
    }

    private void MainRoot_KeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key == VirtualKey.Escape)
        {
            if (args.Handled)
            {
                return;
            }

            if (_isPlaybackQueueSidebarOpen)
            {
                SetPlaybackQueueSidebarVisible(false);
                args.Handled = true;
                return;
            }

            if (_isAudioExpanded)
            {
                SetAudioExpanded(false, animate: true);
                args.Handled = true;
                return;
            }

            return;
        }

        if (TryHandleAudioShortcut(args))
        {
            args.Handled = true;
        }
    }

    private bool TryHandleAudioShortcut(KeyRoutedEventArgs args)
    {
        if (!_audioSession.HasMedia ||
            _audioPlaybackState.Status is AudioPlaybackStatus.None or
                AudioPlaybackStatus.Loading or
                AudioPlaybackStatus.Failed ||
            !TryResolveAudioShortcut(args, out var command))
        {
            return false;
        }

        var isRepeatable = command is
            AudioShortcutCommand.SeekBackward or
            AudioShortcutCommand.SeekForward or
            AudioShortcutCommand.VolumeUp or
            AudioShortcutCommand.VolumeDown;
        if (args.KeyStatus.WasKeyDown && !isRepeatable)
        {
            return true;
        }

        return ExecuteAudioShortcut(command);
    }

    private bool TryResolveAudioShortcut(
        KeyRoutedEventArgs args,
        out AudioShortcutCommand command)
    {
        command = default;
        var virtualKey = (int)args.Key;
        if (virtualKey is VirtualKeyMediaPlayPause or VirtualKeyMediaPreviousTrack or VirtualKeyMediaNextTrack) return false;
        switch (virtualKey)
        {
            case VirtualKeyMediaPlayPause:
                command = AudioShortcutCommand.TogglePlayback;
                return true;
            case VirtualKeyMediaPreviousTrack:
                command = AudioShortcutCommand.Previous;
                return true;
            case VirtualKeyMediaNextTrack:
                command = AudioShortcutCommand.Next;
                return true;
            case VirtualKeyVolumeMute:
                command = AudioShortcutCommand.ToggleMute;
                return true;
            case VirtualKeyVolumeUp:
                command = AudioShortcutCommand.VolumeUp;
                return true;
            case VirtualKeyVolumeDown:
                command = AudioShortcutCommand.VolumeDown;
                return true;
        }

        var isControlDown = IsVirtualKeyDown(VirtualKey.Control);
        var isShiftDown = IsVirtualKeyDown(VirtualKey.Shift);
        var isAltDown = IsVirtualKeyDown(VirtualKey.Menu);
        if (isAltDown || IsAudioShortcutTextInput(args.OriginalSource))
        {
            return false;
        }

        if (isControlDown)
        {
            command = args.Key switch
            {
                VirtualKey.P => AudioShortcutCommand.TogglePlayback,
                VirtualKey.Left => AudioShortcutCommand.Previous,
                VirtualKey.Right => AudioShortcutCommand.Next,
                VirtualKey.M => AudioShortcutCommand.ToggleMute,
                VirtualKey.S when isShiftDown => AudioShortcutCommand.ToggleShuffle,
                VirtualKey.R when isShiftDown => AudioShortcutCommand.CycleRepeat,
                _ => default
            };
            return args.Key is VirtualKey.P or
                VirtualKey.Left or
                VirtualKey.Right or
                VirtualKey.M ||
                (isShiftDown && args.Key is VirtualKey.S or VirtualKey.R);
        }

        if (isShiftDown || IsAudioShortcutInteractiveSource(args.OriginalSource))
        {
            return false;
        }

        command = args.Key switch
        {
            VirtualKey.Space => AudioShortcutCommand.TogglePlayback,
            VirtualKey.Left => AudioShortcutCommand.SeekBackward,
            VirtualKey.Right => AudioShortcutCommand.SeekForward,
            VirtualKey.Up => AudioShortcutCommand.VolumeUp,
            VirtualKey.Down => AudioShortcutCommand.VolumeDown,
            VirtualKey.PageUp => AudioShortcutCommand.Previous,
            VirtualKey.PageDown => AudioShortcutCommand.Next,
            VirtualKey.M => AudioShortcutCommand.ToggleMute,
            VirtualKey.S => AudioShortcutCommand.ToggleShuffle,
            VirtualKey.R => AudioShortcutCommand.CycleRepeat,
            _ => default
        };
        return args.Key is VirtualKey.Space or
            VirtualKey.Left or
            VirtualKey.Right or
            VirtualKey.Up or
            VirtualKey.Down or
            VirtualKey.PageUp or
            VirtualKey.PageDown or
            VirtualKey.M or
            VirtualKey.S or
            VirtualKey.R;
    }

    private bool ExecuteAudioShortcut(AudioShortcutCommand command)
    {
        switch (command)
        {
            case AudioShortcutCommand.TogglePlayback:
                _ = RunAudioCommandAsync(ToggleAudioPlaybackAsync);
                return true;

            case AudioShortcutCommand.SeekBackward:
            case AudioShortcutCommand.SeekForward:
                if (!_audioPlaybackState.IsSeekable ||
                    _audioPlaybackState.Duration <= 0)
                {
                    return false;
                }

                var seekStep = 15d;
                var seekOffset = command == AudioShortcutCommand.SeekBackward
                    ? -seekStep
                    : seekStep;
                _ = QueueAudioSeekAsync(_audioSession.Position + seekOffset);
                return true;

            case AudioShortcutCommand.VolumeUp:
            case AudioShortcutCommand.VolumeDown:
                var volumeOffset = command == AudioShortcutCommand.VolumeUp
                    ? AudioShortcutVolumeStep
                    : -AudioShortcutVolumeStep;
                SetAudioVolumeFromShortcut(volumeOffset);
                return true;

            case AudioShortcutCommand.ToggleMute:
                _ = RunAudioCommandAsync(ToggleAudioMuteAsync);
                return true;

            case AudioShortcutCommand.Previous:
                if (!_playbackCoordinator.CanPlayPrevious)
                {
                    return false;
                }

                _ = RunAudioCommandAsync(() => _playbackCoordinator.PlayPreviousAsync());
                return true;

            case AudioShortcutCommand.Next:
                if (!_playbackCoordinator.CanPlayNext)
                {
                    return false;
                }

                _ = RunAudioCommandAsync(() => _playbackCoordinator.PlayNextAsync());
                return true;

            case AudioShortcutCommand.ToggleShuffle:
                if (_playbackCoordinator.PlaybackQueue.Count == 0)
                {
                    return false;
                }

                _playbackCoordinator.IsShuffleEnabled =
                    !_playbackCoordinator.IsShuffleEnabled;
                UpdateAudioPlaybackModeControls();
                return true;

            case AudioShortcutCommand.CycleRepeat:
                if (_playbackCoordinator.PlaybackQueue.Count == 0)
                {
                    return false;
                }

                _playbackCoordinator.RepeatMode = _playbackCoordinator.RepeatMode switch
                {
                    AudioRepeatMode.Off => AudioRepeatMode.All,
                    AudioRepeatMode.All => AudioRepeatMode.One,
                    _ => AudioRepeatMode.Off
                };
                UpdateAudioPlaybackModeControls();
                return true;

            default:
                return false;
        }
    }

    private void SetAudioVolumeFromShortcut(double offset) => _ = _audioSession.SetVolumeAsync(_audioSession.Volume + offset, immediately: true);

    private static bool IsVirtualKeyDown(VirtualKey key)
    {
        return (InputKeyboardSource.GetKeyStateForCurrentThread(key) &
                CoreVirtualKeyStates.Down) != 0;
    }

    private static bool IsAudioShortcutTextInput(object? source)
    {
        for (var current = source as DependencyObject;
             current is not null;
             current = VisualTreeHelper.GetParent(current))
        {
            if (current is TextBox or
                RichEditBox or
                PasswordBox or
                AutoSuggestBox)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsAudioShortcutInteractiveSource(object? source)
    {
        for (var current = source as DependencyObject;
             current is not null;
             current = VisualTreeHelper.GetParent(current))
        {
            if (current is ButtonBase or
                RangeBase or
                Selector or
                SelectorItem or
                ToggleSwitch or
                PlayerSeekBar)
            {
                return true;
            }
        }

        return false;
    }

    private void MainRoot_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        ApplyMinimumWindowSize();
        UpdateAudioOverlayLayout();
    }

    private void MainContentGrid_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        UpdateAudioOverlayLayout();
    }

    private void AudioPlayerLayout_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        UpdateAudioOverlayLayout();
    }

    private double GetAudioPlayerBottomInset()
    {
        if (!_isAudioPlayerBarVisible && AudioPlayerBar.Visibility != Visibility.Visible)
        {
            return 0;
        }

        var margin = AudioPlayerBar.Margin;
        return Math.Max(AudioPlayerBar.ActualHeight, AudioPlayerBar.MinHeight) + margin.Top + margin.Bottom;
    }

    private void UpdateAudioOverlayLayout()
    {
        if (_isClosed || RootFrame is null || AudioPlayerBar is null || RootFrame.ActualWidth <= 0) return;
        UpdatePlaybackQueueLayout(MainRoot.ActualWidth);
    }

    private void NavigationViewControl_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        UpdateShellResponsiveLayout(args.NewSize.Width);
    }

    private void UpdateShellResponsiveLayout(double availableWidth)
    {
        if (!double.IsFinite(availableWidth) || availableWidth <= 0)
        {
            return;
        }

        _shellResponsiveWidth = availableWidth;
        UpdateAudioPlayerResponsiveLayout(RootFrame.ActualWidth);
        ApplyShellResponsiveLayoutToCurrentPage();
    }

    private void ApplyShellResponsiveLayoutToCurrentPage()
    {
        if (_shellResponsiveWidth > 0 && RootFrame.Content is MediaCategoryPage mediaPage)
        {
            mediaPage.SetHostResponsiveWidth(_shellResponsiveWidth);
        }
    }

    private void UpdateAudioPlayerResponsiveLayout(double availableWidth)
    {
        if (!double.IsFinite(availableWidth) || availableWidth <= 0)
        {
            return;
        }

        var breakpoint = ResponsiveLayout.Resolve(availableWidth);
        var isCompact = breakpoint == UiBreakpoint.Compact;
        var showInlineTimeline = breakpoint is UiBreakpoint.Expanded or UiBreakpoint.Wide;
        var collapseSecondaryControls = NavigationViewControl.DisplayMode == NavigationViewDisplayMode.Minimal
            && !NavigationViewControl.IsPaneOpen;
        var resources = Microsoft.UI.Xaml.Application.Current.Resources;
        var groupMargin = (Thickness)resources["KoukeiMiniPlayerGroupMargin"];
        var focusedControl = MainRoot.XamlRoot is { } xamlRoot
            ? FocusManager.GetFocusedElement(xamlRoot) as Control
            : null;

        AudioPlayerBar.Margin = (Thickness)resources[
            isCompact ? "KoukeiMiniPlayerCompactMargin" : "KoukeiMiniPlayerMargin"];
        CompactPlayerLayout.RowSpacing = showInlineTimeline ? 0 : (double)resources["KoukeiSpace4"];
        CompactPlayerTimelineRow.MinHeight = showInlineTimeline
            ? 0
            : (double)resources["KoukeiPrimaryPlaybackTargetSize"];
        // Equal hit-target rows are geometrically centered, but the larger top
        // button shifts their visible bounds upward. Move both rows together.
        var opticalOffset = showInlineTimeline
            ? 0
            : (double)resources["KoukeiMiniPlayerTwoRowOpticalOffset"];
        CompactTransportOpticalOffset.Y = opticalOffset;
        CompactTimelineOpticalOffset.Y = opticalOffset;
        CompactActionsOpticalOffset.Y = opticalOffset;
        CompactVolumeOpticalOffset.Y = opticalOffset;
        CompactMetadataOpticalOffset.Y = opticalOffset;
        CompactNowPlayingColumn.Width = new GridLength(showInlineTimeline ? 2 : 1, GridUnitType.Star);
        Grid.SetRowSpan(CompactNowPlayingPanel, 1);
        CompactTimelineColumn.Width = showInlineTimeline
            ? new GridLength(3, GridUnitType.Star)
            : new GridLength(0);
        CompactRightControlsColumn.Width = GridLength.Auto;
        CompactActionsColumn.Width = GridLength.Auto;
        Grid.SetColumn(CompactMuteButton, 3);
        CompactMuteButton.Margin = new Thickness(0, 0, CompactRightControls.Spacing, 0);
        Grid.SetColumn(CompactLeftControls, 1);
        Grid.SetColumnSpan(CompactLeftControls, 1);
        CompactLeftControls.HorizontalAlignment = HorizontalAlignment.Center;
        CompactLeftControls.Margin = groupMargin;

        Grid.SetRow(CompactTimePanel, showInlineTimeline ? 0 : 1);
        Grid.SetColumn(CompactTimePanel, showInlineTimeline ? 2 : 0);
        Grid.SetColumnSpan(CompactTimePanel, showInlineTimeline ? 1 : 5);
        CompactTimePanel.Margin = showInlineTimeline ? groupMargin : default;
        Grid.SetRow(CompactRightControls, 0);
        Grid.SetColumn(CompactRightControls, 4);
        Grid.SetColumnSpan(CompactRightControls, 1);

        // Only move secondary controls into overflow when navigation is fully
        // hidden. The compact icon rail still keeps these controls inline.
        CompactShuffleButton.Visibility = collapseSecondaryControls ? Visibility.Collapsed : Visibility.Visible;
        CompactRepeatButton.Visibility = collapseSecondaryControls ? Visibility.Collapsed : Visibility.Visible;
        CompactPreviousButton.Visibility = Visibility.Visible;
        CompactNextButton.Visibility = Visibility.Visible;
        AudioCloseButton.Visibility = collapseSecondaryControls ? Visibility.Collapsed : Visibility.Visible;

        CompactMorePreviousItem.Visibility = Visibility.Collapsed;
        CompactMoreNextItem.Visibility = Visibility.Collapsed;
        CompactMoreShuffleItem.Visibility = collapseSecondaryControls ? Visibility.Visible : Visibility.Collapsed;
        CompactMoreRepeatItem.Visibility = collapseSecondaryControls ? Visibility.Visible : Visibility.Collapsed;
        CompactMoreTransportSeparator.Visibility = Visibility.Collapsed;
        CompactMoreCloseSeparator.Visibility = collapseSecondaryControls ? Visibility.Visible : Visibility.Collapsed;
        CompactMoreCloseItem.Visibility = collapseSecondaryControls ? Visibility.Visible : Visibility.Collapsed;
        CompactMoreButton.Visibility = collapseSecondaryControls ? Visibility.Visible : Visibility.Collapsed;
        if (!collapseSecondaryControls)
        {
            CompactMoreButton.Flyout?.Hide();
        }

        if (focusedControl is not null && focusedControl.Visibility == Visibility.Collapsed)
        {
            if (focusedControl == AudioCloseButton || focusedControl == CompactShuffleButton ||
                focusedControl == CompactRepeatButton)
            {
                CompactMoreButton.Focus(FocusState.Programmatic);
            }
            else if (focusedControl == CompactMoreCloseItem)
            {
                CompactMoreButton.Flyout?.Hide();
                AudioCloseButton.Focus(FocusState.Programmatic);
            }
            else if (focusedControl == CompactMoreShuffleItem || focusedControl == CompactMoreRepeatItem)
            {
                CompactMoreButton.Flyout?.Hide();
                (focusedControl == CompactMoreShuffleItem ? CompactShuffleButton : CompactRepeatButton)
                    .Focus(FocusState.Programmatic);
            }
            else if (focusedControl == CompactMoreButton)
            {
                CompactMoreButton.Flyout?.Hide();
                CompactMuteButton.Focus(FocusState.Programmatic);
            }
        }
    }

    private bool _shutdownComplete;
    private bool _shuttingDown;
    private async void MainWindow_Closing(Microsoft.UI.Windowing.AppWindow sender, Microsoft.UI.Windowing.AppWindowClosingEventArgs args)
    {
        if (_shutdownComplete) return;
        args.Cancel = true;
        if (_shuttingDown) return;
        _shuttingDown = true;
        _systemMedia.Dispose();
        _playbackPower.Dispose();
        try {
            App.WriteStartupDiagnostic("Main window shutdown started.");
            await MediaImportWindow.SaveCurrentDraftForShutdownAsync();
            await App.Services.GetRequiredService<Koukei.Application.ILibraryRuntime>().StopAsync();
            await _playbackCoordinator.StopAllAsync();
            await App.Services.GetRequiredService<MpvAudioPlaybackService>().DisposeAsync();
            PrepareMainWindowForClose();
            _shutdownComplete = true;
            DispatcherQueue.TryEnqueue(Close);
        } catch (Exception ex) {
            App.WriteStartupDiagnostic("Main window shutdown failed.", ex);
            Debug.WriteLine(ex); _shuttingDown = false;
            try { await new ContentDialog { XamlRoot = Content.XamlRoot,
                Title = _resourceLoader.GetString("Shutdown_ErrorTitle"),
                Content = _resourceLoader.GetString("Shutdown_ErrorMessage") + "\n\n" + ex.Message,
                CloseButtonText = _resourceLoader.GetString("HomePage_Close") }.ShowAsync(); }
            catch (Exception dialogError) { Debug.WriteLine(dialogError); }
        }
    }

    private void PrepareMainWindowForClose()
    {
        if (_isClosed)
        {
            return;
        }

        _isClosed = true;
        App.WriteStartupDiagnostic("Preparing main window visual tree for shutdown.");
        // Dismiss overlays and unload the page while the window's XAML core is alive.
        // Closed is too late for focus, hit testing, transitions or visual-tree mutations.
        PlaybackQueuePopup.IsOpen = false;
        CompactVolumeFlyout.Hide();
        CompactMoreButton.Flyout?.Hide();
        Home.Focus(FocusState.Programmatic);
        CancelPendingAudioSeek();
        CancelPendingAudioVolume();
        CancelMotion(ref _audioPlayerBarMotionCancellation);
        CancelMotion(ref _audioLoadingFeedbackCancellation);
        _isAudioLoadingFeedbackRequested = false;
        _isAudioLoadingFeedbackEnding = false;
        CompactPlaybackLoadingRing.IsActive = false;
        _playbackCoordinator.PlaybackQueueChanged -= PlaybackCoordinator_PlaybackQueueChanged;
        _playbackCoordinator.AudioPlaybackOptionsChanged -= PlaybackCoordinator_AudioPlaybackOptionsChanged;
        MainRoot.ActualThemeChanged -= MainRoot_ActualThemeChanged;
        UnsubscribeSystemAppearanceEvents();
        AppWindow.Changed -= MainWindow_AppWindowChanged;
        RootFrame.Navigated -= OnRootFrameNavigated;
        RootFrame.NavigationFailed -= OnNavigationFailed;
        _audioSession.StateChanged -= AudioSession_StateChanged;
        _audioSession.PositionChanged -= AudioSession_PositionChanged;
        _audioSession.MediaChanged -= AudioSession_MediaChanged;
        ClearAudioArtwork();
        PlaybackQueueSidebarItems.Clear();
        NavigationViewLoaded = null;
        RootFrame.BackStack.Clear();
        RootFrame.ForwardStack.Clear();
        RootFrame.Content = null;
        App.WriteStartupDiagnostic("Main window visual tree prepared for shutdown.");
    }

    private void MainWindow_Closed(object sender, WindowEventArgs args)
    {
        _systemMedia.Dispose();
        _playbackPower.Dispose();
        _isClosed = true;
        Closed -= MainWindow_Closed;
        AppWindow.Closing -= MainWindow_Closing;
        // Playback was already closed and disposed by MainWindow_Closing. Keep this
        // notification synchronous and avoid starting more UI work during native teardown.
        _audioSession.Dispose();
        App.ReleaseMainWindow(this);
        App.WriteStartupDiagnostic("Main window closed.");
    }
}

public sealed class PlaybackQueueSidebarItem(
    string stableKey,
    string title,
    string filePath,
    bool isCurrent,
    MediaLibraryItemKind kind,
    bool canRemove) : INotifyPropertyChanged
{
    private string _title = title;
    private string _filePath = filePath;
    private bool _isCurrent = isCurrent;
    private MediaLibraryItemKind _kind = kind;
    private bool _canRemove = canRemove;

    public string StableKey { get; } = stableKey;

    public string Title => _title;

    public string FilePath => _filePath;

    public string FileName => Path.GetFileName(_filePath);

    public string TitleToolTipText => LongTextToolTip.CreateMediaText(Title, FilePath);

    public bool IsCurrent => _isCurrent;

    public string KindGlyph => _kind == MediaLibraryItemKind.Audio
        ? "\uE8D6"
        : "\uE714";

    public Visibility CurrentIndicatorVisibility => IsCurrent
        ? Visibility.Visible
        : Visibility.Collapsed;

    public Visibility RemoveVisibility => _canRemove
        ? Visibility.Visible
        : Visibility.Collapsed;

    public event PropertyChangedEventHandler? PropertyChanged;

    internal void ApplySnapshot(PlaybackQueueSidebarItem snapshot)
    {
        if (!string.Equals(_title, snapshot.Title, StringComparison.Ordinal))
        {
            _title = snapshot.Title;
            RaisePropertyChanged(nameof(Title));
            RaisePropertyChanged(nameof(TitleToolTipText));
        }

        if (!string.Equals(_filePath, snapshot.FilePath, StringComparison.OrdinalIgnoreCase))
        {
            _filePath = snapshot.FilePath;
            RaisePropertyChanged(nameof(FilePath));
            RaisePropertyChanged(nameof(FileName));
            RaisePropertyChanged(nameof(TitleToolTipText));
        }

        if (_isCurrent != snapshot.IsCurrent)
        {
            _isCurrent = snapshot.IsCurrent;
            RaisePropertyChanged(nameof(IsCurrent));
            RaisePropertyChanged(nameof(CurrentIndicatorVisibility));
        }

        if (_kind != snapshot._kind)
    {
            _kind = snapshot._kind;
            RaisePropertyChanged(nameof(KindGlyph));
        }

        if (_canRemove != snapshot._canRemove)
        {
            _canRemove = snapshot._canRemove;
            RaisePropertyChanged(nameof(RemoveVisibility));
        }
    }

    private void RaisePropertyChanged(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
