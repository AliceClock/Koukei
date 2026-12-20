using Koukei.Video;
using Koukei.UI.Controls;
using Koukei.UI.Helpers;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Koukei.UI;

public sealed partial class VideoPlayerView
{
    private static readonly TimeSpan VideoVolumeDebounceDelay = TimeSpan.FromMilliseconds(50);
    private const double VideoVolumeConfirmationTolerance = 0.5;

    private readonly DispatcherQueueTimer _pauseBadgeTimer;
    private bool _isVideoVolumeAdjusting;
    private bool _isUpdatingPlaybackControls;
    private Symbol _requestedPlayPauseSymbol = Symbol.Play;
    private Symbol _requestedVolumeSymbol = Symbol.Volume;
    private bool? _displayedShuffleEnabled;
    private AudioRepeatMode? _displayedRepeatMode;
    private CancellationTokenSource? _videoVolumeCancellation;
    private double _lastAudibleVolume = 100;
    private double? _pendingVideoVolume;
    private readonly object _videoStateDispatchLock = new();
    private VideoPlaybackState? _pendingVideoState;
    private bool _videoStateDispatchPending;

    private async void PlayPauseButton_Click(object sender, RoutedEventArgs args)
    {
        await TogglePauseAsync();
    }

    private async void PlayPauseMenuItem_Click(object sender, RoutedEventArgs args)
    {
        await TogglePauseAsync();
    }

    private async void PreviousButton_Click(object sender, RoutedEventArgs args)
    {
        await ExecutePlaybackCommandAsync(() => _playbackCoordinator.PlayPreviousAsync());
    }

    private async void NextButton_Click(object sender, RoutedEventArgs args)
    {
        await ExecutePlaybackCommandAsync(() => _playbackCoordinator.PlayNextAsync());
    }

    private void ShuffleButton_Click(object sender, RoutedEventArgs args)
    {
        NotifyPlayerInteraction();
        _playbackCoordinator.IsShuffleEnabled = !_playbackCoordinator.IsShuffleEnabled;
        UpdateVideoPlaybackModeControls();
    }

    private void RepeatButton_Click(object sender, RoutedEventArgs args)
    {
        NotifyPlayerInteraction();
        _playbackCoordinator.RepeatMode = _playbackCoordinator.RepeatMode switch
        {
            AudioRepeatMode.Off => AudioRepeatMode.All,
            AudioRepeatMode.All => AudioRepeatMode.One,
            _ => AudioRepeatMode.Off
        };
        UpdateVideoPlaybackModeControls();
    }

    private void UpdateVideoPlaybackModeControls()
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
            var animate = _displayedShuffleEnabled.HasValue;
            _displayedShuffleEnabled = isShuffleEnabled;
            UIElement outgoing = isShuffleEnabled
                ? ShuffleInactiveIcon
                : ShuffleActiveIcon;
            UIElement incoming = isShuffleEnabled
                ? ShuffleActiveIcon
                : ShuffleInactiveIcon;
            if (animate)
            {
                _ = MotionHelper.CrossFadeAsync(
                    outgoing,
                    incoming,
                    MotionPreset.Fast,
                    MotionDirection.None);
            }
            else
            {
                MotionHelper.SetVisibleInstant(outgoing, isVisible: false);
                MotionHelper.SetVisibleInstant(incoming, isVisible: true);
            }
        }

        var repeatGlyph = repeatMode == AudioRepeatMode.One ? "\uE8ED" : "\uE8EE";
        if (_displayedRepeatMode != repeatMode)
        {
            var animate = _displayedRepeatMode.HasValue;
            _displayedRepeatMode = repeatMode;
            if (!string.Equals(RepeatActiveGlyph.Glyph, repeatGlyph, StringComparison.Ordinal))
            {
                if (animate)
                {
                    _ = MotionHelper.SwapContentAsync(
                        RepeatActiveGlyph,
                        () => RepeatActiveGlyph.Glyph = repeatGlyph,
                        MotionPreset.Fast);
                }
                else
                {
                    RepeatActiveGlyph.Glyph = repeatGlyph;
                }
            }

            UIElement outgoing = isRepeatEnabled
                ? RepeatInactiveIcon
                : RepeatActiveIcon;
            UIElement incoming = isRepeatEnabled
                ? RepeatActiveIcon
                : RepeatInactiveIcon;
            if (animate)
            {
                _ = MotionHelper.CrossFadeAsync(
                    outgoing,
                    incoming,
                    MotionPreset.Fast,
                    MotionDirection.None);
            }
            else
            {
                MotionHelper.SetVisibleInstant(outgoing, isVisible: false);
                MotionHelper.SetVisibleInstant(incoming, isVisible: true);
            }
        }

        MoreRepeatIcon.Glyph = repeatGlyph;
        var hasQueue = PlaybackQueue.Count > 0;
        ShuffleButton.IsEnabled = hasQueue;
        RepeatButton.IsEnabled = hasQueue;
        MoreShuffleItem.IsEnabled = hasQueue;
        MoreRepeatItem.IsEnabled = hasQueue;

        var shuffleName = GetPlayerResourceString(
            "PlayerWindow_Shuffle",
            "Shuffle");
        var shuffleAction = GetPlayerResourceString(
            isShuffleEnabled
                ? "PlayerWindow_ShuffleDisable"
                : "PlayerWindow_ShuffleEnable",
            isShuffleEnabled ? "Turn shuffle off" : "Turn shuffle on");
        AutomationProperties.SetName(ShuffleButton, shuffleName);
        ToolTipService.SetToolTip(ShuffleButton, shuffleAction);
        AutomationProperties.SetItemStatus(
            ShuffleButton,
            GetPlayerResourceString(
                isShuffleEnabled
                    ? "PlayerWindow_StateOn"
                    : "PlayerWindow_StateOff",
                isShuffleEnabled ? "On" : "Off"));
        MoreShuffleItem.Text = shuffleAction;
        AutomationProperties.SetName(MoreShuffleItem, shuffleAction);
        AutomationProperties.SetItemStatus(
            MoreShuffleItem,
            AutomationProperties.GetItemStatus(ShuffleButton));

        var repeatName = GetPlayerResourceString(
            "PlayerWindow_Repeat",
            "Repeat");
        var repeatAction = GetPlayerResourceString(
            repeatMode switch
            {
                AudioRepeatMode.All => "PlayerWindow_RepeatOneEnable",
                AudioRepeatMode.One => "PlayerWindow_RepeatDisable",
                _ => "PlayerWindow_RepeatEnable"
            },
            repeatMode switch
            {
                AudioRepeatMode.All => "Switch to repeat one",
                AudioRepeatMode.One => "Turn repeat off",
                _ => "Turn repeat all on"
            });
        AutomationProperties.SetName(RepeatButton, repeatName);
        ToolTipService.SetToolTip(RepeatButton, repeatAction);
        AutomationProperties.SetItemStatus(
            RepeatButton,
            GetPlayerResourceString(
                repeatMode switch
                {
                    AudioRepeatMode.All => "PlayerWindow_RepeatStateAll",
                    AudioRepeatMode.One => "PlayerWindow_RepeatStateOne",
                    _ => "PlayerWindow_StateOff"
                },
                repeatMode switch
                {
                    AudioRepeatMode.All => "Repeat all",
                    AudioRepeatMode.One => "Repeat one",
                    _ => "Off"
                }));
        MoreRepeatItem.Text = repeatAction;
        AutomationProperties.SetName(MoreRepeatItem, repeatAction);
        AutomationProperties.SetItemStatus(
            MoreRepeatItem,
            AutomationProperties.GetItemStatus(RepeatButton));
    }

    private async void RewindButton_Click(object sender, RoutedEventArgs args)
    {
        if (!CanSeekCurrentMedia())
        {
            return;
        }

        var seekSeconds = GetAdaptiveSeekSeconds(_playbackState.Duration);
        await ExecutePlaybackCommandAsync(() => JumpAsync(-seekSeconds, relative: true));
    }

    private async void ForwardButton_Click(object sender, RoutedEventArgs args)
    {
        if (!CanSeekCurrentMedia())
        {
            return;
        }

        var seekSeconds = GetAdaptiveSeekSeconds(_playbackState.Duration);
        await ExecutePlaybackCommandAsync(() => JumpAsync(seekSeconds, relative: true));
    }

    private bool HasPlaybackFailure =>
        _playbackState.Status == VideoPlaybackStatus.Failed || !string.IsNullOrWhiteSpace(_playbackState.ErrorMessage);

    private async Task TogglePauseAsync()
    {
        var state = _playbackState;
        await ExecutePlaybackCommandAsync(() => _playbackCoordinator.SetPausedAsync(
            !HasPlaybackFailure && state.Status != VideoPlaybackStatus.Stopped && !state.IsPaused, state.SessionId));
    }

    private async Task ToggleMuteAsync()
    {
        var isEffectivelyMuted = _playbackState.IsMuted || _playbackState.Volume <= 0;
        if (!isEffectivelyMuted)
        {
            await ExecutePlaybackCommandAsync(() => _player.SetMutedAsync(true));
            return;
        }

        if (_playbackState.Volume <= 0)
        {
            await ExecutePlaybackCommandAsync(
                () => _player.SetVolumeAsync(Math.Clamp(_lastAudibleVolume, 1, 100)));
        }

        if (_playbackState.IsMuted)
        {
            await ExecutePlaybackCommandAsync(() => _player.SetMutedAsync(false));
        }
    }

    private async Task ExecutePlaybackCommandAsync(Func<Task> command)
    {
        try
        {
            await command();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            ShowCommandFailure(ex.Message);
        }
        finally
        {
            if (!_isClosed && !_isClosing)
            {
                try
                {
                    var focusedElement = FocusManager.GetFocusedElement(RootPanel.XamlRoot);
                    if (focusedElement is null || ReferenceEquals(focusedElement, RootPanel))
                    {
                        FocusPlayerSurface();
                    }
                }
                catch
                {
                }
            }
        }
    }

    private void VolumeSlider_ValueChanged(
        object sender,
        RangeBaseValueChangedEventArgs args)
    {
        var targetVolume = args.NewValue;
        VolumeValueText.Text = $"{targetVolume:0}%";
        if (targetVolume > 0)
        {
            _lastAudibleVolume = Math.Clamp(targetVolume, 1, 100);
        }

        if (!_isPlaybackUiReady || _isUpdatingPlaybackControls)
        {
            return;
        }

        _ = QueueVideoVolumeAsync(targetVolume);
    }

    private async Task QueueVideoVolumeAsync(
        double volume,
        bool commitImmediately = false)
    {
        var targetVolume = Math.Clamp(volume, 0, 100);
        _pendingVideoVolume = targetVolume;
        var cancellation = new CancellationTokenSource();
        var previousCancellation = _videoVolumeCancellation;
        _videoVolumeCancellation = cancellation;
        previousCancellation?.Cancel();

        try
        {
            if (!commitImmediately)
            {
                await Task.Delay(VideoVolumeDebounceDelay, cancellation.Token);
            }

            await _player.SetVolumeAsync(targetVolume, cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch
        {
            if (ReferenceEquals(_videoVolumeCancellation, cancellation))
            {
                _pendingVideoVolume = null;
            }
        }
        finally
        {
            if (ReferenceEquals(_videoVolumeCancellation, cancellation))
            {
                _videoVolumeCancellation = null;
            }

            cancellation.Dispose();
        }
    }

    private void HookVideoVolumeSliderInput()
    {
        VolumeSlider.AddHandler(
            UIElement.PointerPressedEvent,
            new PointerEventHandler(VolumeSlider_PointerPressed),
            handledEventsToo: true);
        VolumeSlider.AddHandler(
            UIElement.PointerReleasedEvent,
            new PointerEventHandler(VolumeSlider_PointerAdjustmentCompleted),
            handledEventsToo: true);
        VolumeSlider.AddHandler(
            UIElement.PointerCanceledEvent,
            new PointerEventHandler(VolumeSlider_PointerAdjustmentCompleted),
            handledEventsToo: true);
        VolumeSlider.AddHandler(
            UIElement.PointerCaptureLostEvent,
            new PointerEventHandler(VolumeSlider_PointerAdjustmentCompleted),
            handledEventsToo: true);
    }

    private void VolumeSlider_PointerPressed(
        object sender,
        PointerRoutedEventArgs args)
    {
        _isVideoVolumeAdjusting = true;
    }

    private void VolumeSlider_PointerAdjustmentCompleted(
        object sender,
        PointerRoutedEventArgs args)
    {
        if (!_isVideoVolumeAdjusting)
        {
            return;
        }

        _isVideoVolumeAdjusting = false;
        _ = QueueVideoVolumeAsync(VolumeSlider.Value, commitImmediately: true);
    }

    private void CancelPendingVideoVolume()
    {
        var cancellation = _videoVolumeCancellation;
        _videoVolumeCancellation = null;
        _pendingVideoVolume = null;
        _isVideoVolumeAdjusting = false;
        cancellation?.Cancel();
    }

    private void PlayerWindow_PlaybackStateChanged(object? sender, VideoPlaybackStateChangedEventArgs args)
    {
        if (_isClosed || _isClosing)
        {
            return;
        }

        lock (_videoStateDispatchLock)
        {
            _pendingVideoState = args.State;
            if (_videoStateDispatchPending) return;
            _videoStateDispatchPending = true;
        }
        if (!DispatcherQueue.TryEnqueue(() =>
        {
            VideoPlaybackState? state;
            lock (_videoStateDispatchLock) { state = _pendingVideoState; _pendingVideoState = null; _videoStateDispatchPending = false; }
            if (state is not null && !_isClosed && !_isClosing && state.SessionId == _player.SessionId)
            {
                ApplyPlaybackState(state);
            }
        })) lock (_videoStateDispatchLock) { _videoStateDispatchPending = false; _pendingVideoState = null; }
    }

    private async void RetryPlayback_Click(object sender, RoutedEventArgs args)
    {
        try
        {
            PlaybackErrorBar.IsOpen = false;
            await _playbackCoordinator.ReplayCurrentAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { ShowPlaybackFailure(ex.Message); }
    }

    private async Task RefreshPlaybackStateAsync()
    {
        try
        {
            ApplyPlaybackState(await _player.GetPlaybackStateAsync());
        }
        catch
        {
        }
    }

    private void ApplyPlaybackState(VideoPlaybackState state)
    {
        var previous = _playbackState;
        _playbackState = state;
        CheckEnding(previous, state);
        _monitorProbe?.Observe(state);
        if (previous.SessionId != state.SessionId)
        {
            if (_previewSession != null) ResetSeekPreviewSession();
            VideoSessionChanged(state.SessionId);
            if (_transcriptSession != Guid.Empty) TranscriptFlyout.Hide();
            _subtitlePanel?.Hide();
            UpdateLoopRange(null, null);
            _pictureControls = new();
            _aspectOverride = null;
        }
        if (_transcriptSession == state.SessionId && _transcriptSession != Guid.Empty) UpdateCurrentLine(state.Position);
        var failed = HasPlaybackFailure;
        // Progress ticks must not reopen a dismissed failure or restart the pause badge.
        if (state.SessionId != previous.SessionId || state.ErrorMessage != previous.ErrorMessage ||
            (state.Status == VideoPlaybackStatus.Failed) != (previous.Status == VideoPlaybackStatus.Failed))
        {
            if (failed) ShowPlaybackFailure(state.Network != null ? Host.StreamMessage(state.SessionId) : state.ErrorMessage ?? string.Empty);
            else InfoBarFeedback.Resolve(PlaybackErrorBar, nameof(ShowPlaybackFailure));
        }
        var pauseChanged = state.IsPaused != previous.IsPaused;
        if (pauseChanged || (failed && state.Status != previous.Status))
            UpdatePauseOverlay(state.IsPaused && !failed);

        _isUpdatingPlaybackControls = true;
        try
        {
            var duration = double.IsFinite(state.Duration) && state.Duration > 0 ? state.Duration : 0;
            var position = double.IsFinite(state.Position) ? Math.Clamp(state.Position, 0, state.IsSeekable && duration > 0 ? duration : double.MaxValue) : 0;
            var canSeek = state.IsSeekable && duration > 0 && !_isClosing;

            PlaybackSeekBar.Maximum = Math.Max(1, duration);
            if (!canSeek && _previewGesture != null) HideSeekPreview();
            PlaybackSeekBar.IsEnabled = canSeek;
            VideoNetwork.Update(failed ? null : state.Network, canSeek);
            PlaybackSeekBar.BufferedUntil = canSeek && state.Network is { } cache ? position + cache.Seconds : 0;
            if (state.Network is { } source && source.Title != previous.Network?.Title && _currentMediaPath != null)
                ApplyDisplayedMediaTitle(source.Title, _currentMediaPath);
            if (!_isSeeking)
            {
                PlaybackSeekBar.Value = state.Network != null && !canSeek ? 0 : position;
            }

            var engineVolume = Math.Clamp(state.Volume, 0, 100);
            if (_pendingVideoVolume is double requestedVolume &&
                Math.Abs(engineVolume - requestedVolume) <= VideoVolumeConfirmationTolerance)
            {
                _pendingVideoVolume = null;
            }

            var displayedVolume = _pendingVideoVolume ?? (_isVideoVolumeAdjusting ? VolumeSlider.Value : engineVolume);
            VolumeSlider.Value = displayedVolume;
            VolumeValueText.Text = $"{displayedVolume:0}%";
            if (_pendingVideoVolume is null && !_isVideoVolumeAdjusting && engineVolume > 0)
            {
                _lastAudibleVolume = Math.Clamp(engineVolume, 1, 100);
            }
            CurrentTimeText.Text = FormatTime(_isSeeking ? PlaybackSeekBar.Value : position);
            DurationText.Text = state.Network != null && !canSeek ? "—" : FormatTime(duration);
            SpeedText.Text = FormatPlaybackSpeed(state.Speed);
            var canResume = state.IsPaused || state.Status is VideoPlaybackStatus.Stopped or VideoPlaybackStatus.Failed;
            SetPlayPauseSymbol(canResume ? Symbol.Play : Symbol.Pause);
            var muted = state.IsMuted || state.Volume <= 0;
            SetVolumeSymbol(muted ? Symbol.Mute : Symbol.Volume);
            var playPauseDescription = canResume
                ? GetPlayerResourceString("PlayerWindow_Play", "Play")
                : GetPlayerResourceString("PlayerWindow_Pause", "Pause");
            var playPauseStatus = state.IsPaused
                ? GetPlayerResourceString("PlayerWindow_StatePaused", "Paused")
                : GetPlayerResourceString("PlayerWindow_StatePlaying", "Playing");
            SetPlayerElementDescription(PlayPauseButton, playPauseDescription);
            ContextPlayPauseItem.Text = playPauseDescription;
            AutomationProperties.SetItemStatus(PlayPauseButton, playPauseStatus);
            if (_isMiniMode)
            {
                MiniMenuPlayPause.Text = playPauseDescription;
                UpdateMiniPlaybackState(position, duration, canSeek, displayedVolume, muted);
                SetPlayerElementDescription(MiniPlayPauseButton, failed ? MiniMenuRetry.Text : playPauseDescription);
                AutomationProperties.SetItemStatus(MiniPlayPauseButton, failed ? MiniStatusText.Text : playPauseStatus);
            }
            if (pauseChanged && !failed && state.Status is VideoPlaybackStatus.Playing or VideoPlaybackStatus.Paused)
            {
                var button = _isMiniMode ? MiniPlayPauseButton : PlayPauseButton;
                var peer = FrameworkElementAutomationPeer.FromElement(button) ?? FrameworkElementAutomationPeer.CreatePeerForElement(button);
                peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            }
            UpdateSeekButtonToolTips(duration);
            RewindButton.IsEnabled = canSeek;
            ForwardButton.IsEnabled = canSeek;
            PreviousButton.IsEnabled = _playbackCoordinator.CanPlayPrevious;
            NextButton.IsEnabled = _playbackCoordinator.CanPlayNext;
            MoreRewindItem.IsEnabled = RewindButton.IsEnabled;
            MoreForwardItem.IsEnabled = ForwardButton.IsEnabled;
            MorePreviousItem.IsEnabled = PreviousButton.IsEnabled;
            MoreNextItem.IsEnabled = NextButton.IsEnabled;
            MoreSpeedItem.Text = string.Format(
                GetPlayerResourceString("PlayerWindow_SpeedFormat", "Speed ({0})"),
                SpeedText.Text);
        }
        finally
        {
            _isUpdatingPlaybackControls = false;
        }
    }

    private void UpdatePauseOverlay(bool isPaused)
    {
        _pauseBadgeTimer.Stop();
        if (!isPaused || _isMiniMode || !MotionHelper.AnimationsEnabled)
        {
            MotionHelper.SetVisibleInstant(PauseOverlayVisual, isVisible: false);
            return;
        }

        _ = MotionHelper.ShowAsync(PauseOverlayVisual, MotionPreset.Fast, MotionDirection.None, distance: 0);
        _pauseBadgeTimer.Start();
    }

    private void PauseBadgeTimer_Tick(DispatcherQueueTimer sender, object args)
    {
        _ = MotionHelper.HideAsync(PauseOverlayVisual, MotionPreset.Fast, MotionDirection.None, distance: 0);
    }

    private void SetPlayPauseSymbol(Symbol symbol)
    {
        // Solid transport glyphs, matching the music dock.
        var glyph = symbol == Symbol.Pause ? "\uF8AE" : "\uF5B0";
        if (_isMiniMode) MiniPlayPauseIcon.Glyph = HasPlaybackFailure ? "\uE72C" : glyph;
        if (_requestedPlayPauseSymbol == symbol)
        {
            return;
        }

        _requestedPlayPauseSymbol = symbol;
        _ = MotionHelper.SwapContentAsync(
            PlayPauseIcon,
            () =>
            {
                if (_requestedPlayPauseSymbol == symbol)
                {
                    PlayPauseIcon.Glyph = glyph;
                }
            },
            MotionPreset.Fast);
    }

    private void SetVolumeSymbol(Symbol symbol)
    {
        if (_requestedVolumeSymbol == symbol)
        {
            return;
        }

        _requestedVolumeSymbol = symbol;
        _ = MotionHelper.SwapContentAsync(
            VolumeIcon,
            () =>
            {
                if (_requestedVolumeSymbol == symbol)
                {
                    VolumeIcon.Glyph = symbol == Symbol.Mute ? "\uE74F" : "\uE767";
                }
            },
            MotionPreset.Fast);
    }

    private bool CanSeekCurrentMedia()
    {
        return !_isClosed &&
            !_isClosing &&
            _playbackState.IsSeekable &&
            double.IsFinite(_playbackState.Duration) &&
            _playbackState.Duration > 0;
    }

    private static double GetAdaptiveSeekSeconds(double duration)
    {
        if (App.MainWindow?._options.Current.SeekSeconds is 5 or 10 or 15 or 30 or 60)
            return Host._options.Current.SeekSeconds;
        if (!double.IsFinite(duration) || duration <= 0)
        {
            return 10;
        }

        return duration switch
        {
            <= 10 * 60 => 5,
            <= 30 * 60 => 10,
            <= 60 * 60 => 15,
            <= 2 * 60 * 60 => 30,
            _ => 60
        };
    }

    private void UpdateSeekButtonToolTips(double duration)
    {
        var seekSeconds = GetAdaptiveSeekSeconds(duration);
        var rewindDescription = string.Format(
            GetPlayerResourceString("PlayerWindow_RewindFormat", "Rewind {0:0} seconds"),
            seekSeconds);
        var forwardDescription = string.Format(
            GetPlayerResourceString("PlayerWindow_ForwardFormat", "Forward {0:0} seconds"),
            seekSeconds);
        SetPlayerElementDescription(RewindButton, rewindDescription);
        SetPlayerElementDescription(ForwardButton, forwardDescription);
        RewindStepText.Text = ForwardStepText.Text = seekSeconds.ToString("0", System.Globalization.CultureInfo.CurrentCulture);
        MoreRewindItem.Text = rewindDescription;
        MoreForwardItem.Text = forwardDescription;
    }

    private void DurationText_SizeChanged(object sender, SizeChangedEventArgs args) =>
        CurrentTimeText.MinWidth = args.NewSize.Width;

    private static string FormatTime(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds <= 0)
        {
            return "0:00";
        }

        var time = TimeSpan.FromSeconds(seconds);
        return time.TotalHours >= 1
            ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}"
            : $"{time.Minutes}:{time.Seconds:00}";
    }
}
