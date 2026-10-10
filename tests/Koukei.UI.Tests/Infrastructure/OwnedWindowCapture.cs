using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using FlaUI.Core.AutomationElements;

namespace Koukei.UI.Tests.Infrastructure;

/// <summary>Captures only the owned test window, even when another app overlaps it.</summary>
internal static class OwnedWindowCapture
{
    internal static void Save(AutomationElement window, string path)
    {
        var handle = window.Properties.NativeWindowHandle.Value;
        if (!GetWindowRect(handle, out var bounds)) throw new InvalidOperationException("The test window has no bounds.");
        using var bitmap = new Bitmap(bounds.Right - bounds.Left, bounds.Bottom - bounds.Top);
        using var graphics = Graphics.FromImage(bitmap);
        var dc = graphics.GetHdc();
        try
        {
            if (!PrintWindow(handle, dc, 2)) throw new InvalidOperationException("The test window could not be captured.");
        }
        finally { graphics.ReleaseHdc(dc); }
        bitmap.Save(path, ImageFormat.Png);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);
}
