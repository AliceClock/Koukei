using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Koukei.UI.Services;

namespace Koukei.UI.Helpers;

internal static class DesktopLyricDisplays
{
    // Physical device interfaces survive Windows renumbering DISPLAY1, DISPLAY2, ...
    internal static LyricMonitor ForWindow(nint window, DesktopLyricPlacement? placement = null)
    {
        var nearest = MonitorFromWindow(window, 2);
        var displays = new List<LyricMonitor>();
        var fallback = default(LyricMonitor);
        EnumDisplayMonitors(0, 0, (monitor, _, _, _) =>
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfoW(monitor, ref info) || info.WorkRight <= info.WorkLeft || info.WorkBottom <= info.WorkTop)
                return true;
            var device = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
            var id = EnumDisplayDevicesW(info.Name, 0, ref device, 1) && !string.IsNullOrEmpty(device.Interface)
                ? device.Interface : info.Name;
            var dpi = GetDpiForMonitor(monitor, 0, out var x, out _) == 0 && x > 0 ? x : 96;
            var screen = new LyricMonitor(id, info.WorkLeft, info.WorkTop,
                info.WorkRight - info.WorkLeft, info.WorkBottom - info.WorkTop, dpi);
            if (monitor == nearest || displays.Count == 0) fallback = screen;
            displays.Add(screen);
            return true;
        }, 0);
        if (displays.Count == 0) throw new Win32Exception();
        return placement?.Select(displays, fallback) ?? fallback;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public int Size, Left, Top, Right, Bottom, WorkLeft, WorkTop, WorkRight, WorkBottom, Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Interface;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;
    }

    private delegate bool MonitorCallback(nint monitor, nint dc, nint rect, nint data);
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(nint dc, nint rect, MonitorCallback callback, nint data);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool EnumDisplayDevicesW(string device, uint index, ref DisplayDevice info, uint flags);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(nint monitor, int type, out int dpiX, out int dpiY);
}
