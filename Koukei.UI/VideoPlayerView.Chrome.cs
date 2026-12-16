using Koukei.UI.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using System;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;

namespace Koukei.UI;

public sealed partial class VideoPlayerView
{
    // Control-bar thresholds are based on the controls' actual 40/48 px targets,
    // group spacing, balanced side columns, and horizontal padding. They are
    // intentionally independent from the page-level responsive breakpoints.
    private const int MediumControlBarMinWidth = 600;
    private const int CompactControlBarMinWidth = 480;
    private const int NarrowControlBarMinWidth = 360;
    private const int CompactControlBarHeightThreshold = 260;
    private static readonly TimeSpan PlayerChromeAutoHideDelay = TimeSpan.FromSeconds(2.5);

    private bool _isPlayerChromeVisible = true;
    private bool _isPointerOverControlBar;
    private bool _isPointerOverTitleBarDragRegion;
    private CancellationTokenSource? _playerChromeMotionCancellation;
    private CancellationTokenSource? _playerChromeAutoHideCancellation;

    private void ControlBar_PointerEntered(object sender, PointerRoutedEventArgs args)
    {
        _isPointerOverControlBar = true;
        _playerChromeAutoHideCancellation?.Cancel();
        SetPlayerChromeVisible(true);
    }

    private void RootPanel_GotFocus(object sender, RoutedEventArgs args)
    {
        if (_isMiniMode) { UpdateMiniControls(); return; }
        if (!IsControlBarInputSource(args.OriginalSource))
        {
            return;
        }

        _playerChromeAutoHideCancellation?.Cancel();
        SetPlayerChromeVisible(true);
    }

    private void RootPanel_LostFocus(object sender, RoutedEventArgs args)
    {
        if (_isMiniMode) { DispatcherQueue.TryEnqueue(UpdateMiniControls); return; }
        _ = DispatcherQueue.TryEnqueue(() =>
        {
            if (!HasPlayerChromeKeyboardFocus())
            {
                SchedulePlayerChromeAutoHide();
            }
        });
    }

    private void ControlBar_PointerExited(object sender, PointerRoutedEventArgs args)
    {
        _isPointerOverControlBar = false;
        SchedulePlayerChromeAutoHide();
    }

    private void TitleBar_PointerEntered(object sender, PointerRoutedEventArgs args)
    {
        SetTitleBarPointerState(sender, isPointerOver: true);
        _playerChromeAutoHideCancellation?.Cancel();
        SetPlayerChromeVisible(true);
    }

    private void TitleBar_PointerExited(object sender, PointerRoutedEventArgs args)
    {
        SetTitleBarPointerState(sender, isPointerOver: false);
        SchedulePlayerChromeAutoHide();
    }

    private void SetTitleBarPointerState(object sender, bool isPointerOver)
    {
        if (ReferenceEquals(sender, TitleBarChrome))
        {
            _isPointerOverTitleBarDragRegion = isPointerOver;
        }
    }

    private bool IsPointerOverTitleBar => _isPointerOverTitleBarDragRegion;

    private void NotifyPlayerInteraction()
    {
        if (_isClosed || _isClosing || !_isWindowActive || _isMiniMode)
        {
            return;
        }

        SetPlayerChromeVisible(true);
        SchedulePlayerChromeAutoHide();
    }

    private void SchedulePlayerChromeAutoHide()
    {
        if (_isClosed || _isClosing || !_isWindowActive || _isMiniMode)
        {
            return;
        }

        var previous = _playerChromeAutoHideCancellation;
        previous?.Cancel();
        previous?.Dispose();
        _playerChromeAutoHideCancellation = null;

        if (_isPointerOverControlBar ||
            IsPointerOverTitleBar ||
            HasOpenPlayerFlyout ||
            HasPlayerChromeKeyboardFocus())
        {
            return;
        }

        var current = new CancellationTokenSource();
        _playerChromeAutoHideCancellation = current;
        _ = HidePlayerChromeAfterDelayAsync(current.Token);
    }

    private async Task HidePlayerChromeAfterDelayAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(PlayerChromeAutoHideDelay, cancellationToken);
            _ = DispatcherQueue.TryEnqueue(() =>
            {
                if (!_isClosed &&
                    !_isClosing &&
                    _isWindowActive &&
                    !_isSeeking &&
                    !_isPointerOverControlBar &&
                    !IsPointerOverTitleBar &&
                    !HasOpenPlayerFlyout &&
                    !HasPlayerChromeKeyboardFocus() &&
                    !cancellationToken.IsCancellationRequested)
                {
                    HidePlayerChrome(cancelAutoHide: false);
                }
            });
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void HidePlayerChrome(bool cancelAutoHide)
    {
        if (cancelAutoHide)
        {
            _playerChromeAutoHideCancellation?.Cancel();
        }

        SetPlayerChromeVisible(false);
    }

    private void SetPlayerChromeVisible(bool isVisible)
    {
        // Leave the subtitle area clear while the user adjusts timing.
        if (_openPlayerFlyouts.Contains(VideoOptionsFlyout)) isVisible = false;
        if (_isPlayerChromeVisible == isVisible || _isMiniMode)
        {
            return;
        }

        _isPlayerChromeVisible = isVisible;
        var targetOpacity = isVisible ? 1 : 0;
        CancelPlayerChromeMotion();

        if (isVisible)
        {
            ControlBar.IsHitTestVisible = true;
            TitleBarChrome.IsHitTestVisible = true;
            ApplyTitleBarButtonVisibility(isVisible: true);
        }
        else
        {
            ControlBar.IsHitTestVisible = false;
            TitleBarChrome.IsHitTestVisible = false;
            ApplyTitleBarButtonVisibility(isVisible: false);
        }

        if (!MotionHelper.AnimationsEnabled)
        {
            SetPlayerChromeOpacityInstant(targetOpacity);
            return;
        }

        var motionCancellation = new CancellationTokenSource();
        _playerChromeMotionCancellation = motionCancellation;
        _ = AnimatePlayerChromeAsync(isVisible, motionCancellation);
    }

    private async Task AnimatePlayerChromeAsync(
        bool isVisible,
        CancellationTokenSource motionCancellation)
    {
        try
        {
            var preset = isVisible ? MotionPreset.Standard : MotionPreset.Fast;
            var controlBarMotion = isVisible
                ? MotionHelper.ShowAsync(
                    ControlBar,
                    preset,
                    MotionDirection.Down,
                    distance: 8,
                    cancellationToken: motionCancellation.Token)
                : MotionHelper.HideAsync(
                    ControlBar,
                    preset,
                    MotionDirection.Down,
                    distance: 8,
                    collapse: false,
                    cancellationToken: motionCancellation.Token);
            var titleBarMotion = isVisible
                ? MotionHelper.ShowAsync(
                    TitleBarChrome,
                    preset,
                    MotionDirection.Up,
                    distance: 8,
                    cancellationToken: motionCancellation.Token)
                : MotionHelper.HideAsync(
                    TitleBarChrome,
                    preset,
                    MotionDirection.Up,
                    distance: 8,
                    collapse: false,
                    cancellationToken: motionCancellation.Token);
            var fadeMotions = new[] { ChromeTopFade, ChromeBottomFade }.Select(fade => isVisible
                ? MotionHelper.ShowAsync(fade, preset, MotionDirection.None, distance: 0, cancellationToken: motionCancellation.Token)
                : MotionHelper.HideAsync(fade, preset, MotionDirection.None, distance: 0, collapse: false, cancellationToken: motionCancellation.Token));
            await Task.WhenAll(new[] { controlBarMotion, titleBarMotion }.Concat(fadeMotions));
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            if (ReferenceEquals(_playerChromeMotionCancellation, motionCancellation))
            {
                _playerChromeMotionCancellation = null;
                motionCancellation.Dispose();
            }
        }
    }

    private void CancelPlayerChromeMotion()
    {
        _playerChromeMotionCancellation?.Cancel();
        _playerChromeMotionCancellation?.Dispose();
        _playerChromeMotionCancellation = null;
    }

    private void SetPlayerChromeOpacityInstant(double opacity)
    {
        MotionHelper.SetInstant(ControlBar, opacity, Vector3.Zero);
        MotionHelper.SetInstant(TitleBarChrome, opacity, Vector3.Zero);
        MotionHelper.SetInstant(ChromeTopFade, opacity, Vector3.Zero);
        MotionHelper.SetInstant(ChromeBottomFade, opacity, Vector3.Zero);
    }

    private void RootPanel_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (_isMiniMode) { UpdateMiniLayout(MiniIsControlStrip); return; }
        UpdateControlBarLayout(args.NewSize.Width, args.NewSize.Height);
    }

    private void UpdateControlBarLayout(double windowWidth, double windowHeight)
    {
        var resources = Microsoft.UI.Xaml.Application.Current.Resources;
        var focusedControl = RootPanel.XamlRoot is { } xamlRoot
            ? FocusManager.GetFocusedElement(xamlRoot) as Control
            : null;
        TitleBarRoot.Margin = (Thickness)Microsoft.UI.Xaml.Application.Current.Resources[
            windowWidth < MediumControlBarMinWidth
                ? "KoukeiVideoTitleBarCompactMargin"
                : "KoukeiVideoTitleBarMargin"];
        ControlBar.Margin = (Thickness)Microsoft.UI.Xaml.Application.Current.Resources[
            windowWidth < MediumControlBarMinWidth
                ? "KoukeiVideoControlBarCompactMargin"
                : "KoukeiVideoControlBarMargin"];
        // The floating panel can be narrower than the window, including in fullscreen.
        var controlBarWidth = Math.Max(0, Math.Min(
            ControlBar.MaxWidth,
            windowWidth - ControlBar.Margin.Left - ControlBar.Margin.Right));
        // Keep a stable three-part bar: queue/volume, transport, subtitles/window controls.
        // Less frequent actions stay in More at every width instead of competing with playback.
        var isMediumOrWider = controlBarWidth >= MediumControlBarMinWidth;
        var isCompactOrWider = controlBarWidth >= CompactControlBarMinWidth;
        var isNarrowOrWider = controlBarWidth >= NarrowControlBarMinWidth;
        var useCompactHeight = windowHeight < CompactControlBarHeightThreshold;

        PlaylistButton.Visibility = isMediumOrWider ? Visibility.Visible : Visibility.Collapsed;
        AudioTrackButton.Visibility = Visibility.Collapsed;
        SubtitleTrackButton.Visibility = isMediumOrWider ? Visibility.Visible : Visibility.Collapsed;
        MediaInfoButton.Visibility = Visibility.Collapsed;
        ScreenshotButton.Visibility = Visibility.Collapsed;
        SpeedButton.Visibility = Visibility.Collapsed;
        PictureInPictureButton.Visibility = Visibility.Collapsed;
        ShuffleButton.Visibility = Visibility.Collapsed;
        RepeatButton.Visibility = Visibility.Collapsed;
        PreviousButton.Visibility = isMediumOrWider ? Visibility.Visible : Visibility.Collapsed;
        NextButton.Visibility = isMediumOrWider ? Visibility.Visible : Visibility.Collapsed;
        FullScreenButton.Visibility = isCompactOrWider ? Visibility.Visible : Visibility.Collapsed;

        // Elapsed and total time remain readable even in the compact player.
        CurrentTimeText.Visibility = Visibility.Visible;
        DurationText.Visibility = Visibility.Visible;
        RewindButton.Visibility = isNarrowOrWider ? Visibility.Visible : Visibility.Collapsed;
        ForwardButton.Visibility = isNarrowOrWider ? Visibility.Visible : Visibility.Collapsed;
        CenterPlaybackControls.Spacing = (double)resources[isNarrowOrWider ? "KoukeiSpace8" : "KoukeiSpace4"];

        ControlBar.MinHeight = (double)resources[
            useCompactHeight
                ? "KoukeiVideoControlBarCompactMinHeight"
                : "KoukeiVideoControlBarMinHeight"];
        ControlBar.Padding = (Thickness)resources[useCompactHeight ? "KoukeiControlPadding" : "KoukeiCardPadding"];
        SeekRow.MinHeight = (double)resources[useCompactHeight ? "KoukeiSpace32" : "KoukeiControlTargetSize"];
        ControlsRow.MinHeight = (double)resources["KoukeiPrimaryPlaybackTargetSize"];

        var flyoutInset = 2 * (double)resources["KoukeiSpace32"];
        PlaylistFlyoutContent.Width = Math.Max(0, Math.Min(
            (double)resources["KoukeiVideoQueueWidth"], windowWidth - flyoutInset));
        PlaylistFlyoutContent.MaxHeight = Math.Max(0, Math.Min(
            (double)resources["KoukeiVideoQueueMaxHeight"], windowHeight - flyoutInset));

        VideoOptionsContent.Width = Math.Max(0, Math.Min(
            (double)resources["KoukeiVideoOptionsWidth"], windowWidth - flyoutInset));
        // Account for the presenter padding and gap, leaving the bottom fifth clear for subtitles.
        VideoOptionsContent.MaxHeight = Math.Max(0, Math.Min(
            (double)resources["KoukeiVideoOptionsMaxHeight"],
            windowHeight * .8 - (double)resources["KoukeiVideoTitleBarHeight"] - (double)resources["KoukeiSpace32"]));

        if (focusedControl?.Visibility == Visibility.Collapsed)
        {
            PlayerMoreButton.Focus(FocusState.Keyboard);
        }
    }
}
