using System;
using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;
using WinRT.Interop;

namespace Koukei.UI.Helpers;

internal static class WindowOwnership
{
    public static void AttachToMainWindow(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (App.MainWindow is not { } mainWindow || ReferenceEquals(window, mainWindow))
        {
            return;
        }

        NativeWindowEffects.SetOwner(
            WindowNative.GetWindowHandle(window),
            WindowNative.GetWindowHandle(mainWindow));
    }

    public static void ReturnFocusToMainWindow()
    {
        if (App.MainWindow is not { } mainWindow) return;

        mainWindow.DispatcherQueue.TryEnqueue(() =>
        {
            if (!ReferenceEquals(App.MainWindow, mainWindow)) return;
            NativeWindowEffects.BringToFront(WindowNative.GetWindowHandle(mainWindow));
        });
    }

    public static bool ShouldReturnFocusToMainWindow(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        return App.MainWindow is { } mainWindow &&
            !ReferenceEquals(window, mainWindow) &&
            NativeWindowEffects.IsForegroundWindow(WindowNative.GetWindowHandle(window));
    }

    /// <summary>
    /// Centres <paramref name="window"/> over the main window. <paramref name="preferredSize"/> is in
    /// effective pixels (DIPs), so the window keeps its intended size at any display scale.
    /// </summary>
    public static void MoveAndResizeOnMainWindowDisplay(Window window, SizeInt32 preferredSize)
    {
        ArgumentNullException.ThrowIfNull(window);
        var anchor = App.MainWindow?.AppWindow ?? window.AppWindow;
        var anchorHandle = App.MainWindow is { } main ? WindowNative.GetWindowHandle(main) : WindowNative.GetWindowHandle(window);
        var dpi = GetDpiForWindow(anchorHandle);
        var scale = dpi > 0 ? dpi / 96d : 1d;
        var scaled = new SizeInt32((int)Math.Round(preferredSize.Width * scale), (int)Math.Round(preferredSize.Height * scale));
        var workArea = DisplayArea.GetFromWindowId(anchor.Id, DisplayAreaFallback.Nearest).WorkArea;
        if (workArea.Width <= 0 || workArea.Height <= 0)
        {
            window.AppWindow.Resize(scaled);
            return;
        }

        var width = Math.Clamp(scaled.Width, 1, workArea.Width);
        var height = Math.Clamp(scaled.Height, 1, workArea.Height);
        var desiredX = anchor.Position.X + (anchor.Size.Width - width) / 2;
        var desiredY = anchor.Position.Y + (anchor.Size.Height - height) / 2;
        var x = Math.Clamp(desiredX, workArea.X, workArea.X + workArea.Width - width);
        var y = Math.Clamp(desiredY, workArea.Y, workArea.Y + workArea.Height - height);
        window.AppWindow.MoveAndResize(new RectInt32(x, y, width, height));
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);
}
