using System;
using System.IO;
using Koukei.UI.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Windowing;
using Windows.Graphics;
using WinRT.Interop;

namespace Koukei.UI;

public sealed partial class VideoPlayerView
{
    private Window? _desktopVideo;

    // The SwapChainPanel stays with the player. Only the top-level input and display
    // notifications transfer to the new HWND. No new decoder or playback request.
    private void SwitchWindow(Window from, Window to)
    {
        CancelVideoClick();
        from.Activated -= PlayerWindow_Activated;
        from.AppWindow.Changed -= PlayerWindow_AppWindowChanged;
        UnbindVideoWindowMessages();
        _hwnd = WindowNative.GetWindowHandle(to);
        _isWindowActive = NativeWindowEffects.IsForegroundWindow(_hwnd);
        to.Activated += PlayerWindow_Activated;
        to.AppWindow.Changed += PlayerWindow_AppWindowChanged;
        BindVideoWindowMessages();
    }

    private void MoveToDesktop(RectInt32 bounds)
    {
        var surface = new Border { RequestedTheme = ElementTheme.Dark };
        var desktop = new Window { ExtendsContentIntoTitleBar = true, Content = surface, Title = Title };
        try
        {
            desktop.AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Koukei.ico"));
            desktop.AppWindow.MoveAndResize(bounds);
            ((OverlappedPresenter)desktop.AppWindow.Presenter).IsAlwaysOnTop = true;
            desktop.AppWindow.Closing += DesktopClosed;
            SetVideoPanelSwapChain(null);
            Host.ReleaseVideoToDesktop(this);
            _desktopVideo = desktop;
            SwitchWindow(Host, desktop);
            surface.Child = this;
            ApplyTransparentTitleBarPresenter();
            desktop.Activate();
            surface.UpdateLayout();
            SetVideoPanelSwapChain(_swapChainReference);
            ScheduleDisplayUpdate();
        }
        catch (Exception error)
        {
            if (_desktopVideo != null) ReturnToMainWindow();
            else
            {
                desktop.AppWindow.Closing -= DesktopClosed;
                desktop.Close();
            }
            _isPictureInPicture = false;
            _restoreBounds = null;
            App.WriteStartupDiagnostic("Video window transfer failed.", error);
            _ = ExecutePlaybackCommandAsync(() => _player.SetAlwaysOnTopAsync(false));
        }
    }

    private void DesktopClosed(AppWindow sender, AppWindowClosingEventArgs e)
    {
        e.Cancel = true;
        App.WriteStartupDiagnostic("Returning desktop video to the main window.");
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_desktopVideo != null && !_isClosing) RestoreDesktopVideo();
        });
    }

    private void RestoreDesktopVideo()
    {
        ApplyAlwaysOnTop(false);
        _ = ExecutePlaybackCommandAsync(() => _player.SetAlwaysOnTopAsync(false));
    }

    private void ReturnToMainWindow()
    {
        if (_desktopVideo is not { } desktop) return;
        desktop.AppWindow.Closing -= DesktopClosed;
        SetVideoPanelSwapChain(null);
        desktop.SetTitleBar(null);
        desktop.AppWindow.Hide();
        ((Border)desktop.Content).Child = null;
        _desktopVideo = null;
        SwitchWindow(desktop, Host);
        if (!_isClosed && !_isClosing)
        {
            Host.ShowVideoView(this, false);
            UpdateLayout();
            SetVideoPanelSwapChain(_swapChainReference);
            AppWindow.Title = Title;
            ApplyTransparentTitleBarPresenter();
            NativeWindowEffects.BringToFront(_hwnd);
            ScheduleDisplayUpdate();
        }
        App.WriteStartupDiagnostic("Video reattached. Closing empty window.");
        desktop.Close();
    }
}
