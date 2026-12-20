using Koukei.Video;
using Koukei.UI.Controls;
using Koukei.UI.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Koukei.UI;

public sealed partial class VideoPlayerView
{
    private static readonly TimeSpan LoadingFeedbackDelay = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan LoadingFeedbackMinimumVisibleDuration = TimeSpan.FromMilliseconds(180);
    private CancellationTokenSource? _loadingFeedbackCancellation;
    private DateTimeOffset? _loadingFeedbackShownAt;
    private static WeakReference? s_lastView;

    // The coordinator owns the mixed queue and requests the selected file only.
    // UI operations share this gate with close, but never issue queue commands under it.
    internal static Task ShowPlaylistAsync(
        IReadOnlyList<(string Title, string FilePath)> items,
        int startIndex,
        PlayerActivationIntent activationIntent,
        bool deferForegroundActivation,
        CancellationToken cancellationToken,
        Func<VideoPlayerView> createVideoView)
    {
        var selectedItem = items[startIndex];
        return RunOnPlayerUiThreadAsync(async () =>
        {
            await s_videoOperationGate.WaitAsync(cancellationToken);
            try
            {
                if (s_current is not { _isClosed: false, _isClosing: false } view)
                {
                    // A retired XAML tree can stall the managed render thread
                    // for several frames. Request background cleanup between sessions,
                    // never while advancing the queue on a live view.
                    if (s_lastView is { IsAlive: true })
                        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: false);
                    view = createVideoView();
                }
                s_current = view;
                await view.PlayAsync(selectedItem.Title, selectedItem.FilePath,
                    activationIntent, deferForegroundActivation, cancellationToken);
            }
            finally
            {
                s_videoOperationGate.Release();
            }
        });
    }

    public static Task CloseCurrentAsync()
    {
        return RunOnPlayerUiThreadAsync(CloseCurrentOnUiThreadAsync);
    }

    internal static Task RequestCurrentForegroundActivationAsync()
    {
        return RunOnPlayerUiThreadAsync(() =>
        {
            if (s_current is { _isClosed: false, _isClosing: false } window)
            {
                window.RequestForegroundActivation();
            }

            return Task.CompletedTask;
        });
    }

    /// <summary>当前播放: the full player again, from the 小窗 tile too.</summary>
    internal static Task ShowCurrentAsync()
    {
        return RunOnPlayerUiThreadAsync(() =>
        {
            if (s_current is { _isClosed: false, _isClosing: false } window)
            {
                window.ShowFullPlayer();
            }

            return Task.CompletedTask;
        });
    }

    // An explicit request for this video (当前播放, a queue pick): expand the tile, then come forward.
    private void ShowFullPlayer()
    {
        if (_desktopVideo != null) RestoreDesktopVideo();
        if (_isMiniMode)
        {
            AttachToHost();
        }

        RequestForegroundActivation();
    }

    private static Task CloseCurrentOnUiThreadAsync()
    {
        return s_current is { _isClosed: false } window
            ? window.CloseWithAnimationAsync(userInitiated: false)
            : Task.CompletedTask;
    }

    private static Task RunOnPlayerUiThreadAsync(Func<Task> action)
    {
        var dispatcher = s_current?.DispatcherQueue ?? App.MainWindow?.DispatcherQueue;
        if (dispatcher is null || dispatcher.HasThreadAccess)
        {
            return action();
        }

        var completion = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        if (!dispatcher.TryEnqueue(async () =>
            {
                try
                {
                    await action();
                    completion.TrySetResult(true);
                }
                catch (OperationCanceledException exception)
                {
                    completion.TrySetCanceled(exception.CancellationToken);
                }
                catch (Exception exception)
                {
                    completion.TrySetException(exception);
                }
            }))
        {
            completion.TrySetException(
                new InvalidOperationException("The player UI dispatcher is unavailable."));
        }

        return completion.Task;
    }

    private async Task PlayAsync(
        string title,
        string filePath,
        PlayerActivationIntent activationIntent,
        bool deferForegroundActivation,
        CancellationToken cancellationToken)
    {
        ApplyDisplayedMediaTitle(title, filePath);
        PlaybackSeekBar.CancelSeek();
        _isSeeking = false;
        ResetSeekPreviewSession();
        _previewStreamId = null;
        _currentMediaPath = filePath;
        var mini = !_isActivated && _usesD3D11Composition ? Host.TakeSuspendedMini(activationIntent) : null;
        _currentVideoPixelWidth = mini?.Width ?? 0;
        _currentVideoPixelHeight = mini?.Height ?? 0;
        _shouldApplyInitialVideoSize = true;
        _chapterList = [];
        PlaybackSeekBar.SetChapters(Array.Empty<PlayerSeekBarChapter>());
        NotifyPlayerInteraction();
        ApplyPlaybackState(_playbackState with
        {
            Network = null,
            Status = VideoPlaybackStatus.Loading,
            ErrorMessage = null,
            IsPaused = false,
            Position = 0,
            Duration = 0,
            IsSeekable = false,
            PlaylistPosition = -1,
            PlaylistCount = 0
        });

        if (!_isActivated ||
            (_isMiniMode && activationIntent == PlayerActivationIntent.UserInitiated))
        {
            // The first video takes over the main window's content; later ones reuse the view.
            // A video the user opens while the 小窗 tile shows brings the full player back.
            AttachToHost(restoreMini: mini.HasValue);
        }

        if (activationIntent == PlayerActivationIntent.BackgroundContinuation)
        {
            CancelForegroundActivationRequest(stopTaskbarFlash: true);
        }

        var loadingFeedback = BeginLoadingFeedback();

        try
        {
            ResizePlayerSurface();

            // Keep the panel and its swap chain attached when replacing a single file.
            string[] playlist = [filePath];
            if (_usesD3D11Composition)
            {
                // Resolve the current monitor before libmpv creates the renderer,
                // including when playback is being restored after unlocking.
                await UpdateVideoDisplayAsync(cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                var size = GetCompositionPixelSize();
                await _player.PlayPlaylistWithD3D11CompositionAsync(
                    playlist, 0, size.Width, size.Height, cancellationToken);
                if (_isMiniMode) await _player.SetFillOutputAsync(false, cancellationToken);
                ScheduleCompositionSizeUpdate();
            }
            else
            {
                await _player.PlayPlaylistAsync(playlist, 0, _videoHwnd, cancellationToken);
            }

            await RefreshPlaybackStateAsync();
        }
        catch
        {
            CloseView();
            throw;
        }
        finally
        {
            await EndLoadingFeedbackAsync(loadingFeedback);
        }

        if (activationIntent == PlayerActivationIntent.UserInitiated &&
            !deferForegroundActivation)
        {
            RequestForegroundActivation();
        }
    }

    private CancellationTokenSource BeginLoadingFeedback()
    {
        CancelLoadingFeedback(setFinalVisualState: false);
        _loadingFeedbackShownAt = null;
        var cancellation = new CancellationTokenSource();
        _loadingFeedbackCancellation = cancellation;
        _ = ShowLoadingFeedbackAfterDelayAsync(cancellation);
        return cancellation;
    }

    private async Task ShowLoadingFeedbackAfterDelayAsync(CancellationTokenSource cancellation)
    {
        try
        {
            await Task.Delay(LoadingFeedbackDelay, cancellation.Token);
            if (!ReferenceEquals(_loadingFeedbackCancellation, cancellation) ||
                cancellation.IsCancellationRequested ||
                _isClosed ||
                _isClosing)
            {
                return;
            }

            _loadingFeedbackShownAt = DateTimeOffset.UtcNow;
            LoadingRing.IsActive = true;
            await MotionHelper.ShowAsync(
                LoadingRing,
                MotionPreset.Fast,
                MotionDirection.None,
                distance: 0,
                cancellationToken: cancellation.Token);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task EndLoadingFeedbackAsync(CancellationTokenSource cancellation)
    {
        if (!ReferenceEquals(_loadingFeedbackCancellation, cancellation))
        {
            return;
        }

        cancellation.Cancel();
        if (_loadingFeedbackShownAt is { } shownAt &&
            LoadingRing.Visibility == Visibility.Visible)
        {
            var elapsed = DateTimeOffset.UtcNow - shownAt;
            var remaining = LoadingFeedbackMinimumVisibleDuration - elapsed;
            if (remaining > TimeSpan.Zero)
            {
                await Task.Delay(remaining);
            }
        }

        if (!ReferenceEquals(_loadingFeedbackCancellation, cancellation))
        {
            return;
        }

        await MotionHelper.HideAsync(
            LoadingRing,
            MotionPreset.Fast,
            MotionDirection.None,
            distance: 0);
        if (!ReferenceEquals(_loadingFeedbackCancellation, cancellation))
        {
            return;
        }

        LoadingRing.IsActive = false;
        _loadingFeedbackShownAt = null;
        _loadingFeedbackCancellation = null;
        cancellation.Dispose();
    }

    private void CancelLoadingFeedback(bool setFinalVisualState = true)
    {
        var cancellation = _loadingFeedbackCancellation;
        _loadingFeedbackCancellation = null;
        _loadingFeedbackShownAt = null;
        if (cancellation is not null)
        {
            cancellation.Cancel();
            cancellation.Dispose();
        }

        if (!setFinalVisualState)
        {
            return;
        }

        LoadingRing.IsActive = false;
        MotionHelper.CancelMotion(LoadingRing);
        MotionHelper.SetVisibleInstant(LoadingRing, isVisible: false);
    }

    private void PlayerWindow_PlaybackClosed(object? sender, VideoPlaybackClosedEventArgs args)
    {
        if (_isClosed)
        {
            return;
        }

        _ = DispatcherQueue.TryEnqueue(() =>
        {
            if (args.SessionId == _player.SessionId) CloseAfterPlaybackClosed();
        });
    }

    private void CloseAfterPlaybackClosed()
    {
        if (_isClosed || _isClosing)
        {
            return;
        }

        _ = CloseWithAnimationAsync();
    }

    private Task CloseWithAnimationAsync(bool userInitiated = true)
    {
        if (_closeTask is not null)
        {
            return _closeTask;
        }

        if (_isClosed || _isClosing)
        {
            return Task.CompletedTask;
        }

        if (userInitiated) _playbackCoordinator.CancelPendingVideoActivation(_player.SessionId);
        _closeTask = CloseWithAnimationSerializedAsync();
        return _closeTask;
    }

    private async Task CloseWithAnimationSerializedAsync()
    {
        await s_videoOperationGate.WaitAsync();
        try
        {
            await CloseWithAnimationCoreUnderGateAsync();
        }
        finally
        {
            s_videoOperationGate.Release();
        }
    }

    private async Task CloseWithAnimationCoreUnderGateAsync()
    {
        if (_isClosed)
        {
            return;
        }

        _isClosing = true;
        StopDisplayUpdates();
        VideoOptionsFlyout.Hide();
        _subtitlePanel?.Hide();
        CancelMiniInteraction();
        UpdatePauseOverlay(isPaused: false);
        CancelLoadingFeedback();
        CancelVideoQueueThumbnailLoading();
        PlaybackSeekBar.CancelSeek();
        _isSeeking = false;
        CancelForegroundActivationRequest(stopTaskbarFlash: true);
        ResetSeekPreviewSession();
        _playerChromeTimer.Stop();

        lock (_compositionResizeLock)
        {
            _hasPendingCompositionResize = false;
            _compositionResizeCancellation?.Cancel();
        }

        // Stop accepting native-pointer events before the mpv context is destroyed.
        _player.SwapChainChanged -= PlayerWindow_SwapChainChanged;

        try
        {
            // The picture stays on screen while the host fades the video layer out as one piece: the
            // 小窗 tile's shadow, picture and frame (or the full player) leave together. Releasing the
            // swap chain first made the video vanish before its tile.
            if (_isAttached && App.MainWindow is { } host)
            {
                await host.FadeOutVideoAsync(this);
            }

            ReleaseSwapChain();
            // Hand the window back as soon as the layer has faded: shutting mpv down and saving the
            // position can take a moment, and the page (or the tile's spot) must not wait for it.
            DetachFromHost();
            await _player.CloseAsync();
            await _playbackCoordinator.FlushPlaybackProgressAsync();
        }
        finally
        {
            CloseView();
            await _closedCompletion.Task;
        }
    }

    /// <summary>
    /// Shows the player in the main window (idempotent): it covers the window, title bar included,
    /// and takes over the caption area until it closes.
    /// </summary>
    private void AttachToHost(bool restoreMini = false)
    {
        if (_isClosed || _isClosing)
        {
            return;
        }

        var wasAttached = _isAttached;
        var wasMini = _isMiniMode;
        _isAttached = true;
        _isActivated = true;
        // Loaded can focus the main video panel. Set the tile state first so
        // even the initial layout and swap-chain binding stay in mini mode.
        if (restoreMini) PrepareMiniChrome();
        Host.ShowVideoView(this, restoreMini);
        if (wasMini)
        {
            ExitMiniMode();
        }

        ApplyTransparentTitleBarPresenter();
        if (!wasAttached || wasMini)
        {
            _ = MotionHelper.ShowAsync(this, MotionPreset.Standard, MotionDirection.None, distance: 0);
            PlaybackVisibilityChanged?.Invoke(this, EventArgs.Empty);
        }

        if (wasMini)
        {
            FocusPlayerSurface();
        }
    }

    /// <summary>Leaves window-level modes, hands the main window back and runs the view cleanup.</summary>
    private void CloseView()
    {
        if (_isClosed)
        {
            return;
        }

        ReleaseSwapChain();
        DetachFromHost();
        OnViewClosed();
    }

    /// <summary>Leaves window-level modes and gives the main window back to its pages (idempotent).</summary>
    private void DetachFromHost()
    {
        if (_isAttached)
        {
            if (_isAlwaysOnTop)
            {
                _isAlwaysOnTop = false;
                NativeWindowEffects.SetTopMost(_hwnd, false);
            }

            ExitPictureInPictureMode();
            if (_isFullScreen)
            {
                ApplyFullScreen(false);
            }

            _isAttached = false;
            _isMiniMode = false;
            App.MainWindow?.HideVideoView(this, _currentVideoPixelWidth, _currentVideoPixelHeight);
        }
    }

    private void CloseVideoButton_Click(object sender, RoutedEventArgs args) => _ = EnterMiniModeAsync();

    private void OnViewClosed()
    {
        _isClosed = true;
        DetachVideoPreferences();
        StopDisplayUpdates();
        _pauseBadgeTimer.Tick -= PauseBadgeTimer_Tick;
        UpdatePauseOverlay(isPaused: false);
        DisposeMiniPlayer();
        CancelForegroundActivationRequest(stopTaskbarFlash: true);
        CancelLoadingFeedback();
        CancelVideoQueueThumbnailLoading();
        CancelPendingVideoVolume();
        // Continuations are asynchronous and return to the UI dispatcher, so the
        // close gate is released only after this event handler has unwound.
        _closedCompletion.TrySetResult(true);
        ResetSeekPreviewSession();
        _playerChromeTimer.Stop();
        _transcriptRead?.Cancel();
        _playerChromeTimer.Tick -= PlayerChromeTimer_Tick;
        _openPlayerFlyouts.Clear();
        CancelPlayerChromeMotion();
        lock (_compositionResizeLock)
        {
            _hasPendingCompositionResize = false;
            _isCompositionResizeWorkerRunning = false;
            _compositionResizeCancellation?.Cancel();
            _compositionResizeCancellation?.Dispose();
            _compositionResizeCancellation = null;
        }

        if (App.MainWindow is { } host)
        {
            host.Activated -= PlayerWindow_Activated;
            host.AppWindow.Changed -= PlayerWindow_AppWindowChanged;
        }

        ThemeHelper.ThemeChanged -= PlayerWindow_ThemeChanged;
        UnsubscribeSystemAppearanceEvents();
        _shortcuts.Changed -= ShortcutsChanged;
        KeyDown -= PlayerWindow_KeyDown;
        _player.WindowStateChanged -= PlayerWindow_WindowStateChanged;
        _player.SwapChainChanged -= PlayerWindow_SwapChainChanged;
        _player.PlaybackStateChanged -= PlayerWindow_PlaybackStateChanged;
        _player.VideoSizeChanged -= PlayerWindow_VideoSizeChanged;
        _player.ChaptersChanged -= PlayerWindow_ChaptersChanged;
        _player.PlaybackClosed -= PlayerWindow_PlaybackClosed;
        _playbackCoordinator.PlaybackQueueChanged -= PlaybackCoordinator_PlaybackQueueChanged;
        _playbackCoordinator.AudioPlaybackOptionsChanged -=
            PlaybackCoordinator_PlaybackOptionsChanged;

        if (_videoHwnd != IntPtr.Zero)
        {
            NativeMpvHostWindow.Destroy(_videoHwnd);
            _videoHwnd = IntPtr.Zero;
        }

        ReleaseVideoQueueThumbnails();
        if (ReferenceEquals(s_current, this))
        {
            s_lastView = new(this);
            s_current = null;
        }

        PlaybackVisibilityChanged?.Invoke(this, EventArgs.Empty);
    }
}
