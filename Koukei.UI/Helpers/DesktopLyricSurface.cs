using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Koukei.UI.Services;

namespace Koukei.UI.Helpers;

// One persistent 32-bit, top-down DIB. The layered window copies its pixels on
// word/line changes only. There is no desktop capture or swap chain.
internal sealed class DesktopLyricSurface : IDisposable
{
    private readonly nint _dc;
    private nint _bitmap, _previous;
    internal nint Pixels { get; private set; }
    internal int Width { get; }
    internal int Height { get; }

    internal DesktopLyricSurface(int width, int height)
    {
        Width = width;
        Height = height;
        _dc = CreateCompatibleDC(0);
        if (_dc == 0) throw new Win32Exception();
        try
        {
            var info = new BitmapHeader { Size = 40, Width = width, Height = -height, Planes = 1, BitCount = 32 };
            _bitmap = CreateDIBSection(_dc, in info, 0, out var pixels, 0, 0);
            if (_bitmap == 0) throw new Win32Exception();
            Pixels = pixels;
            _previous = SelectObject(_dc, _bitmap);
            if (_previous == 0) throw new Win32Exception();
        }
        catch { Dispose(); throw; }
    }

    internal void Present(nint hwnd, LyricBounds bounds)
    {
        // AC_SRC_OVER with full global opacity and per-pixel AC_SRC_ALPHA.
        var blend = new Blend(0, 0, 255, 1);
        if (!UpdateLayeredWindow(hwnd, 0, new Point(bounds.X, bounds.Y), new Point(Width, Height),
            _dc, default, 0, blend, 2)) throw new Win32Exception();
    }

    public void Dispose()
    {
        if (_previous != 0) SelectObject(_dc, _previous);
        if (_bitmap != 0) DeleteObject(_bitmap);
        DeleteDC(_dc);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapHeader
    {
        public int Size, Width, Height;
        public ushort Planes, BitCount;
        public int Compression, SizeImage, XPelsPerMeter, YPelsPerMeter, ColorsUsed, ColorsImportant;
    }

    [StructLayout(LayoutKind.Sequential)] private readonly record struct Blend(byte Op, byte Flags, byte Alpha, byte Format);
    [StructLayout(LayoutKind.Sequential)] private readonly record struct Point(int X, int Y);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern nint CreateDIBSection(
        nint dc, in BitmapHeader info, uint usage, out nint bits, nint section, uint offset);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UpdateLayeredWindow(
        nint hwnd, nint target, in Point position, in Point size, nint source, in Point origin,
        uint colorKey, in Blend blend, uint flags);
}
