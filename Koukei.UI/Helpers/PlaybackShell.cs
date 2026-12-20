using System;
using System.IO;
using System.Runtime.InteropServices;

namespace Koukei.UI.Helpers;

// One HWND owns the notification icon and the taskbar preview, even with the mini player open.
internal sealed class PlaybackShell : IDisposable
{
    private const uint Callback = 0x8000 + 493;
    private readonly uint _explorerReady = RegisterWindowMessageW("TaskbarCreated");
    private readonly uint _previewReady = RegisterWindowMessageW("TaskbarButtonCreated");
    private readonly MessageProc _proc;
    private readonly Func<string, string> _text;
    private readonly Action<int> _dispatch;
    private readonly nint _window;
    private readonly nint[] _icons = new nint[4];
    private IconData _icon;
    private bool _inTray;
    private bool _buttons;
    internal bool ButtonsRegistered => _buttons;
    private ITaskbar? _taskbar;
    private (bool Previous, bool Enabled, bool Playing, bool Next) _state;
    internal bool Hidden { get; private set; }
    public bool MinimizeToTray { get; set; }

    internal PlaybackShell(nint window, Func<string,string> text, Action<int> dispatch)
    {
        _window = window;
        _text = text;
        _dispatch = dispatch;
        _proc = HandleMessage;
        _icon = new IconData { Size = (uint)Marshal.SizeOf<IconData>(), Window = window, Id = 1, Flags = 7,
            Callback = Callback, Tip = "Koukei" };
        SetWindowSubclass(window, _proc, 73, 0);
    }

    public bool HideIfAvailable()
    {
        if (!MinimizeToTray || !IsIconic(_window)) return false;
        if (_inTray) return true;
        if (_icon.Icon == 0)
            _icon.Icon = LoadImageW(0, Path.Combine(AppContext.BaseDirectory, "Assets", "Koukei.ico"), 1, 0, 0, 0x50);
        Hidden = _inTray = _icon.Icon != 0 && Shell_NotifyIconW(0, ref _icon);
        return Hidden;
    }

    public void RemoveIcon()
    {
        if (_inTray) Shell_NotifyIconW(2, ref _icon);
        Hidden = _inTray = false;
    }

    public void Update(bool previous, bool enabled, bool playing, bool next)
    {
        var state = (previous, enabled, playing, next);
        if (_state == state) return;
        _state = state;
        RefreshButtons();
    }

    private nint HandleMessage(nint hwnd, uint msg, nuint wp, nint lp, nuint id, nuint data)
    {
        try
        {
            if (msg == Callback)
            {
                if (lp == 0x202) _dispatch(1);
                else if (lp == 0x205) ShowMenu(SelectMenuItem);
                return 0;
            }
            if (msg == 0x111 && (wp >> 16) == 0x1800 && (wp & 0xffff) is >= 2 and <= 4)
            {
                _dispatch((int)(wp & 0xffff));
                return 0;
            }
            if (msg == 5 && wp == 1 && MinimizeToTray) _dispatch(6);
            if (msg == 5 && wp != 1 && _inTray) RemoveIcon();
            if (msg == _explorerReady && _inTray)
            {
                _inTray = false;
                if (!HideIfAvailable()) _dispatch(1);
            }
            if (msg == _previewReady)
            {
                _buttons = false;
                _taskbar ??= (ITaskbar)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("56FDF344-FD6D-11D0-958A-006097C9A090"))!)!;
                _taskbar.HrInit();
                RefreshButtons();
            }
        }
        catch (Exception error) { App.WriteStartupDiagnostic("Windows shell command failed.", error); }
        return DefSubclassProc(hwnd, msg, wp, lp);
    }

    private int SelectMenuItem(nint menu)
    {
        GetCursorPos(out var p);
        SetForegroundWindow(_window);
        return TrackPopupMenuEx(menu, 258, p.X, p.Y, _window, 0);
    }

    internal void ShowMenu(Func<nint, int> select)
    {
        var menu = CreatePopupMenu();
        if (menu == 0) return;
        try
        {
            AppendMenuW(menu, 0, 1, _text("RestoreWindow"));
            AppendMenuW(menu, _state.Previous ? 0u : 3u, 2, _text("PrevItem"));
            AppendMenuW(menu, _state.Enabled ? 0u : 3u, 3, _text(_state.Playing ? "ShellPause" : "ShellPlay"));
            AppendMenuW(menu, _state.Next ? 0u : 3u, 4, _text("NextItem"));
            AppendMenuW(menu, 0x800, 0, "");
            AppendMenuW(menu, 0, 5, _text("Quit"));
            var command = select(menu);
            if (command > 0) _dispatch(command);
        }
        finally { DestroyMenu(menu); }
    }

    private void RefreshButtons()
    {
        if (_taskbar == null) return;
        try
        {
            Button Make(uint id, string tip, int glyph, bool enabled)
            {
                if (_icons[glyph] == 0) _icons[glyph] = MakeIcon(glyph);
                return new() { Mask = 14, Id = id, Tip = _text(tip), Icon = _icons[glyph], Flags = enabled ? 0u : 1u };
            }
            Button[] items = [
                Make(2, "PrevItem", 0, _state.Previous),
                Make(3, _state.Playing ? "ShellPause" : "ShellPlay", _state.Playing ? 2 : 1, _state.Enabled),
                Make(4, "NextItem", 3, _state.Next)];
            if (_buttons) _taskbar.ThumbBarUpdateButtons(_window, 3, items);
            else _taskbar.ThumbBarAddButtons(_window, 3, items);
            _buttons = true;
        }
        catch (COMException) { _buttons = false; } // Explorer may be rebuilding the taskbar.
    }

    private static nint MakeIcon(int glyph)
    {
        // A dark keyline keeps the same button legible on both taskbar themes.
        bool Inside(int x, int y)
        {
            if (glyph == 0) x = 31 - x;
            if (y < 5 || y > 26) return false;
            if (glyph == 2) return x is >= 7 and <= 13 or >= 18 and <= 24;
            if (glyph != 1 && x is >= 23 and <= 26) return true;
            var start = glyph == 1 ? 8 : 5;
            return x >= start && (x-start)*10 + Math.Abs(2*y-31)*9 <= 186;
        }
        var pixels = new uint[1024];
        var mask = new byte[128];
        for (int y = 0; y < 32; y++)
        for (int x = 0; x < 32; x++)
        {
            if (Inside(x,y)) pixels[y*32+x] = 0xffffffff;
            else if (Inside(x-1,y) || Inside(x+1,y) || Inside(x,y-1) || Inside(x,y+1)) pixels[y*32+x] = 0xff323238;
            else mask[y*4+x/8] |= (byte)(128 >> (x%8));
        }
        return CreateIcon(0, 32, 32, 1, 32, mask, pixels);
    }

    public void Dispose()
    {
        RemoveWindowSubclass(_window, _proc, 73);
        RemoveIcon();
        if (_icon.Icon != 0) DestroyIcon(_icon.Icon);
        foreach (var icon in _icons) if (icon != 0) DestroyIcon(icon);
        if (_taskbar != null) Marshal.ReleaseComObject(_taskbar);
        _taskbar = null;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct IconData
    {
        public uint Size;
        public nint Window;
        public uint Id, Flags, Callback;
        public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string? Info;
        public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string? Title;
        public uint InfoFlags;
        public Guid Guid;
        public nint Balloon;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Button
    {
        public uint Mask, Id, Bitmap;
        public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Tip;
        public uint Flags;
    }
    [ComImport, Guid("EA1AFB91-9E28-4B86-90E9-9E9F8A5EEFAF"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbar
    {
        void HrInit();
        void AddTab(nint window);
        void DeleteTab(nint window);
        void ActivateTab(nint window);
        void SetActiveAlt(nint window);
        void MarkFullscreenWindow(nint window, bool fullscreen);
        void SetProgressValue(nint window, ulong completed, ulong total);
        void SetProgressState(nint window, uint state);
        void RegisterTab(nint tab, nint parent);
        void UnregisterTab(nint tab);
        void SetTabOrder(nint tab, nint before);
        void SetTabActive(nint tab, nint parent, uint reserved);
        void ThumbBarAddButtons(nint window, uint count, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex=1)] Button[] buttons);
        void ThumbBarUpdateButtons(nint window, uint count, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex=1)] Button[] buttons);
    }
    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    private delegate nint MessageProc(nint window, uint msg, nuint wp, nint lp, nuint id, nuint data);
    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(nint h, MessageProc proc, nuint id, nuint data);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(nint h, MessageProc proc, nuint id);
    [DllImport("comctl32.dll")] private static extern nint DefSubclassProc(nint h, uint msg, nuint wp, nint lp);
    [DllImport("shell32.dll", ExactSpelling=true)] private static extern bool Shell_NotifyIconW(uint command, ref IconData icon);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint h);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point p);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint h);
    [DllImport("user32.dll")] private static extern nint CreatePopupMenu();
    [DllImport("user32.dll")] private static extern bool DestroyMenu(nint menu);
    [DllImport("user32.dll")] private static extern int TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint h, nint reserved);
    [DllImport("user32.dll", CharSet=CharSet.Unicode, ExactSpelling=true)] private static extern bool AppendMenuW(nint menu, uint flags, nuint id, string text);
    [DllImport("user32.dll", CharSet=CharSet.Unicode, ExactSpelling=true)] private static extern uint RegisterWindowMessageW(string message);
    [DllImport("user32.dll", CharSet=CharSet.Unicode, ExactSpelling=true)] private static extern nint LoadImageW(nint h, string path, uint type, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern nint CreateIcon(nint h, int width, int height, byte planes, byte bits, byte[] mask, uint[] color);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(nint icon);
}
