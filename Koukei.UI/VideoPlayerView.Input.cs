using Koukei.UI.Helpers;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace Koukei.UI;

public sealed partial class VideoPlayerView
{
    private const long MouseMoveIntervalMilliseconds = 16;
    private const int VkTab = 0x09;
    private const int VkEscape = 0x1B;
    private const int VkShift = 0x10;
    private const int VkControl = 0x11;
    private const int VkMenu = 0x12;
    private const int VkF = 0x46;
    private const int VkQ = 0x51;

    private bool _isVideoMouseButtonDown;
    private long _lastMouseMoveTicks;
    private int _lastMouseMoveX = int.MinValue;
    private int _lastMouseMoveY = int.MinValue;

    private void HookCompositionInput()
    {
        RootPanel.Loaded += PlayerWindow_RootPanelLoaded;
        RootPanel.PointerMoved += PlayerWindow_RootPanelPointerMoved;
        RootPanel.PointerExited += PlayerWindow_RootPanelPointerExited;
        RootPanel.PointerPressed += PlayerWindow_RootPanelPointerPressed;
        RootPanel.PointerReleased += PlayerWindow_RootPanelPointerReleased;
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
                    if (!_isClosed && _isWindowActive)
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
        NotifyPlayerInteraction();
        FocusPlayerSurface();
        ScheduleCompositionSizeUpdate();
    }

    private void PlayerWindow_RootPanelKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (_isMiniMode)
        {
            HandleMiniKeyDown(args);
            return;
        }

        NotifyPlayerInteraction();
        if (args.Key == Windows.System.VirtualKey.Escape && _isFullScreen)
        {
            _ = SetFullScreenAsync(false);
            args.Handled = true;
            return;
        }

        if (!_usesD3D11Composition)
        {
            return;
        }

        if (args.Key == Windows.System.VirtualKey.Tab)
        {
            return;
        }

        if (IsControlBarInputSource(args.OriginalSource))
        {
            return;
        }

        args.Handled = HandleVideoKeyDown((int)args.Key);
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
        SendMpvMouseMove(input.X, input.Y, force: _isVideoMouseButtonDown);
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

        _ = SendMpvKeyPressAsync("MOUSE_LEAVE");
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
            _isVideoMouseButtonDown = true;
            var input = CreateCompositionMouseInput(args, kind);
            _ = SendMpvMouseButtonAsync(input, GetMouseButtonKeyName(kind), isPressed: true);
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
        if (IsControlBarInputSource(args.OriginalSource))
        {
            return;
        }

        RootPanel.ReleasePointerCapture(args.Pointer);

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
            _isVideoMouseButtonDown = false;
            var input = CreateCompositionMouseInput(args, kind);
            _ = SendMpvMouseButtonAsync(input, GetMouseButtonKeyName(kind), isPressed: false);
        }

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

        var input = CreateCompositionMouseInput(args, NativeMpvMouseInputKind.VerticalWheel);
        ShowVolumeFlyoutFromWheelInput();
        _ = SendMpvMouseKeyPressAsync(input, input.WheelDelta > 0 ? "WHEEL_UP" : "WHEEL_DOWN");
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
        var x = Math.Max(0, (int)Math.Round(point.Position.X * GetVideoCompositionScaleX()));
        var y = Math.Max(0, (int)Math.Round(point.Position.Y * GetVideoCompositionScaleY()));

        return new NativeMpvMouseInput(kind, x, y, point.Properties.MouseWheelDelta);
    }

    private bool IsControlBarInputSource(object? source)
    {
        for (var current = source as DependencyObject; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (ReferenceEquals(current, ControlBar) ||
                ReferenceEquals(current, PlayerFeedback) ||
                ReferenceEquals(current, TitleBarChrome))
            {
                return true;
            }
        }

        return false;
    }

    private bool HasPlayerChromeKeyboardFocus()
    {
        return RootPanel.XamlRoot is not null &&
            IsControlBarInputSource(FocusManager.GetFocusedElement(RootPanel.XamlRoot));
    }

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

    private bool HandleVideoKeyDown(int virtualKey)
    {
        if (_isClosed)
        {
            return true;
        }

        NotifyPlayerInteraction();
        if (virtualKey == VkTab)
        {
            FocusPlayerControlFromNative(reverse: IsKeyDown(VkShift));
            return true;
        }

        var hasModifier = HasMpvModifierKeyDown();
        if (virtualKey == 0x4C && IsKeyDown(VkControl) && !IsKeyDown(VkMenu) && !IsKeyDown(VkShift))
        {
            _ = SetLoopAsync(null, null);
            return true;
        }
        if (!hasModifier && virtualKey is 0x25 or 0x27 && CanSeekCurrentMedia())
        {
            var step = GetAdaptiveSeekSeconds(_playbackState.Duration);
            _ = ExecutePlaybackCommandAsync(() => _player.SeekRelativeAsync(virtualKey == 0x25 ? -step : step));
            return true;
        }

        if (!hasModifier && virtualKey == VkQ)
        {
            _ = CloseWithAnimationAsync();
            return true;
        }

        if (!hasModifier && virtualKey == VkF)
        {
            _ = SetFullScreenAsync(!_isFullScreen);
            return true;
        }

        if (!hasModifier && virtualKey == VkEscape && _isFullScreen)
        {
            _ = SetFullScreenAsync(false);
            return true;
        }

        var keyName = GetMpvKeyName(virtualKey);
        if (keyName is null)
        {
            return false;
        }

        _ = SendMpvKeyPressAsync(ApplyMpvKeyModifiers(virtualKey, keyName));
        return true;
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
                SendMpvMouseMove(input.X, input.Y, force: _isVideoMouseButtonDown);
                break;
            case NativeMpvMouseInputKind.Leave:
                _ = SendMpvKeyPressAsync("MOUSE_LEAVE");
                break;
            case NativeMpvMouseInputKind.LeftDown:
                _isVideoMouseButtonDown = true;
                _ = SendMpvMouseButtonAsync(input, "MBTN_LEFT", isPressed: true);
                break;
            case NativeMpvMouseInputKind.LeftUp:
                _isVideoMouseButtonDown = false;
                _ = SendMpvMouseButtonAsync(input, "MBTN_LEFT", isPressed: false);
                break;
            case NativeMpvMouseInputKind.LeftDoubleClick:
                _ = SendMpvMouseKeyPressAsync(input, "MBTN_LEFT_DBL");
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
            case NativeMpvMouseInputKind.MiddleDown:
                _isVideoMouseButtonDown = true;
                _ = SendMpvMouseButtonAsync(input, "MBTN_MID", isPressed: true);
                break;
            case NativeMpvMouseInputKind.MiddleUp:
                _isVideoMouseButtonDown = false;
                _ = SendMpvMouseButtonAsync(input, "MBTN_MID", isPressed: false);
                break;
            case NativeMpvMouseInputKind.MiddleDoubleClick:
                _ = SendMpvMouseKeyPressAsync(input, "MBTN_MID_DBL");
                break;
            case NativeMpvMouseInputKind.VerticalWheel:
                ShowVolumeFlyoutFromWheelInput();
                _ = SendMpvMouseKeyPressAsync(input, input.WheelDelta > 0 ? "WHEEL_UP" : "WHEEL_DOWN");
                break;
            case NativeMpvMouseInputKind.HorizontalWheel:
                _ = SendMpvMouseKeyPressAsync(input, input.WheelDelta > 0 ? "WHEEL_RIGHT" : "WHEEL_LEFT");
                break;
        }
    }

    private async Task SendMpvKeyPressAsync(string keyName)
    {
        try
        {
            await _player.SendKeyPressAsync(keyName);
        }
        catch
        {
        }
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

    private static string? GetMpvKeyName(int virtualKey)
    {
        if (virtualKey is >= 0x30 and <= 0x39)
        {
            return ((char)virtualKey).ToString();
        }

        if (virtualKey is >= 0x41 and <= 0x5A)
        {
            return char.ToLowerInvariant((char)virtualKey).ToString();
        }

        if (virtualKey is >= 0x60 and <= 0x69)
        {
            return ((char)('0' + virtualKey - 0x60)).ToString();
        }

        return virtualKey switch
        {
            0x08 => "BS",
            0x09 => "TAB",
            0x0D => "ENTER",
            VkEscape => "ESC",
            VkShift or VkControl or VkMenu => null,
            0x20 => "SPACE",
            0x21 => "PGUP",
            0x22 => "PGDWN",
            0x23 => "END",
            0x24 => "HOME",
            0x25 => "LEFT",
            0x26 => "UP",
            0x27 => "RIGHT",
            0x28 => "DOWN",
            0x2D => "INS",
            0x2E => "DEL",
            0x6A => "*",
            0x6B => "+",
            0x6C => ",",
            0x6D => "-",
            0x6E => ".",
            0x6F => "/",
            0xBA => ";",
            0xBB => "+",
            0xBC => ",",
            0xBD => "-",
            0xBE => ".",
            0xBF => "/",
            0xC0 => "`",
            0xDB => "[",
            0xDC => "\\",
            0xDD => "]",
            0xDE => "'",
            _ => null
        };
    }

    private static string ApplyMpvKeyModifiers(int virtualKey, string keyName)
    {
        var modifiedKeyName = keyName;
        if (virtualKey != VkShift && IsKeyDown(VkShift))
        {
            modifiedKeyName = $"Shift+{modifiedKeyName}";
        }

        if (virtualKey != VkMenu && IsKeyDown(VkMenu))
        {
            modifiedKeyName = $"Alt+{modifiedKeyName}";
        }

        if (virtualKey != VkControl && IsKeyDown(VkControl))
        {
            modifiedKeyName = $"Ctrl+{modifiedKeyName}";
        }

        return modifiedKeyName;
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

    private static bool HasMpvModifierKeyDown()
    {
        return IsKeyDown(VkShift) || IsKeyDown(VkControl) || IsKeyDown(VkMenu);
    }

    private static bool IsKeyDown(int virtualKey)
    {
        return (GetKeyState(virtualKey) & 0x8000) != 0;
    }

    [DllImport("user32.dll")]
    private static extern short GetKeyState(int virtualKey);
}
