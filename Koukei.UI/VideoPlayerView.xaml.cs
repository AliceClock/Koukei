using Koukei.Video;
using Koukei.UI.Helpers;
using Koukei.UI.Controls;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.ApplicationModel.Resources;
using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Windows.UI;
using Windows.UI.ViewManagement;
using WinRT.Interop;

namespace Koukei.UI;

public sealed partial class VideoPlayerView : UserControl
{
    private static VideoPlayerView? s_current;
    // In-window playback: the main window hosts this view and lends it the window-level services a
    // separate player window used to own (title, caption buttons, presenters, foreground).
    private static MainWindow Host => App.MainWindow ?? throw new InvalidOperationException("The main window is not available.");
    private AppWindow AppWindow => (_desktopVideo ?? Host).AppWindow;
    private string Title { get; set; } = string.Empty;

    internal static void ShowStreamFailure(Guid session, string message)
    {
        if (s_current is { } view && view._playbackState.SessionId == session && view.HasPlaybackFailure)
            view.ShowPlaybackFailure(message);
    }

    internal static bool ReportPlaybackError(Exception error)
    {
        if (s_current is not { } window || window._isClosed || window._isClosing) return false;
        window.ShowCommandFailure(error.Message);
        return true;
    }

    internal static event EventHandler? PlaybackVisibilityChanged;
    internal static bool IsVideoVisible => s_current is { _isClosed: false, _isClosing: false, _isAttached: true } view &&
        App.MainWindow is { } host && (view._desktopVideo != null || host.IsShowingVideo(view)) &&
        view.AppWindow.IsVisible && view.AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Minimized };
    private static readonly SemaphoreSlim s_videoOperationGate = new(1, 1);

    private readonly IVideoPlaybackService _player;
    private readonly IVideoThumbnailService _thumbnailService;
    private readonly PlaybackCoordinator _playbackCoordinator;
    private readonly ResourceLoader _resourceLoader = new();
    private readonly TaskCompletionSource<bool> _closedCompletion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly UISettings _uiSettings = new();
    private bool _isAttached;
    private bool _isActivated;
    private bool _isMiniMode;
    private bool _isPointerOverMini;
    private bool _isClosed;
    private bool _isClosing;
    private PlayerThemePalette? _playerPalette;
    private bool _isPlaybackUiReady;
    private bool _isSystemColorsSubscribed;
    private VideoPlaybackState _playbackState = VideoPlaybackState.Empty;
    private string? _currentMediaPath;
    private string? _displayedTitleMediaPath;
    private IntPtr _hwnd;
    private Task? _closeTask;
    private IntPtr _videoHwnd;

    public VideoPlayerView(IVideoPlaybackService player, IVideoThumbnailService thumbnailService)
        : this(player, thumbnailService, Coordinator)
    {
    }

    public VideoPlayerView(
        IVideoPlaybackService player,
        IVideoThumbnailService thumbnailService,
        PlaybackCoordinator playbackCoordinator)
    {
        InitializeComponent();
        VideoNetwork.GoLive += () => Host.ReturnToLive();

        _player = player;
        _thumbnailService = thumbnailService;
        _playbackCoordinator = playbackCoordinator;
        _playbackCoordinator.PlaybackQueueChanged += PlaybackCoordinator_PlaybackQueueChanged;
        _playbackCoordinator.AudioPlaybackOptionsChanged +=
            PlaybackCoordinator_PlaybackOptionsChanged;
        _player.WindowStateChanged += PlayerWindow_WindowStateChanged;
        _player.SwapChainChanged += PlayerWindow_SwapChainChanged;
        _player.PlaybackStateChanged += PlayerWindow_PlaybackStateChanged;
        _player.VideoSizeChanged += PlayerWindow_VideoSizeChanged;
        _player.ChaptersChanged += PlayerWindow_ChaptersChanged;
        _player.PlaybackClosed += PlayerWindow_PlaybackClosed;
        _usesD3D11Composition = UseD3D11CompositionVideoOutput();
        _hwnd = WindowNative.GetWindowHandle(Host);
        // The host may already be active when this view subscribes to Activated.
        _isWindowActive = NativeWindowEffects.IsForegroundWindow(_hwnd);
        _playerChromeTimer = DispatcherQueue.CreateTimer();
        _playerChromeTimer.IsRepeating = false;
        _playerChromeTimer.Interval = PlayerChromeAutoHideDelay;
        _playerChromeTimer.Tick += PlayerChromeTimer_Tick;
        // A pointer press can focus the UserControl itself. Its content grid
        // only receives keys originating at the grid or below it.
        _shortcutDispatcher = new(_shortcuts);
        _shortcuts.Changed += ShortcutsChanged;
        KeyDown += PlayerWindow_KeyDown;
        HookVideoVolumeSliderInput();
        _pauseBadgeTimer = DispatcherQueue.CreateTimer();
        _pauseBadgeTimer.Interval = TimeSpan.FromMilliseconds(480);
        _pauseBadgeTimer.IsRepeating = false;
        _pauseBadgeTimer.Tick += PauseBadgeTimer_Tick;
        _miniHideTimer = DispatcherQueue.CreateTimer();
        InitializeMiniPlayer();

        if (_usesD3D11Composition)
        {
            HookCompositionInput();
        }
        else
        {
            _videoHwnd = NativeMpvHostWindow.Create(_hwnd, HandleVideoKeyDown, HandleVideoMouseInput);
            AudioFallbackPanel.Visibility = Visibility.Collapsed;
        }

        Title = GetPlayerResourceString("PlayerWindow_DefaultTitle", "Koukei Player");
        ApplyPlayerPalette();
        InitializePlayerAccessibility();
        RefreshShortcutHints();
        ThemeHelper.ThemeChanged += PlayerWindow_ThemeChanged;
        SubscribeSystemAppearanceEvents();
        UpdateControlBarLayout(1120, 700);
        ResizePlayerSurface();
        AppWindow.Changed += PlayerWindow_AppWindowChanged;
        Host.Activated += PlayerWindow_Activated;
        RefreshPlaybackQueue();
        _isPlaybackUiReady = true;
        AttachVideoPreferences();
    }

    private void PlayerWindow_ThemeChanged(object? sender, AppThemeChangedEventArgs args) =>
        ReapplyPlayerPaletteFromSystem();

    private void PlayerWindow_SystemColorsChanged(UISettings sender, object args)
    {
        ReapplyPlayerPaletteFromSystem();
    }

    private void SubscribeSystemAppearanceEvents()
    {
        try
        {
            _uiSettings.ColorValuesChanged += PlayerWindow_SystemColorsChanged;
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
                _uiSettings.ColorValuesChanged -= PlayerWindow_SystemColorsChanged;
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

    private void ReapplyPlayerPaletteFromSystem()
    {
        if (_isClosed)
        {
            return;
        }

        _ = DispatcherQueue.TryEnqueue(() =>
        {
            if (!_isClosed)
            {
                ApplyPlayerPalette();
            }
        });
    }

    private void ApplyPlayerPalette()
    {
        var palette = new PlayerThemePalette();
        _playerPalette = palette;

        // The volume Slider template looks up these keys in the local resource scope.
        void SetSliderBrush(string key, Color color) =>
            ((SolidColorBrush)RootPanel.Resources[key]).Color = color;

        SetSliderBrush("SliderTrackFill", palette.SliderTrack);
        SetSliderBrush("SliderTrackFillPointerOver", palette.SliderTrackHover);
        SetSliderBrush("SliderTrackValueFill", palette.Progress);
        SetSliderBrush("SliderTrackValueFillPointerOver", palette.ProgressHover);
        SetSliderBrush("SliderThumbFill", palette.Foreground);
        SetSliderBrush("SliderThumbFillPointerOver", palette.Foreground);
        SetSliderBrush("SliderThumbBackground", palette.Foreground);
        SetSliderBrush("SliderThumbBackgroundPointerOver", palette.Foreground);

        void ApplyTimeline(PlayerSeekBar timeline) =>
            timeline.ApplyPalette(palette.SliderTrack, palette.Progress, palette.Foreground, palette.MutedForeground, palette.AccentHover);

        ApplyTimeline(PlaybackSeekBar);
        ApplyTimeline(MiniSeekBar);
        ApplyTitleBarButtonVisibility(_isPlayerChromeVisible);
    }

    private void InitializePlayerAccessibility()
    {
        SetPlayerElementDescription(
            PlaybackSeekBar,
            GetPlayerResourceString("PlayerWindow_Seek", "Playback position"));
        SetPlayerElementDescription(
            PlayerMoreButton,
            GetPlayerResourceString("PlayerWindow_More", "More playback options"));
        SetPlayerElementDescription(
            MuteButton,
            GetPlayerResourceString("PlayerWindow_OpenVolume", "Open volume controls"));
        OpenScreenshotButton.Content = _resourceLoader.GetString("VideoOptions_OpenLocation");
        VideoOptionsHeading.Text = _resourceLoader.GetString("VideoOptions_Title");
        SetPlayerElementDescription(VideoOptionsCloseButton, _resourceLoader.GetString("VideoOptions_Close"));
        AutomationProperties.SetLiveSetting(PlayPauseButton, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(MiniPlayPauseButton, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(VideoPlaylistCountText, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(AudioTitleText, AutomationLiveSetting.Polite);
        UpdateFullScreenButton(false);
        UpdatePictureInPictureAccessibility(false);
    }

    private void SetPlayerElementDescription(FrameworkElement element, string description, bool refreshHint = false)
    {
        if (!refreshHint && AutomationProperties.GetName(element) == description &&
            ToolTipService.GetToolTip(element) != null) return;
        AutomationProperties.SetName(element, description);
        var hint = AutomationProperties.GetAcceleratorKey(element);
        ToolTipService.SetToolTip(element, string.IsNullOrEmpty(hint) ? description :
            string.Format(_resourceLoader.GetString("ShortcutHint"), description, hint));
    }

    private string GetPlayerResourceString(string key, string fallback)
    {
        var value = _resourceLoader.GetString(key);
        return string.IsNullOrWhiteSpace(value) ? fallback : value;
    }
}
