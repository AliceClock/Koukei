using Koukei.UI.Helpers;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;

namespace Koukei.UI;

public sealed partial class VideoPlayerView
{
    private const long MouseMoveIntervalMilliseconds = 16;
    private bool _isVideoMouseButtonDown;
    private long _lastMouseMoveTicks;
    private int _lastMouseMoveX = int.MinValue;
    private int _lastMouseMoveY = int.MinValue;

    private void HookCompositionInput()
    {
        RootPanel.Loaded += PlayerWindow_RootPanelLoaded;
        RootPanel.Unloaded += (_, _) => StopDisplayUpdates();
        RootPanel.PointerMoved += PlayerWindow_RootPanelPointerMoved;
        RootPanel.PointerExited += PlayerWindow_RootPanelPointerExited;
        RootPanel.PointerPressed += PlayerWindow_RootPanelPointerPressed;
        RootPanel.PointerReleased += PlayerWindow_RootPanelPointerReleased;
        RootPanel.PointerCaptureLost += (_, args) =>
        {
            if (_buttonDown != null && ReferenceEquals(args.OriginalSource, RootPanel)) CancelVideoClick();
        };
        RootPanel.PointerCanceled += (_, _) => { if (_buttonDown != null) CancelVideoClick(); };
        RootPanel.PointerWheelChanged += PlayerWindow_RootPanelPointerWheelChanged;
        RootPanel.RightTapped += PlayerWindow_RootPanelRightTapped;
        VideoPanel.SizeChanged += PlayerWindow_VideoPanelSizeChanged;
        VideoPanel.CompositionScaleChanged += PlayerWindow_VideoPanelCompositionScaleChanged;
    }

    private void FocusPlayerSurface()
    {
        // The tile must not take focus from the page the user is on.
        if (_isMiniMode)
        {
            return;
        }

        if (_usesD3D11Composition)
        {
            if (!RootPanel.Focus(FocusState.Programmatic))
            {
                _ = DispatcherQueue.TryEnqueue(() =>
                {
                    if (!_isClosed && !_isClosing && _isWindowActive && !_isMiniMode && !HasActivePlayerInteraction)
                    {
                        _ = RootPanel.Focus(FocusState.Programmatic);
                    }
                });
            }

            return;
        }

        if (_videoHwnd != IntPtr.Zero)
        {
            NativeMpvHostWindow.Focus(_videoHwnd);
        }
    }

    private void PlayerWindow_RootPanelLoaded(object sender, RoutedEventArgs args)
    {
        ScheduleDisplayUpdate();
        NotifyPlayerInteraction();
        FocusPlayerSurface();
        ScheduleCompositionSizeUpdate();
    }

    private void PlayerWindow_RootPanelPointerMoved(object sender, PointerRoutedEventArgs args)
    {
        if (!_usesD3D11Composition || _isMiniMode)
        {
            return;
        }

        NotifyPlayerInteraction();
        if (IsControlBarInputSource(args.OriginalSource))
        {
            return;
        }

        var input = CreateCompositionMouseInput(args, NativeMpvMouseInputKind.Move);
        MoveVideoPointer(input);
        args.Handled = true;
    }

    private void PlayerWindow_RootPanelPointerExited(object sender, PointerRoutedEventArgs args)
    {
        if (!_usesD3D11Composition || _isMiniMode)
        {
            return;
        }

        SchedulePlayerChromeAutoHide();
        if (IsControlBarInputSource(args.OriginalSource))
        {
            return;
        }

        _ = SendMpvMouseLeaveAsync();
        args.Handled = true;
    }

    private void PlayerWindow_RootPanelPointerPressed(object sender, PointerRoutedEventArgs args)
    {
        if (!_usesD3D11Composition || _isMiniMode)
        {
            return;
        }

        NotifyPlayerInteraction();
        if (IsControlBarInputSource(args.OriginalSource))
        {
            return;
        }

        FocusPlayerSurface();
        RootPanel.CapturePointer(args.Pointer);

        var point = args.GetCurrentPoint(VideoPanel);
        var kind = point.Properties.PointerUpdateKind switch
        {
            PointerUpdateKind.LeftButtonPressed => NativeMpvMouseInputKind.LeftDown,
            PointerUpdateKind.RightButtonPressed => NativeMpvMouseInputKind.RightDown,
            PointerUpdateKind.MiddleButtonPressed => NativeMpvMouseInputKind.MiddleDown,
            _ => NativeMpvMouseInputKind.Move
        };

        if (kind is NativeMpvMouseInputKind.LeftDown or NativeMpvMouseInputKind.RightDown or NativeMpvMouseInputKind.MiddleDown)
        {
            var input = CreateCompositionMouseInput(args, kind);
            if (kind == NativeMpvMouseInputKind.RightDown || args.Pointer.PointerDeviceType != PointerDeviceType.Mouse)
                _ = SendMpvMouseButtonAsync(input, GetMouseButtonKeyName(kind), isPressed: true);
            else SurfaceButtonDown(input);
        }

        args.Handled = true;
    }

    private void PlayerWindow_RootPanelPointerReleased(object sender, PointerRoutedEventArgs args)
    {
        if (!_usesD3D11Composition || _isMiniMode)
        {
            return;
        }

        NotifyPlayerInteraction();
        if (_buttonDown == null && IsControlBarInputSource(args.OriginalSource))
        {
            return;
        }

        var point = args.GetCurrentPoint(VideoPanel);
        var kind = point.Properties.PointerUpdateKind switch
        {
            PointerUpdateKind.LeftButtonReleased => NativeMpvMouseInputKind.LeftUp,
            PointerUpdateKind.RightButtonReleased => NativeMpvMouseInputKind.RightUp,
            PointerUpdateKind.MiddleButtonReleased => NativeMpvMouseInputKind.MiddleUp,
            _ => NativeMpvMouseInputKind.Move
        };

        if (kind is NativeMpvMouseInputKind.LeftUp or NativeMpvMouseInputKind.RightUp or NativeMpvMouseInputKind.MiddleUp)
        {
            var input = CreateCompositionMouseInput(args, kind);
            if (kind == NativeMpvMouseInputKind.RightUp || args.Pointer.PointerDeviceType != PointerDeviceType.Mouse)
                _ = SendMpvMouseButtonAsync(input, GetMouseButtonKeyName(kind), isPressed: false);
            else SurfaceButtonUp(input);
        }
        RootPanel.ReleasePointerCapture(args.Pointer);

        args.Handled = true;
    }

    private void PlayerWindow_RootPanelPointerWheelChanged(object sender, PointerRoutedEventArgs args)
    {
        if (!_usesD3D11Composition || _isMiniMode)
        {
            return;
        }

        NotifyPlayerInteraction();
        if (IsControlBarInputSource(args.OriginalSource))
        {
            return;
        }

        var point = args.GetCurrentPoint(VideoPanel);
        if (point.Properties.IsHorizontalMouseWheel) return;
        SurfaceWheel(point.Properties.MouseWheelDelta, args.KeyModifiers);
        args.Handled = true;
    }

    private void PlayerWindow_RootPanelRightTapped(object sender, RightTappedRoutedEventArgs args)
    {
        if (!_usesD3D11Composition || _isMiniMode)
        {
            return;
        }

        NotifyPlayerInteraction();
        if (IsControlBarInputSource(args.OriginalSource))
        {
            return;
        }

        PlayerMoreFlyout.ShowAt(OverlayRoot, args.GetPosition(OverlayRoot));
        args.Handled = true;
    }

    private NativeMpvMouseInput CreateCompositionMouseInput(
        PointerRoutedEventArgs args,
        NativeMpvMouseInputKind kind)
    {
        var point = args.GetCurrentPoint(VideoPanel);
        var x = (int)Math.Round(point.Position.X * GetVideoCompositionScaleX());
        var y = (int)Math.Round(point.Position.Y * GetVideoCompositionScaleY());
        if (_buttonDown == null) { x = Math.Max(0, x); y = Math.Max(0, y); }

        return new NativeMpvMouseInput(kind, x, y, point.Properties.MouseWheelDelta);
    }

    private bool IsControlBarInputSource(object? source)
    {
        for (var current = source as DependencyObject; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (ReferenceEquals(current, FinishPlacement) || ReferenceEquals(current, ControlBar) ||
                ReferenceEquals(current, PlayerFeedback) ||
                ReferenceEquals(current, TitleBarChrome))
            {
                return true;
            }
        }

        return false;
    }

    private UIElement? GetFocusedChromeElement()
    {
        if (RootPanel.XamlRoot is not { } root ||
            FocusManager.GetFocusedElement(root) is not UIElement focused) return null;
        return IsControlBarInputSource(focused) ? focused : null;
    }

    private bool HasPlayerChromeKeyboardFocus() =>
        GetFocusedChromeElement() is { FocusState: FocusState.Keyboard or FocusState.Programmatic };

    private static string GetMouseButtonKeyName(NativeMpvMouseInputKind kind)
    {
        return kind switch
        {
            NativeMpvMouseInputKind.LeftDown or NativeMpvMouseInputKind.LeftUp => "MBTN_LEFT",
            NativeMpvMouseInputKind.RightDown or NativeMpvMouseInputKind.RightUp => "MBTN_RIGHT",
            NativeMpvMouseInputKind.MiddleDown or NativeMpvMouseInputKind.MiddleUp => "MBTN_MID",
            _ => "MBTN_LEFT"
        };
    }

    private void FocusPlayerControlFromNative(bool reverse)
    {
        _ = DispatcherQueue.TryEnqueue(() =>
        {
            if (_isClosed || _isClosing)
            {
                return;
            }

            SetPlayerChromeVisible(true);
            // Shift+Tab from the video lands on the last visible control-bar command.
            var focusTarget = reverse
                ? new Control[] { FullScreenButton, PlayerMoreButton, PlayPauseButton }.First(control => control.Visibility == Visibility.Visible)
                : PlayPauseButton;
            focusTarget.Focus(FocusState.Keyboard);
        });
    }

    private void HandleVideoMouseInput(NativeMpvMouseInput input)
    {
        if (_isClosed)
        {
            return;
        }

        NotifyPlayerInteraction();
        switch (input.Kind)
        {
            case NativeMpvMouseInputKind.Move:
                MoveVideoPointer(input);
                break;
            case NativeMpvMouseInputKind.Leave:
                _ = SendMpvMouseLeaveAsync();
                break;
            case NativeMpvMouseInputKind.LeftDown:
            case NativeMpvMouseInputKind.MiddleDown:
                SurfaceButtonDown(input);
                break;
            case NativeMpvMouseInputKind.LeftUp:
            case NativeMpvMouseInputKind.MiddleUp:
                SurfaceButtonUp(input);
                break;
            case NativeMpvMouseInputKind.LeftDoubleClick:
                SurfaceButtonDown(input with { Kind = NativeMpvMouseInputKind.LeftDown });
                break;
            case NativeMpvMouseInputKind.RightDown:
                _isVideoMouseButtonDown = true;
                _ = SendMpvMouseButtonAsync(input, "MBTN_RIGHT", isPressed: true);
                break;
            case NativeMpvMouseInputKind.RightUp:
                _isVideoMouseButtonDown = false;
                _ = SendMpvMouseButtonAsync(input, "MBTN_RIGHT", isPressed: false);
                break;
            case NativeMpvMouseInputKind.RightDoubleClick:
                _ = SendMpvMouseKeyPressAsync(input, "MBTN_RIGHT_DBL");
                break;
            case NativeMpvMouseInputKind.MiddleDoubleClick:
                SurfaceButtonDown(input with { Kind = NativeMpvMouseInputKind.MiddleDown });
                break;
            case NativeMpvMouseInputKind.VerticalWheel:
                var modifiers = Windows.System.VirtualKeyModifiers.None;
                if (InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down))
                    modifiers |= Windows.System.VirtualKeyModifiers.Control;
                if (InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down))
                    modifiers |= Windows.System.VirtualKeyModifiers.Shift;
                SurfaceWheel(input.WheelDelta, modifiers);
                break;
            case NativeMpvMouseInputKind.HorizontalWheel:
                _ = SendMpvMouseKeyPressAsync(input, input.WheelDelta > 0 ? "WHEEL_RIGHT" : "WHEEL_LEFT");
                break;
        }
    }

    private async Task SendMpvMouseLeaveAsync()
    {
        try
        {
            await _player.SendKeyPressAsync("MOUSE_LEAVE");
        }
        catch
        {
        }
    }

    private void MoveVideoPointer(NativeMpvMouseInput input)
    {
        if (MoveSubtitlePointer(input)) return;
        SendMpvMouseMove(input.X, input.Y, force: _isVideoMouseButtonDown);
    }

    private void SendMpvMouseMove(int x, int y, bool force)
    {
        var now = Environment.TickCount64;
        if (!force &&
            _lastMouseMoveX == x &&
            _lastMouseMoveY == y)
        {
            return;
        }

        if (!force &&
            now - _lastMouseMoveTicks < MouseMoveIntervalMilliseconds)
        {
            return;
        }

        _lastMouseMoveX = x;
        _lastMouseMoveY = y;
        _lastMouseMoveTicks = now;
        _ = SendMpvMouseMoveAsync(x, y);
    }

    private async Task SendMpvMouseMoveAsync(int x, int y)
    {
        try
        {
            await _player.SendMouseMoveAsync(x, y);
        }
        catch
        {
        }
    }

    private async Task SendMpvMouseButtonAsync(NativeMpvMouseInput input, string keyName, bool isPressed)
    {
        try
        {
            await _player.SendMouseButtonAsync(input.X, input.Y, keyName, isPressed);
        }
        catch
        {
        }
    }

    private async Task SendMpvMouseKeyPressAsync(NativeMpvMouseInput input, string keyName)
    {
        try
        {
            await _player.SendMouseKeyPressAsync(input.X, input.Y, keyName);
        }
        catch
        {
        }
    }

    private static bool IsWithin(DependencyObject element, DependencyObject ancestor)
    {
        for (var current = element; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (ReferenceEquals(current, ancestor))
            {
                return true;
            }
        }

        return false;
    }
}
