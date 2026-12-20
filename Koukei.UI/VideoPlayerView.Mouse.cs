using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Koukei.UI.Helpers;
using Koukei.Video;
using Microsoft.UI.Input;
using Windows.System;

namespace Koukei.UI;

public sealed partial class VideoPlayerView
{
    private CancellationTokenSource? _singleClick;
    private NativeMpvMouseInput? _buttonDown;
    private (int X, int Y) _lastClick;
    private int _wheelRemainder;
    private VideoWheelAction _wheelMode;
    private bool _cursorHidden;

    [DllImport("user32.dll")] private static extern uint GetDoubleClickTime();
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);

    private void ConfigureInteraction()
    {
        _playerChromeTimer.Stop();
        _playerChromeTimer.Interval = PlayerChromeAutoHideDelay;
        if (!Interaction.Preview && _previewSession != null) ResetSeekPreviewSession();
        if (_isWindowActive && Interaction.HideDelayMs == 0) SetPlayerChromeVisible(true);
        SchedulePlayerChromeAutoHide();
        UpdatePlaybackCursor();
    }

    private void UpdatePlaybackCursor()
    {
        if (_isMiniMode || _isClosing || _isClosed) return;
        var hide = _isFullScreen && _isWindowActive && !_isPlayerChromeVisible &&
            !_positionMode && _subtitleDrag?.Track == null && !HasOpenPlayerFlyout && Interaction.HideCursor;
        if (_cursorHidden == hide) return;
        _cursorHidden = hide;
        if (hide) ProtectedCursor = null;
        else
        {
            const InputSystemCursorShape arrow = InputSystemCursorShape.Arrow;
            if (!_miniCursors.TryGetValue(arrow, out var cursor))
                _miniCursors[arrow] = cursor = InputSystemCursor.Create(arrow);
            ProtectedCursor = cursor;
        }
    }

    private void CancelVideoClick()
    {
        EndPlacement();
        _buttonDown = null;
        _isVideoMouseButtonDown = false;
        _singleClick?.Cancel();
        _singleClick = null;
    }

    private void SurfaceButtonDown(NativeMpvMouseInput input)
    {
        _checkedSubtitleHit = false;
        _buttonDown = input;
        _isVideoMouseButtonDown = true;
    }

    private void SurfaceButtonUp(NativeMpvMouseInput input)
    {
        _isVideoMouseButtonDown = false;
        var down = _buttonDown;
        _buttonDown = null;
        if (_subtitleDrag is { Released: false, Canceled: false } drag)
        {
            drag.Released = true;
            drag.Move(input.X, input.Y);
            return;
        }
        if (_positionMode || _checkedSubtitleHit) return;
        if (down == null || !NearClick(input, down.Value.X, down.Value.Y)) return;
        if (input.Kind == NativeMpvMouseInputKind.MiddleUp && down.Value.Kind == NativeMpvMouseInputKind.MiddleDown)
            _ = RunClickAsync(Interaction.MiddleClick);
        else if (input.Kind == NativeMpvMouseInputKind.LeftUp && down.Value.Kind == NativeMpvMouseInputKind.LeftDown)
            _ = SurfaceClickAsync(input);
    }

    private static bool NearClick(NativeMpvMouseInput input, int x, int y) =>
        Math.Abs(input.X - x) <= GetSystemMetrics(36) && Math.Abs(input.Y - y) <= GetSystemMetrics(37);

    private async Task SurfaceClickAsync(NativeMpvMouseInput input)
    {
        var options = Interaction;
        if (options.DoubleClick == VideoClickAction.None)
        {
            await RunClickAsync(options.Click);
            return;
        }
        if (_singleClick != null)
        {
            CancelVideoClick();
            if (NearClick(input, _lastClick.X, _lastClick.Y))
            {
                await RunClickAsync(options.DoubleClick);
                return;
            }
            _ = RunClickAsync(options.Click);
        }

        // Delay the single click until Windows' double-click interval elapses.
        var session = _player.SessionId;
        _lastClick = (input.X, input.Y);
        using var pending = _singleClick = new CancellationTokenSource();
        try
        {
            await Task.Delay((int)GetDoubleClickTime(), pending.Token);
            if (pending.IsCancellationRequested) return;
            _singleClick = null;
            if (!_isClosing && !_isClosed && _isAttached && !_isMiniMode && _isWindowActive &&
                session == _player.SessionId && !HasOpenPlayerFlyout)
                await RunClickAsync(options.Click);
        }
        catch (OperationCanceledException) when (pending.IsCancellationRequested) { }
        finally { if (ReferenceEquals(_singleClick, pending)) _singleClick = null; }
    }

    private Task RunClickAsync(VideoClickAction action) => action switch
    {
        VideoClickAction.PlayPause => TogglePauseAsync(),
        VideoClickAction.FullScreen => SetFullScreenAsync(!_isFullScreen),
        VideoClickAction.Mute => ToggleMuteAsync(),
        _ => Task.CompletedTask
    };

    private void SurfaceWheel(int delta, VirtualKeyModifiers modifiers)
    {
        var mode = modifiers switch
        {
            VirtualKeyModifiers.Control => Interaction.CtrlWheel,
            VirtualKeyModifiers.Shift => Interaction.ShiftWheel,
            VirtualKeyModifiers.None => Interaction.Wheel,
            _ => VideoWheelAction.None
        };
        if (mode != _wheelMode) _wheelRemainder = 0;
        _wheelMode = mode;
        _wheelRemainder += delta;
        var steps = _wheelRemainder / 120;
        _wheelRemainder %= 120;
        if (steps == 0) return;
        switch (mode)
        {
            case VideoWheelAction.Volume:
                ShowVolumeFlyoutFromWheelInput();
                var volume = (_pendingVideoVolume ?? _playbackState.Volume) + Interaction.VolumeStep * steps;
                _ = QueueVideoVolumeAsync(volume, commitImmediately: true);
                break;
            case VideoWheelAction.Seek when CanSeekCurrentMedia():
                var seconds = steps * GetAdaptiveSeekSeconds(_playbackState.Duration);
                _ = ExecutePlaybackCommandAsync(() => JumpAsync(seconds, relative: true));
                break;
            case VideoWheelAction.Zoom when _player is MpvVideoPlaybackService video:
                var session = _player.SessionId;
                _ = ExecutePlaybackCommandAsync(() => video.AdjustZoomAsync(session, steps));
                break;
        }
    }
}
