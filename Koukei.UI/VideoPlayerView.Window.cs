using Koukei.Video;
using Koukei.UI.Helpers;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics;

namespace Koukei.UI;

public sealed partial class VideoPlayerView
{
    private const string MiniExpand2MirroredGlyph = "\uEE47";
    private const string MiniContract2MirroredGlyph = "\uEE49";
    private const int MinimumPictureInPictureWidth = 360;
    private const int MinimumPictureInPictureHeight = 240;
    private const int MaximumPictureInPictureWidth = 720;
    private const int MaximumPictureInPictureHeight = 480;
    private static readonly TimeSpan ForegroundActivationSettleDelay =
        TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan[] ForegroundActivationRetrySchedule =
    [
        TimeSpan.Zero,
        TimeSpan.FromMilliseconds(75),
        TimeSpan.FromMilliseconds(200),
        TimeSpan.FromMilliseconds(450),
        TimeSpan.FromMilliseconds(900)
    ];

    private bool _isAlwaysOnTop;
    private bool _isFullScreen;
    private bool _isPictureInPicture;
    private bool _isWindowActive;
    private CancellationTokenSource? _foregroundActivationCancellation;
    private long _foregroundActivationRequestId;
    private RectInt32? _fullScreenRestoreBounds;
    private RectInt32? _restoreBounds;

    private void RequestForegroundActivation()
    {
        if (_isClosed || _isClosing)
        {
            return;
        }

        CancelForegroundActivationRequest(stopTaskbarFlash: true);

        var cancellation = new CancellationTokenSource();
        _foregroundActivationCancellation = cancellation;
        var requestId = Interlocked.Increment(ref _foregroundActivationRequestId);
        _ = RetryForegroundActivationAsync(requestId, cancellation);
    }

    private async Task RetryForegroundActivationAsync(
        long requestId,
        CancellationTokenSource cancellation)
    {
        var stopwatch = Stopwatch.StartNew();
        var windowShowRequested = false;
        try
        {
            // Let a closing picker finish restoring its owner before the first
            // foreground attempt, then keep observing through the retry schedule.
            foreach (var retryAt in ForegroundActivationRetrySchedule)
            {
                var delay = retryAt - stopwatch.Elapsed;
                if (delay > TimeSpan.Zero)
                {
                    await Task.Delay(delay, cancellation.Token);
                }

                cancellation.Token.ThrowIfCancellationRequested();
                if (_isClosed ||
                    _isClosing ||
                    requestId != Interlocked.Read(ref _foregroundActivationRequestId))
                {
                    return;
                }

                if (retryAt < ForegroundActivationSettleDelay)
                {
                    if (NativeWindowEffects.IsForegroundWindow(_hwnd))
                    {
                        NativeWindowEffects.StopTaskbarFlash(_hwnd);
                        FocusPlayerSurface();
                    }
                    continue;
                }

                // Bringing the window forward never expands the 小窗 tile: when Back lands while
                // the video is still loading, the late request must leave the tile in place.
                if (!windowShowRequested)
                {
                    if (!_isMiniMode)
                    {
                        AttachToHost();
                    }

                    windowShowRequested = true;
                }

                if (NativeWindowEffects.IsForegroundWindow(_hwnd))
                {
                    NativeWindowEffects.StopTaskbarFlash(_hwnd);
                    FocusPlayerSurface();
                    continue;
                }

                if (!NativeWindowEffects.CanRequestForegroundActivation())
                {
                    continue;
                }

                if (NativeWindowEffects.BringToFront(_hwnd))
                {
                    NativeWindowEffects.StopTaskbarFlash(_hwnd);
                    FocusPlayerSurface();
                }
            }

            if (_isClosed ||
                _isClosing ||
                requestId != Interlocked.Read(ref _foregroundActivationRequestId))
            {
                return;
            }

            if (NativeWindowEffects.IsForegroundWindow(_hwnd))
            {
                NativeWindowEffects.StopTaskbarFlash(_hwnd);
                FocusPlayerSurface();
            }
            else
            {
                NativeWindowEffects.FlashTaskbar(_hwnd);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        finally
        {
            if (ReferenceEquals(_foregroundActivationCancellation, cancellation))
            {
                _foregroundActivationCancellation = null;
            }

            cancellation.Dispose();
        }
    }

    private bool CancelForegroundActivationRequest(bool stopTaskbarFlash)
    {
        var cancellation = _foregroundActivationCancellation;
        if (cancellation is not null)
        {
            _foregroundActivationCancellation = null;
            Interlocked.Increment(ref _foregroundActivationRequestId);
            cancellation.Cancel();
        }

        if (stopTaskbarFlash)
        {
            NativeWindowEffects.StopTaskbarFlash(_hwnd);
        }

        return cancellation is not null;
    }

    private async void FullScreenButton_Click(object sender, RoutedEventArgs args)
    {
        await SetFullScreenAsync(!_isFullScreen);
    }

    private async void PictureInPictureButton_Click(object sender, RoutedEventArgs args)
    {
        await ExecutePlaybackCommandAsync(() => _player.SetAlwaysOnTopAsync(!_isAlwaysOnTop));
    }

    private void PlayerWindow_Activated(object sender, WindowActivatedEventArgs args)
    {
        _isWindowActive = args.WindowActivationState != WindowActivationState.Deactivated;
        if (_isWindowActive)
        {
            var isForegroundRequestPending =
                _foregroundActivationCancellation is not null;
            NativeWindowEffects.StopTaskbarFlash(_hwnd);
            NotifyPlayerInteraction();
            if (isForegroundRequestPending ||
                args.WindowActivationState == WindowActivationState.CodeActivated)
            {
                FocusPlayerSurface();
            }
        }
        else
        {
            _isPointerOverControlBar = false;
            _isPointerOverTitleBarDragRegion = false;
            HidePlayerChrome(cancelAutoHide: true);
        }
    }

    private async Task SetFullScreenAsync(bool isFullScreen)
    {
        try
        {
            await _player.SetFullscreenAsync(isFullScreen);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Could not sync fullscreen state with mpv: {ex.Message}");
        }
        ApplyFullScreen(isFullScreen);
    }

    private void PlayerWindow_WindowStateChanged(object? sender, VideoWindowStateChangedEventArgs args)
    {
        if (_isClosed || args.SessionId != _player.SessionId)
        {
            return;
        }

        _ = DispatcherQueue.TryEnqueue(() =>
        {
            if (_isClosed || args.SessionId != _player.SessionId)
            {
                return;
            }

            if (args.IsFullscreen is { } isFullScreen)
            {
                ApplyFullScreen(isFullScreen);
            }

            if (args.IsAlwaysOnTop is { } isAlwaysOnTop)
            {
                ApplyAlwaysOnTop(isAlwaysOnTop);
            }
        });
    }

    private void ApplyFullScreen(bool isFullScreen)
    {
        if (_isFullScreen == isFullScreen &&
            AppWindow.Presenter.Kind == (isFullScreen ? AppWindowPresenterKind.FullScreen : AppWindowPresenterKind.Overlapped))
        {
            if (!isFullScreen)
            {
                ApplyTransparentTitleBarPresenter();
            }

            UpdateFullScreenButton(isFullScreen);
            return;
        }

        if (isFullScreen && _isPictureInPicture)
        {
            ExitPictureInPictureMode();
        }

        _isFullScreen = isFullScreen;
        if (isFullScreen)
        {
            _fullScreenRestoreBounds = new RectInt32(
                AppWindow.Position.X,
                AppWindow.Position.Y,
                AppWindow.Size.Width,
                AppWindow.Size.Height);
            AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
        }
        else
        {
            ApplyTransparentTitleBarPresenter();
            if (_fullScreenRestoreBounds is { } restoreBounds)
            {
                AppWindow.MoveAndResize(restoreBounds);
                _fullScreenRestoreBounds = null;
            }
        }

        ResizePlayerSurface();
        UpdateFullScreenButton(isFullScreen);
        FocusPlayerSurface();
    }

    private void ApplyAlwaysOnTop(bool isAlwaysOnTop)
    {
        if (_isAlwaysOnTop == isAlwaysOnTop)
        {
            return;
        }

        _isAlwaysOnTop = isAlwaysOnTop;
        NativeWindowEffects.SetTopMost(_hwnd, isAlwaysOnTop);
        if (isAlwaysOnTop)
        {
            EnterPictureInPictureMode();
            NativeWindowEffects.BringToFront(_hwnd);
        }
        else
        {
            ExitPictureInPictureMode();
        }

        PictureInPictureIcon.Glyph = isAlwaysOnTop
            ? MiniExpand2MirroredGlyph
            : MiniContract2MirroredGlyph;
        UpdatePictureInPictureAccessibility(isAlwaysOnTop);
    }

    private void UpdateFullScreenButton(bool isFullScreen)
    {
        FullScreenIcon.Glyph = isFullScreen ? "\uE73F" : "\uE740";
        var description = GetPlayerResourceString(
            isFullScreen ? "PlayerWindow_ExitFullScreen" : "PlayerWindow_EnterFullScreen",
            isFullScreen ? "Exit fullscreen" : "Enter fullscreen");
        SetPlayerElementDescription(FullScreenButton, description);
        MoreFullScreenItem.Text = description;
        AutomationProperties.SetItemStatus(
            FullScreenButton,
            GetPlayerResourceString(
                isFullScreen ? "AudioPlayer_StateOn" : "AudioPlayer_StateOff",
                isFullScreen ? "On" : "Off"));
    }

    private void UpdatePictureInPictureAccessibility(bool isAlwaysOnTop)
    {
        var description = GetPlayerResourceString(
            isAlwaysOnTop
                ? "PlayerWindow_ExitPictureInPicture"
                : "PlayerWindow_EnterPictureInPicture",
            isAlwaysOnTop ? "Exit picture in picture" : "Enter picture in picture");
        SetPlayerElementDescription(PictureInPictureButton, description);
        MorePictureInPictureItem.Text = description;
        AutomationProperties.SetItemStatus(
            PictureInPictureButton,
            GetPlayerResourceString(
                isAlwaysOnTop ? "AudioPlayer_StateOn" : "AudioPlayer_StateOff",
                isAlwaysOnTop ? "On" : "Off"));
    }

    private void EnterPictureInPictureMode()
    {
        if (_isPictureInPicture)
        {
            return;
        }

        _restoreBounds = new RectInt32(
            AppWindow.Position.X,
            AppWindow.Position.Y,
            AppWindow.Size.Width,
            AppWindow.Size.Height);
        _isPictureInPicture = true;

        if (_isFullScreen)
        {
            _isFullScreen = false;
            ApplyTransparentTitleBarPresenter();
        }

        var workArea = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        AppWindow.MoveAndResize(GetPictureInPictureBounds(workArea));
        ResizePlayerSurface();
        FocusPlayerSurface();
    }

    private RectInt32 GetPictureInPictureBounds(RectInt32 workArea)
    {
        var rasterScale = RootPanel.XamlRoot?.RasterizationScale is > 0 and var scale
            ? scale
            : 1d;
        var margin = Math.Max(1, (int)Math.Round(16 * rasterScale));
        var availableWidth = Math.Max(1, workArea.Width - margin * 2);
        var availableHeight = Math.Max(1, workArea.Height - margin * 2);

        var minimumWidth = Math.Min(
            availableWidth,
            Math.Max(1, (int)Math.Round(MinimumPictureInPictureWidth * rasterScale)));
        var minimumHeight = Math.Min(
            availableHeight,
            Math.Max(1, (int)Math.Round(MinimumPictureInPictureHeight * rasterScale)));
        var maximumWidth = Math.Min(
            availableWidth,
            Math.Max(minimumWidth, (int)Math.Round(MaximumPictureInPictureWidth * rasterScale)));
        var maximumHeight = Math.Min(
            availableHeight,
            Math.Max(minimumHeight, (int)Math.Round(MaximumPictureInPictureHeight * rasterScale)));
        var preferredWidth = Math.Clamp(
            (int)Math.Round(workArea.Width * 0.32),
            minimumWidth,
            maximumWidth);
        var preferredHeight = Math.Clamp(
            (int)Math.Round(workArea.Height * 0.38),
            minimumHeight,
            maximumHeight);

        var videoAspect = _currentVideoPixelWidth > 0 && _currentVideoPixelHeight > 0
            ? _currentVideoPixelWidth / (double)_currentVideoPixelHeight
            : _restoreBounds is { Height: > 0 } restoreBounds
                ? restoreBounds.Width / (double)restoreBounds.Height
                : 16d / 9d;
        var minimumUsableAspect = minimumWidth / (double)preferredHeight;
        var maximumUsableAspect = preferredWidth / (double)minimumHeight;
        var windowAspect = Math.Clamp(videoAspect, minimumUsableAspect, maximumUsableAspect);

        var width = preferredWidth;
        var height = Math.Max(1, (int)Math.Round(width / windowAspect));
        if (height > preferredHeight)
        {
            height = preferredHeight;
            width = Math.Max(1, (int)Math.Round(height * windowAspect));
        }

        var x = workArea.X + workArea.Width - width - margin;
        var y = workArea.Y + workArea.Height - height - margin;
        return new RectInt32(x, y, width, height);
    }

    private void ExitPictureInPictureMode()
    {
        if (!_isPictureInPicture)
        {
            return;
        }

        _isPictureInPicture = false;
        if (_restoreBounds is { } restoreBounds)
        {
            ApplyTransparentTitleBarPresenter();
            AppWindow.MoveAndResize(restoreBounds);
            _restoreBounds = null;
        }

        ResizePlayerSurface();
        FocusPlayerSurface();
    }

    private void ApplyTransparentTitleBarPresenter()
    {
        if (!_isAttached || _isMiniMode)
        {
            return;
        }

        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(true, true);
            ApplyTransparentTitleBar();
            return;
        }

        var overlappedPresenter = OverlappedPresenter.Create();
        overlappedPresenter.SetBorderAndTitleBar(true, true);
        AppWindow.SetPresenter(overlappedPresenter);
        ApplyTransparentTitleBar();
    }

    private void ApplyTransparentTitleBar()
    {
        Host.UseTitleBar(TitleBarDragRegion);
        ApplyTitleBarButtonVisibility(_isPlayerChromeVisible);
    }

    /// <summary>
    /// The native caption buttons follow the player palette and fade with the rest of the chrome:
    /// while it is hidden they are transparent, and a hovered button still shows its glyph.
    /// </summary>
    private void ApplyTitleBarButtonVisibility(bool isVisible)
    {
        if (!_isAttached || _isMiniMode || _playerPalette is not { } palette || !AppWindowTitleBar.IsCustomizationSupported())
        {
            return;
        }

        var transparent = Microsoft.UI.Colors.Transparent;
        var titleBar = AppWindow.TitleBar;
        titleBar.ButtonBackgroundColor = transparent;
        titleBar.ButtonInactiveBackgroundColor = transparent;
        titleBar.ButtonForegroundColor = isVisible ? palette.Foreground : transparent;
        titleBar.ButtonInactiveForegroundColor = isVisible ? palette.MutedForeground : transparent;
        titleBar.ButtonHoverForegroundColor = palette.ButtonHoverForeground;
        titleBar.ButtonHoverBackgroundColor = palette.ButtonHoverBackground;
        titleBar.ButtonPressedForegroundColor = palette.ButtonHoverForeground;
        titleBar.ButtonPressedBackgroundColor = palette.ButtonPressedBackground;
    }

    private void PlayerWindow_AppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        PlaybackVisibilityChanged?.Invoke(this, EventArgs.Empty);
        if (args.DidSizeChange)
        {
            ResizePlayerSurface();
            if (RootPanel.ActualWidth > 0 && RootPanel.ActualHeight > 0)
            {
                UpdateControlBarLayout(RootPanel.ActualWidth, RootPanel.ActualHeight);
            }
        }
    }
}
