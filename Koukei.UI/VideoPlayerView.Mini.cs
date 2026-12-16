using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Koukei.UI.Controls;
using Koukei.UI.Helpers;
using Koukei.Video;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using VirtualKey = Windows.System.VirtualKey;

namespace Koukei.UI;

public sealed partial class VideoPlayerView
{
    private enum MiniLayout { Full, Compact, Strip, Menu }

    private readonly DispatcherQueueTimer _miniHideTimer;
    private readonly HashSet<FlyoutBase> _miniOpenFlyouts = [];
    private readonly Dictionary<InputSystemCursorShape, InputSystemCursor> _miniCursors = [];
    private Pointer? _miniPointer;
    private Point _miniPressPosition;
    private bool _miniSuppressTap;
    private bool _miniTouchControlsVisible;
    private bool _miniControlsVisible;
    private bool _miniSeeking;
    private Guid _miniSeekSession;
    private string? _miniSeekMedia;
    private bool _miniVolumeAdjusting;
    private MiniLayout? _miniLayoutMode;
    private bool MiniIsControlStrip => _miniLayoutMode is MiniLayout.Strip or MiniLayout.Menu;
    private RoundedVideoSurface? _miniVideoSurfaceRenderer;

    private static double MiniToken(string key) => (double)Microsoft.UI.Xaml.Application.Current.Resources[key];

    private void InitializeMiniPlayer()
    {
        _miniHideTimer.Interval = TimeSpan.FromMilliseconds(MiniToken("KoukeiMiniVideoAutoHideMilliseconds"));
        _miniHideTimer.IsRepeating = false;
        _miniHideTimer.Tick += MiniHideTimer_Tick;
        MiniVolumeSlider.AddHandler(PointerPressedEvent, new PointerEventHandler(MiniVolume_PointerPressed), true);
        MiniVolumeSlider.AddHandler(PointerReleasedEvent, new PointerEventHandler(MiniVolume_PointerCompleted), true);
        MiniVolumeSlider.AddHandler(PointerCanceledEvent, new PointerEventHandler(MiniVolume_PointerCompleted), true);
        MiniVolumeSlider.AddHandler(PointerCaptureLostEvent, new PointerEventHandler(MiniVolume_PointerCompleted), true);
    }

    private async Task EnterMiniModeAsync()
    {
        if (_isClosed || _isClosing || _isMiniMode || !_isAttached) return;
        if (!_usesD3D11Composition || !Host._options.Current.MiniOnBack)
        {
            await CloseWithAnimationAsync();
            return;
        }
        if (_isFullScreen) await SetFullScreenAsync(false);
        if (_isAlwaysOnTop)
        {
            await ExecutePlaybackCommandAsync(() => _player.SetAlwaysOnTopAsync(false));
            ApplyAlwaysOnTop(false);
        }
        if (_isClosed || _isClosing || _isMiniMode) return;

        PlaybackSeekBar.CancelSeek();
        _isSeeking = false;
        foreach (var flyout in new List<FlyoutBase>(_openPlayerFlyouts)) flyout.Hide();
        _isMiniMode = true;
        CancelForegroundActivationRequest(stopTaskbarFlash: true);
        CancelPlayerChromeMotion();
        _playerChromeAutoHideCancellation?.Cancel();
        HideSeekPreview();
        _isPlayerChromeVisible = false;
        SetPlayerChromeOpacityInstant(0);
        ControlBar.Visibility = TitleBarRoot.Visibility = PauseOverlay.Visibility = Visibility.Collapsed;
        PlayerFeedback.Visibility = Visibility.Collapsed;
        ScreenshotFeedbackBar.IsOpen = false;
        UpdatePauseOverlay(isPaused: false);
        _isPointerOverMini = _miniTouchControlsVisible = false;
        _miniControlsVisible = false;
        MotionHelper.SetInstant(MiniControls, 0);
        MiniControls.IsHitTestVisible = false;
        MiniChrome.Visibility = Visibility.Visible;
        // Keep all of the picture, including subtitles at the edge, at every tile size.
        await ExecutePlaybackCommandAsync(() => _player.SetFillOutputAsync(false));
        if (_isClosed || _isClosing) return;
        try
        {
            SetVideoPanelSwapChain(_swapChainReference);
        }
        catch (Exception error)
        {
            ExitMiniMode();
            ReportPlaybackError(error);
            return;
        }
        Host.MinimizeVideoView(this);
        ApplyPlaybackState(_playbackState);
    }

    private void ExitMiniMode()
    {
        CancelMiniInteraction();
        _isMiniMode = false;
        if ((_aspectOverride ?? Host._options.Current.Aspect) == 2)
            _ = ExecutePlaybackCommandAsync(() => _player.SetFillOutputAsync(true));
        MiniVideoSurface.Visibility = Visibility.Collapsed;
        SetVideoPanelSwapChain(_swapChainReference);
        _miniLayoutMode = null;
        MiniChrome.Visibility = Visibility.Collapsed;
        VideoPanel.Visibility = Visibility.Visible;
        ControlBar.Visibility = TitleBarRoot.Visibility = PauseOverlay.Visibility = Visibility.Visible;
        PlayerFeedback.Visibility = Visibility.Visible;
        SetPlayerChromeVisible(true);
        SchedulePlayerChromeAutoHide();
    }

    internal void UpdateMiniLayout(bool isControlStrip)
    {
        if (!_isMiniMode) return;
        var width = RootPanel.ActualWidth;
        var mode = isControlStrip
            ? (width < MiniToken("KoukeiMiniVideoMenuOnlyWidth") ? MiniLayout.Menu : MiniLayout.Strip)
            : (width < MiniToken("KoukeiMiniVideoCompactWidth") ||
               RootPanel.ActualHeight < MiniToken("KoukeiMiniVideoCompactHeight") || _uiSettings.TextScaleFactor > 1.25
                ? MiniLayout.Compact : MiniLayout.Full);

        if (_miniLayoutMode != mode) ApplyMiniLayout(mode);

        // Keep the resize edges clear when there is room for all three 40 DIP targets.
        var target = MiniToken("KoukeiControlTargetSize");
        var gap = MiniToken("KoukeiSpace4");
        var side = Math.Clamp((width - 3 * target) / 2, 0, isControlStrip ? gap : 3 * gap);
        var spare = isControlStrip ? 2 * gap : Math.Max(0, RootPanel.ActualHeight - 2 * target - 2 * gap);
        var top = Math.Min(gap, spare / 2);
        var bottom = Math.Min(3 * gap, spare - top);
        MiniBottomActions.Margin = new Thickness(side, top, side, bottom);
        UpdateRoundedMiniSurface();
        UpdateMiniControls();
    }

    private void ApplyMiniLayout(MiniLayout mode)
    {
        var focused = XamlRoot is { } root ? FocusManager.GetFocusedElement(root) as UIElement : null;
        var focusState = focused?.FocusState ?? FocusState.Unfocused;
        var restoreFocus = focused is not null && IsWithin(focused, MiniChrome);
        _miniLayoutMode = mode;
        var strip = MiniIsControlStrip;
        var full = mode == MiniLayout.Full;

        MiniTimeText.Visibility = MiniDurationText.Visibility = full ? Visibility.Visible : Visibility.Collapsed;
        MiniPlayPauseButton.Visibility = MiniSeekBar.Visibility = mode == MiniLayout.Menu ? Visibility.Collapsed : Visibility.Visible;
        Grid.SetColumn(MiniMoreButton, mode == MiniLayout.Menu ? 2 : 5);
        MiniStripBackground.Visibility = strip ? Visibility.Visible : Visibility.Collapsed;
        MiniBottomFade.Visibility = MiniTopFade.Visibility = MiniTopChrome.Visibility = MiniVideoSurface.Visibility =
            strip ? Visibility.Collapsed : Visibility.Visible;
        UpdateMiniVolumeVisibility();

        if (restoreFocus && focusState != FocusState.Unfocused)
        {
            var target = IsMiniFocusTargetVisible(focused!) ? focused! : MiniMoreButton;
            target.Focus(focusState);
        }
    }

    private void MiniDurationText_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        MiniTimeText.MinWidth = args.NewSize.Width;
        UpdateMiniVolumeVisibility();
    }

    private void MiniBottomActions_SizeChanged(object sender, SizeChangedEventArgs args) => UpdateMiniVolumeVisibility();

    private void UpdateMiniVolumeVisibility()
    {
        // Keep both clocks and a usable seek target even for hour-long titles. Volume is also available in More.
        var required = 4 * MiniToken("KoukeiControlTargetSize") + 2 * MiniTimeText.MinWidth +
                       MiniTimeText.Margin.Left + MiniDurationText.Margin.Right;
        var show = _miniLayoutMode == MiniLayout.Full && MiniBottomActions.ActualWidth >= required;
        if (!show && MiniVolumeButton.FocusState != FocusState.Unfocused)
            MiniMoreButton.Focus(MiniVolumeButton.FocusState);
        MiniVolumeButton.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateRoundedMiniSurface()
    {
        if (!_isMiniMode || _miniVideoSurfaceRenderer is null) return;
        var radius = (CornerRadius)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiRadiusCard"];
        _miniVideoSurfaceRenderer.Update(RootPanel.ActualWidth, RootPanel.ActualHeight, radius.TopLeft);
    }

    private bool IsMiniFocusTargetVisible(UIElement element)
    {
        for (DependencyObject? current = element; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is UIElement { Visibility: Visibility.Collapsed }) return false;
            if (ReferenceEquals(current, MiniChrome)) return true;
        }
        return false;
    }

    private bool HasMiniKeyboardFocus()
    {
        if (XamlRoot is not { } root || FocusManager.GetFocusedElement(root) is not UIElement focused) return false;
        return focused.FocusState != FocusState.Pointer &&
            (ReferenceEquals(focused, RootPanel) || IsWithin(focused, MiniChrome));
    }

    private void UpdateMiniControls()
    {
        MiniMoreIcon.Glyph = _miniLayoutMode == MiniLayout.Menu && HasPlaybackFailure ? "\uE7BA" : "\uE712";
        var show = _isMiniMode && (MiniIsControlStrip || _isPointerOverMini || _miniTouchControlsVisible ||
            _playbackState.IsPaused || HasPlaybackFailure || HasMiniKeyboardFocus() ||
            _miniOpenFlyouts.Count > 0 || _miniPointer is not null || _miniSeeking || _miniVolumeAdjusting);
        MiniIdleProgress.Visibility = _isMiniMode && !show && _playbackState.Duration > 0
            ? Visibility.Visible : Visibility.Collapsed;
        if (_miniControlsVisible == show) return;
        _miniControlsVisible = show;
        MiniControls.IsHitTestVisible = show;
        if (show) _ = MotionHelper.ShowAsync(MiniControls, MotionPreset.Fast, MotionDirection.None, distance: 0);
        else _ = MotionHelper.HideAsync(MiniControls, MotionPreset.Fast, MotionDirection.None, distance: 0, collapse: false);
    }

    private void RevealMiniControls()
    {
        _miniTouchControlsVisible = true;
        _miniHideTimer.Stop();
        _miniHideTimer.Start();
        UpdateMiniControls();
    }

    private void MiniHideTimer_Tick(DispatcherQueueTimer sender, object args)
    {
        _miniTouchControlsVisible = false;
        UpdateMiniControls();
    }

    private void MiniChrome_PointerEntered(object sender, PointerRoutedEventArgs args)
    {
        if (args.Pointer.PointerDeviceType != PointerDeviceType.Touch) _isPointerOverMini = true;
        UpdateMiniControls();
    }

    private void MiniChrome_PointerExited(object sender, PointerRoutedEventArgs args)
    {
        if (_miniPointer is null) ProtectedCursor = null;
        _isPointerOverMini = false;
        UpdateMiniControls();
    }

    private static bool IsMiniInteractiveSource(object? source)
    {
        for (var element = source as DependencyObject; element is not null; element = VisualTreeHelper.GetParent(element))
        {
            if (element is ButtonBase or RangeBase or PlayerSeekBar) return true;
            if (element is Grid { Name: "MiniChrome" }) break;
        }
        return false;
    }

    private void MiniChrome_Tapped(object sender, TappedRoutedEventArgs args)
    {
        if (!_isMiniMode || IsMiniInteractiveSource(args.OriginalSource)) return;
        args.Handled = true;
        if (_miniSuppressTap) return;
        RevealMiniControls();
    }

    private void MiniChrome_DoubleTapped(object sender, DoubleTappedRoutedEventArgs args)
    {
        if (!_isMiniMode || _miniSuppressTap || IsMiniInteractiveSource(args.OriginalSource)) return;
        args.Handled = true;
        AttachToHost();
    }

    private MiniVideoResizeEdges GetMiniResizeEdges(Point point)
    {
        if (MiniIsControlStrip) return MiniVideoResizeEdges.None;
        var edge = MiniToken("KoukeiMiniVideoResizeEdge");
        var edges = MiniVideoResizeEdges.None;
        if (point.X <= edge) edges |= MiniVideoResizeEdges.Left;
        else if (point.X >= MiniChrome.ActualWidth - edge) edges |= MiniVideoResizeEdges.Right;
        if (point.Y <= edge) edges |= MiniVideoResizeEdges.Top;
        else if (point.Y >= MiniChrome.ActualHeight - edge) edges |= MiniVideoResizeEdges.Bottom;
        return edges;
    }

    private void SetMiniPointerCursor(MiniVideoResizeEdges edges)
    {
        if (edges == MiniVideoResizeEdges.None)
        {
            ProtectedCursor = null;
            return;
        }
        var horizontal = (edges & (MiniVideoResizeEdges.Left | MiniVideoResizeEdges.Right)) != 0;
        var vertical = (edges & (MiniVideoResizeEdges.Top | MiniVideoResizeEdges.Bottom)) != 0;
        var shape = horizontal && vertical
            ? edges is (MiniVideoResizeEdges.Left | MiniVideoResizeEdges.Top) or (MiniVideoResizeEdges.Right | MiniVideoResizeEdges.Bottom)
                ? InputSystemCursorShape.SizeNorthwestSoutheast : InputSystemCursorShape.SizeNortheastSouthwest
            : horizontal ? InputSystemCursorShape.SizeWestEast : InputSystemCursorShape.SizeNorthSouth;
        if (!_miniCursors.TryGetValue(shape, out var cursor)) _miniCursors[shape] = cursor = InputSystemCursor.Create(shape);
        ProtectedCursor = cursor;
    }

    private void MiniChrome_PointerPressed(object sender, PointerRoutedEventArgs args)
    {
        if (!_isMiniMode || _miniPointer is not null || IsMiniInteractiveSource(args.OriginalSource)) return;
        var point = args.GetCurrentPoint(MiniChrome);
        if (!point.Properties.IsLeftButtonPressed && args.Pointer.PointerDeviceType != PointerDeviceType.Touch) return;
        _miniSuppressTap = false;
        var edges = GetMiniResizeEdges(point.Position);
        RootPanel.Focus(FocusState.Pointer);
        RevealMiniControls();
        // The picture itself is fixed to its selected corner. Only edge handles resize it.
        if (edges == MiniVideoResizeEdges.None) return;
        _miniPressPosition = args.GetCurrentPoint(Host.MiniVideoCoordinateRoot).Position;
        if (!MiniChrome.CapturePointer(args.Pointer)) return;
        _miniPointer = args.Pointer;
        Host.BeginMiniVideoResize(edges);
        args.Handled = true;
    }

    private void MiniChrome_PointerMoved(object sender, PointerRoutedEventArgs args)
    {
        if (!_isMiniMode) return;
        if (_miniPointer is null)
        {
            if (args.Pointer.PointerDeviceType != PointerDeviceType.Touch && !IsMiniInteractiveSource(args.OriginalSource))
                SetMiniPointerCursor(GetMiniResizeEdges(args.GetCurrentPoint(MiniChrome).Position));
            else ProtectedCursor = null;
            return;
        }
        if (_miniPointer.PointerId != args.Pointer.PointerId) return;
        var point = args.GetCurrentPoint(Host.MiniVideoCoordinateRoot).Position;
        var dx = point.X - _miniPressPosition.X;
        var dy = point.Y - _miniPressPosition.Y;
        if (!_miniSuppressTap && Math.Sqrt(dx * dx + dy * dy) < MiniToken("KoukeiMiniVideoDragThreshold")) return;
        _miniSuppressTap = true;
        Host.UpdateMiniVideoResize(dx, dy);
        args.Handled = true;
    }

    private void MiniChrome_PointerReleased(object sender, PointerRoutedEventArgs args)
    {
        if (_miniPointer?.PointerId != args.Pointer.PointerId) return;
        CompleteMiniGesture(canceled: !_miniSuppressTap);
        RevealMiniControls();
        args.Handled = true;
    }

    private void MiniChrome_PointerCanceled(object sender, PointerRoutedEventArgs args)
    {
        if (_miniPointer?.PointerId == args.Pointer.PointerId) CompleteMiniGesture(canceled: true);
    }

    private void CompleteMiniGesture(bool canceled)
    {
        var pointer = _miniPointer;
        _miniPointer = null;
        if (pointer is not null)
        {
            Host.CompleteMiniVideoResize(canceled);
            MiniChrome.ReleasePointerCapture(pointer);
        }
        ProtectedCursor = null;
        UpdateMiniControls();
    }

    private void HandleMiniKeyDown(KeyRoutedEventArgs args)
    {
        if (!_isMiniMode || args.Handled) return;
        if (args.Key == VirtualKey.Escape && _miniPointer is not null)
        {
            _miniSuppressTap = true;
            CompleteMiniGesture(canceled: true);
            args.Handled = true;
            return;
        }
        // Buttons, sliders and the seek bar retain native keyboard behaviour. Never hook the shell's keys.
        if (IsMiniInteractiveSource(args.OriginalSource) || HasMpvModifierKeyDown()) return;
        if (args.Key is VirtualKey.Space or VirtualKey.M or VirtualKey.Enter or VirtualKey.Left or VirtualKey.Right)
            RootPanel.Focus(FocusState.Keyboard);
        switch (args.Key)
        {
            case VirtualKey.Space: _ = TogglePauseAsync(); break;
            case VirtualKey.M: _ = ToggleMuteAsync(); break;
            case VirtualKey.Enter: AttachToHost(); break;
            case VirtualKey.Left:
            case VirtualKey.Right:
                if (CanSeekCurrentMedia()) _ = ExecutePlaybackCommandAsync(() => _player.SeekRelativeAsync(
                    (args.Key == VirtualKey.Left ? -1 : 1) * GetAdaptiveSeekSeconds(_playbackState.Duration)));
                break;
            default: return;
        }
        args.Handled = true;
        RevealMiniControls();
    }

    private void MiniExpand_Click(object sender, RoutedEventArgs args) => AttachToHost();
    private void MiniClose_Click(object sender, RoutedEventArgs args) => _ = CloseWithAnimationAsync();

    private async void MiniPlayPause_Click(object sender, RoutedEventArgs args)
    {
        RevealMiniControls();
        await TogglePauseAsync();
    }

    private void MiniCorner_Click(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { Tag: string tag } && Enum.TryParse<MiniVideoCorner>(tag, out var corner))
        {
            MiniMoreFlyout.Hide();
            DispatcherQueue.TryEnqueue(() => { if (_isMiniMode && !_isClosing) Host.SetMiniVideoCorner(corner); });
        }
    }

    private void MiniSize_Click(object sender, RoutedEventArgs args)
    {
        if (sender is MenuFlyoutItem { Tag: double size })
        {
            MiniMoreFlyout.Hide();
            DispatcherQueue.TryEnqueue(() => { if (_isMiniMode && !_isClosing) Host.SetMiniVideoSize(size); });
        }
    }

    private void MiniFlyout_Opened(object? sender, object args)
    {
        if (sender is FlyoutBase flyout) _miniOpenFlyouts.Add(flyout);
        UpdateMiniControls();
    }

    private void MiniFlyout_Closed(object? sender, object args)
    {
        if (sender is FlyoutBase flyout && _miniOpenFlyouts.Remove(flyout) && _isMiniMode && !_isClosing)
            RevealMiniControls();
    }

    private void MiniVolumeButton_Click(object sender, RoutedEventArgs args)
    {
        var fromMenu = sender is MenuFlyoutItem;
        if (fromMenu) MiniMoreFlyout.Hide();
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_isMiniMode || _isClosing) return;
            RevealMiniControls();
            MiniVolumeFlyout.ShowAt(fromMenu || MiniVolumeButton.Visibility != Visibility.Visible ? MiniMoreButton : MiniVolumeButton,
                new FlyoutShowOptions { Placement = FlyoutPlacementMode.Top });
        });
    }

    private async void MiniMute_Click(object sender, RoutedEventArgs args) => await ToggleMuteAsync();

    private void MiniVolumeSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs args)
    {
        if (!_isPlaybackUiReady || _isUpdatingPlaybackControls || !_isMiniMode || _isClosing) return;
        var volume = args.NewValue;
        if (volume > 0) _lastAudibleVolume = volume;
        _ = QueueVideoVolumeAsync(volume);
    }

    private void MiniVolume_PointerPressed(object sender, PointerRoutedEventArgs args) => _miniVolumeAdjusting = true;
    private void MiniVolume_PointerCompleted(object sender, PointerRoutedEventArgs args)
    {
        if (!_miniVolumeAdjusting) return;
        _miniVolumeAdjusting = false;
        if (!_isClosing) _ = QueueVideoVolumeAsync(MiniVolumeSlider.Value, commitImmediately: true);
        UpdateMiniControls();
    }

    private void MiniSeekBar_SeekStarted(object? sender, EventArgs args)
    {
        if (!CanSeekCurrentMedia()) { MiniSeekBar.CancelSeek(); return; }
        _miniSeekSession = _player.SessionId;
        _miniSeekMedia = _currentMediaPath;
        _miniSeeking = true;
        UpdateMiniControls();
    }

    private void MiniSeekBar_SeekCanceled(object? sender, EventArgs args)
    {
        _miniSeeking = false;
        UpdateMiniControls();
    }

    private async void MiniSeekBar_SeekCompleted(object? sender, PlayerSeekBarSeekCompletedEventArgs args)
    {
        var canCommit = _miniSeeking && _miniSeekSession == _player.SessionId &&
            string.Equals(_miniSeekMedia, _currentMediaPath, StringComparison.OrdinalIgnoreCase) && CanSeekCurrentMedia();
        _miniSeeking = false;
        RevealMiniControls();
        if (canCommit && double.IsFinite(args.Value))
            await ExecutePlaybackCommandAsync(() => _playbackCoordinator.SeekAbsoluteAsync(args.Value, _miniSeekSession));
    }

    private void MiniSeekBar_ValueChanged(object? sender, PlayerSeekBarValueChangedEventArgs args)
    {
        if (!_isUpdatingPlaybackControls && _miniSeeking) UpdateMiniTime(args.NewValue, _playbackState.Duration);
    }

    private void UpdateMiniTime(double position, double duration)
    {
        var elapsed = FormatTime(position);
        var total = FormatTime(duration);
        if (MiniTimeText.Text == elapsed && MiniDurationText.Text == total) return;
        MiniTimeText.Text = elapsed;
        MiniDurationText.Text = total;
        MiniMenuTime.Text = $"{elapsed} / {total}";
        AutomationProperties.SetName(MiniTimeText, MiniMenuTime.Text);
    }

    private void UpdateMiniPlaybackState(double position, double duration, bool canSeek, double displayedVolume, bool muted)
    {
        MiniSeekBar.Maximum = Math.Max(1, duration);
        MiniSeekBar.IsEnabled = canSeek;
        if (!_miniSeeking) MiniSeekBar.Value = position;
        MiniIdleProgressScale.ScaleX = duration > 0 ? position / duration : 0;
        UpdateMiniTime(_miniSeeking ? MiniSeekBar.Value : position, duration);
        if (!_miniVolumeAdjusting) MiniVolumeSlider.Value = displayedVolume;
        MiniVolumeIcon.Glyph = MiniMuteIcon.Glyph = muted ? "\uE74F" : "\uE767";
        SetPlayerElementDescription(MiniMuteButton, GetPlayerResourceString(muted ? "PlayerWindow_Unmute" : "PlayerWindow_Mute", ""));
        var failed = HasPlaybackFailure;
        MiniMenuPlayPause.Visibility = MiniTitleText.Visibility = failed ? Visibility.Collapsed : Visibility.Visible;
        MiniMenuRetry.Visibility = failed ? Visibility.Visible : Visibility.Collapsed;
        MiniStatusText.Text = failed ? _resourceLoader.GetString("PlayerMini_PlaybackFailed") : string.Empty;
        MiniStatusText.Visibility = failed ? Visibility.Visible : Visibility.Collapsed;
        MiniMenuTitle.Text = failed ? MiniStatusText.Text : Title;
        AutomationProperties.SetItemStatus(MiniMoreButton, MiniStatusText.Text);
        UpdateMiniControls();
    }

    private void CancelMiniInteraction()
    {
        CompleteMiniGesture(canceled: true);
        MiniSeekBar.CancelSeek();
        _miniSeeking = _miniVolumeAdjusting = false;
        foreach (var flyout in new List<FlyoutBase>(_miniOpenFlyouts)) flyout.Hide();
        _miniOpenFlyouts.Clear();
        _miniTouchControlsVisible = _isPointerOverMini = false;
        _miniHideTimer.Stop();
    }

    private void DisposeMiniPlayer()
    {
        CancelMiniInteraction();
        _miniVideoSurfaceRenderer?.Dispose();
        _miniVideoSurfaceRenderer = null;
        _miniHideTimer.Tick -= MiniHideTimer_Tick;
        foreach (var cursor in _miniCursors.Values) cursor.Dispose();
        _miniCursors.Clear();
    }
}
