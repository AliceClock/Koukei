using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Koukei.Audio;
using Koukei.UI.Services;
using Microsoft.UI.Dispatching;
using Microsoft.Windows.ApplicationModel.Resources;
using Windows.UI.ViewManagement;

namespace Koukei.UI.Helpers;

internal enum DesktopLyricCommand { Lock = 1, Topmost, Reset, Close }

// A standalone tool HWND stays visible while the player is minimized. It never
// takes keyboard focus and has no taskbar button, owner or playback session.
internal sealed partial class DesktopLyricWindow : IDisposable
{
    private const int ExStyle = -20, Transparent = 0x20;
    private const int Popup = unchecked((int)0x80000000);
    private const int ToolWindow = 0x80, Layered = 0x80000, NoActivate = 0x8000000;
    private const uint NoSize = 1, NoMove = 2, NoZOrder = 4, NoFocus = 0x10;
    private readonly nint _main;
    private readonly DispatcherQueue _dispatcher;
    private readonly DesktopLyricPlacement _placement;
    private readonly Action<Exception> _failed;
    private readonly Action<DesktopLyricCommand> _command;
    private readonly SubclassProc _messages;
    private readonly UISettings _settings = new();
    private readonly AccessibilitySettings _accessibility = new();
    private DesktopLyricSurface? _surface;
    private DesktopLyricsOptions? _style;
    private string _primary = "", _secondary = "";
    private LyricProgress _progress;
    private bool _dragging, _relayoutPending;
    private float _scale;
    private Point _anchor;
    private LyricBounds _dragOrigin;
    internal nint Handle { get; private set; }
    internal bool Visible { get; private set; }
    internal LyricBounds Bounds { get; private set; }

    internal DesktopLyricWindow(nint main, DispatcherQueue dispatcher, DesktopLyricPlacement placement,
        Action<Exception> failed, Action<DesktopLyricCommand> command)
    {
        _main = main;
        _dispatcher = dispatcher;
        _placement = placement;
        _failed = failed;
        _command = command;
        _messages = WindowMessage;
        Handle = CreateWindowExW(ToolWindow | Layered | NoActivate, "STATIC", "Koukei",
            Popup, 0, 0, 1, 1, 0, 0, 0, 0);
        if (Handle == 0) throw new Win32Exception();
        if (!SetWindowSubclass(Handle, _messages, 1, 0))
        {
            var error = new Win32Exception();
            DestroyWindow(Handle);
            throw error;
        }
    }

    internal void Show(DesktopLyricsOptions style, DesktopLyricFrame frame)
    {
        var layout = !Visible || style != _style;
        var progress = frame.Progress;
        if (progress.End > 0)
        {
            if (_accessibility.HighContrast) progress = default;
            else if (!MotionHelper.AnimationsEnabled) progress = progress with { Fraction = 1 };
        }
        if (!layout && _primary == frame.Primary && _secondary == frame.Secondary && _progress == progress) return;
        if (_primary != frame.Primary || _secondary != frame.Secondary)
            SetWindowTextW(Handle, frame.Secondary.Length == 0 ? frame.Primary : frame.Primary + "\n" + frame.Secondary);
        _primary = frame.Primary;
        _secondary = frame.Secondary;
        _progress = progress;
        if (!layout)
        {
            Paint();
            return;
        }
        if (_style?.Locked != style.Locked)
        {
            if (_dragging) EndDrag(false);
            var flags = GetWindowLongW(Handle, ExStyle);
            SetWindowLongW(Handle, ExStyle, style.Locked ? flags | Transparent : flags & ~Transparent);
        }
        _style = style;
        Reposition();
        if (!SetWindowPos(Handle, style.Topmost ? -1 : -2, 0, 0, 0, 0, NoSize | NoMove | NoFocus))
            throw new Win32Exception();
        if (!Visible) ShowWindow(Handle, 4); // SW_SHOWNOACTIVATE
        Visible = true;
    }

    internal void Hide()
    {
        if (!Visible) return;
        Visible = false;
        if (_dragging) EndDrag(false);
        ShowWindow(Handle, 0);
    }

    internal void Reposition()
    {
        if (_style == null || Handle == 0 || _dragging) return;
        var screen = DesktopLyricDisplays.ForWindow(_main, _placement);
        var textScale = _settings.TextScaleFactor;
        _scale = (float)(screen.Dpi / 96d * textScale);
        Bounds = _placement.Resolve(screen, _style.Width, (int)Math.Ceiling(DesktopLyricRenderer.HeightDip(_style) * textScale));
        if (_surface == null || _surface.Width != Bounds.Width || _surface.Height != Bounds.Height)
        {
            var next = new DesktopLyricSurface(Bounds.Width, Bounds.Height);
            _surface?.Dispose();
            _surface = next;
        }
        Paint();
    }

    private void Paint()
    {
        var surface = _surface!;
        DesktopLyricRenderer.Draw(surface.Pixels, surface.Width, surface.Height, _scale, _style!,
            _primary, _secondary, _progress, _accessibility.HighContrast);
        surface.Present(Handle, Bounds);
    }

    private void EndDrag(bool save)
    {
        _dragging = false;
        if (GetCapture() == Handle) ReleaseCapture();
        if (save && _dragOrigin != Bounds)
            _placement.Remember(DesktopLyricDisplays.ForWindow(Handle), Bounds);
        if (Visible) Reposition();
    }

    private void ScheduleReposition()
    {
        if (_relayoutPending) return;
        _relayoutPending = _dispatcher.TryEnqueue(() =>
        {
            _relayoutPending = false;
            if (!Visible) return;
            try { Reposition(); }
            catch (Exception ex) { _failed(ex); }
        });
    }

    private nint WindowMessage(nint hwnd, uint msg, nuint wParam, nint lParam, nuint id, nuint data)
    {
        try
        {
            switch (msg)
            {
                case 0x0021: return 3; // WM_MOUSEACTIVATE, MA_NOACTIVATE
                case 0x0084: return _style?.Locked == true ? -1 : 1; // WM_NCHITTEST
                case 0x0020 when _style?.Locked == false:
                    SetCursor(LoadCursorW(0, 32646)); // IDC_SIZEALL
                    return 1;
                case 0x0201 when _style?.Locked == false: // WM_LBUTTONDOWN
                    _anchor = ClientPoint(lParam);
                    _dragOrigin = Bounds;
                    SetCapture(hwnd);
                    _dragging = GetCapture() == hwnd;
                    return 0;
                case 0x0200 when _dragging:
                    var cursor = ClientPoint(lParam);
                    Bounds = Bounds with { X = Bounds.X + cursor.X - _anchor.X, Y = Bounds.Y + cursor.Y - _anchor.Y };
                    SetWindowPos(hwnd, 0, Bounds.X, Bounds.Y, 0, 0, NoFocus | NoZOrder | NoSize);
                    return 0;
                case 0x0202 when _dragging:
                    EndDrag(true);
                    return 0;
                case 0x0215 when _dragging: // WM_CAPTURECHANGED
                    EndDrag(false);
                    return 0;
                case 0x0205 when _style?.Locked == false:
                    ContextMenu();
                    return 0;
                case 0x0010: // WM_CLOSE
                    _dispatcher.TryEnqueue(() => _command(DesktopLyricCommand.Close));
                    return 0;
                case 0x007E: // WM_DISPLAYCHANGE
                case 0x02E0: // WM_DPICHANGED
                case 0x001A: // WM_SETTINGCHANGE
                case 0x031A: // WM_THEMECHANGED
                    ScheduleReposition();
                    break;
            }
        }
        catch (Exception ex)
        {
            // Never unwind a managed exception through a native window procedure.
            _dispatcher.TryEnqueue(() => { if (Handle != 0) _failed(ex); });
            return 0;
        }
        return DefSubclassProc(hwnd, msg, wParam, lParam);
    }

    private static Point ClientPoint(nint coordinates) => new((short)coordinates, (short)(coordinates >> 16));

    private void ContextMenu()
    {
        if (!GetCursorPos(out var cursor)) return;
        var menu = CreatePopupMenu();
        if (menu == 0) return;
        try
        {
            var resources = new ResourceLoader();
            void Add(DesktopLyricCommand action, string key, bool selected = false) =>
                AppendMenuW(menu, selected ? 8u : 0, (nuint)action, resources.GetString(key));
            Add(DesktopLyricCommand.Lock, "AudioPage_LockDesktopLyrics");
            Add(DesktopLyricCommand.Topmost, "OptDesktopLyricsTopmost/Header", _style!.Topmost);
            Add(DesktopLyricCommand.Reset, "AudioPage_ResetDesktopLyricsPosition");
            Add(DesktopLyricCommand.Close, "AudioPage_InfoClose");
            var action = TrackPopupMenuEx(menu, 0x0102, cursor.X, cursor.Y, Handle, 0);
            if (action != 0 && Handle != 0) _dispatcher.TryEnqueue(() => _command((DesktopLyricCommand)action));
        }
        finally { DestroyMenu(menu); }
    }

    public void Dispose()
    {
        if (Handle == 0) return;
        Hide();
        RemoveWindowSubclass(Handle, _messages, 1);
        DestroyWindow(Handle);
        Handle = 0;
        _surface?.Dispose();
        DesktopLyricRenderer.Shutdown();
    }

    [StructLayout(LayoutKind.Sequential)] private readonly record struct Point(int X, int Y);
    private delegate nint SubclassProc(nint hwnd, uint msg, nuint wParam, nint lParam, nuint id, nuint data);
    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(nint hwnd, SubclassProc proc, nuint id, nuint data);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(nint hwnd, SubclassProc proc, nuint id);
    [DllImport("comctl32.dll")] private static extern nint DefSubclassProc(nint hwnd, uint msg, nuint wParam, nint lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern nint CreateWindowExW(int exStyle, string name, string title, int style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint hwnd, int command);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(
        nint hwnd, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern bool SetWindowTextW(nint hwnd, string text);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern int GetWindowLongW(nint hwnd, int index);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern int SetWindowLongW(nint hwnd, int index, int value);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern nint SetCapture(nint hwnd);
    [DllImport("user32.dll")] private static extern nint GetCapture();
    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern nint LoadCursorW(nint instance, nint id);
    [DllImport("user32.dll")] private static extern nint SetCursor(nint cursor);
    [DllImport("user32.dll")] private static extern nint CreatePopupMenu();
    [DllImport("user32.dll")] private static extern bool DestroyMenu(nint menu);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool AppendMenuW(nint menu, uint flags, nuint id, string label);
    [DllImport("user32.dll")] private static extern int TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint hwnd, nint rect);
}
