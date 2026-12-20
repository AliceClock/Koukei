using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Koukei.Video;
using Microsoft.Graphics.Display;
using Microsoft.UI;
using Microsoft.UI.Content;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Windows.Foundation;

namespace Koukei.UI;

public sealed partial class VideoPlayerView
{
    private static long s_nextDisplayGeneration;
    private DisplayAreaWatcher? _displayAreas;
    private DisplayInformation? _videoDisplay;
    private DisplayId? _videoDisplayId;
    private long _displayGeneration;
    private (int Refresh, string Profile, string Key, string Name)? _displayOutput;
    private int _displayRetries;
    private DispatcherQueueTimer? _displayTimer;
    private CancellationTokenSource? _displayLifetime;
    private VideoDisplayCapabilities? _reportedDisplay;
    private Task _displayUpdate = Task.CompletedTask;

    // Position changes can cross an HDR boundary without changing either DPI or size.
    // Read the latest layout on the UI thread, at most once per interval during a drag.
    private void ScheduleDisplayUpdate(int delayMs = 100)
    {
        if (!_usesD3D11Composition || _player is not IVideoColorOutput ||
            !_isAttached || _isClosed || _isClosing || !RootPanel.IsLoaded) return;

        if (_displayTimer is null)
        {
            _displayTimer = DispatcherQueue.CreateTimer();
            _displayTimer.IsRepeating = false;
            _displayTimer.Tick += DisplayTimer_Tick;
        }
        var delay = TimeSpan.FromMilliseconds(delayMs);
        if (_displayTimer.IsRunning)
        {
            if (_displayTimer.Interval <= delay) return;
            _displayTimer.Stop();
        }
        _displayTimer.Interval = delay;
        _displayTimer.Start();
    }

    // A display can disappear before its replacement has a working color profile.
    // New window and topology events take precedence over these delayed retries.
    private void RetryDisplayUpdate()
    {
        if (_displayRetries < 4) ScheduleDisplayUpdate(250 << _displayRetries++);
    }

    private void DisplayTimer_Tick(DispatcherQueueTimer sender, object args)
    {
        if (sender != _displayTimer || !_isAttached || _isClosed || _isClosing || !RootPanel.IsLoaded) return;
        sender.Stop();
        if (!_displayUpdate.IsCompleted)
        {
            ScheduleDisplayUpdate();
            return;
        }
        _displayLifetime ??= new();
        _ = UpdateVideoDisplayAsync(_displayLifetime.Token);
    }

    private Task UpdateVideoDisplayAsync(CancellationToken token) =>
        _displayUpdate = ApplyVideoDisplayAsync(_displayUpdate, token);

    private async Task ApplyVideoDisplayAsync(Task previous, CancellationToken token)
    {
        if (_player is not IVideoColorOutput color) return;
        // A new file can be requested while the last monitor change is in flight.
        // Finish it before sampling again so the old request cannot win the race.
        await previous;
        if (token.IsCancellationRequested || _isClosed || _isClosing || !_isAttached) return;
        EnsureDisplayAreaWatcher();
        // The presenter transition can finish after the final XAML SizeChanged.
        if (_isFullScreen) ScheduleCompositionSizeUpdate();
        var display = ReadVideoDisplay();
        try
        {
            if (_reportedDisplay != display)
            {
                await color.SetDisplayAsync(display, token);
                if (token.IsCancellationRequested || _displayGeneration != display.DisplayGeneration) return;
                _reportedDisplay = display;
            }
            if (_videoDisplay is null || _displayAreas is null) RetryDisplayUpdate();
            else if (_displayAreas.Status == DisplayAreaWatcherStatus.EnumerationCompleted) _displayRetries = 0;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (token.IsCancellationRequested || _displayGeneration != display.DisplayGeneration) return;
            _reportedDisplay = null;
            Debug.WriteLine($"Could not update the video output display: {error.Message}");
            RetryDisplayUpdate();
        }
    }

    private VideoDisplayCapabilities ReadVideoDisplay()
    {
        try
        {
            // A tile in the corner of a spanning window may be on a different
            // monitor from the one Windows associates with the top-level window.
            DisplayId displayId;
            if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } &&
                _videoDisplayId is { } previous)
            {
                // A minimized window may have off-screen coordinates.
                var areas = DisplayArea.FindAll();
                displayId = DisplayArea.Primary.DisplayId;
                for (var i = 0; i < areas.Count; i++)
                    if (areas[i].DisplayId.Equals(previous)) { displayId = previous; break; }
            }
            else if (_isMiniMode && XamlRoot is { Content: { } root } &&
                RootPanel.ActualWidth > 0 && RootPanel.ActualHeight > 0)
            {
                var bounds = RootPanel.TransformToVisual(root).TransformBounds(
                    new Rect(0, 0, RootPanel.ActualWidth, RootPanel.ActualHeight));
                var screen = ContentCoordinateConverter.CreateForWindowId(AppWindow.Id).ConvertLocalToScreen(bounds);
                displayId = DisplayArea.GetFromRect(screen, DisplayAreaFallback.Nearest).DisplayId;
            }
            else displayId = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).DisplayId;

            if (_videoDisplay is null || !_videoDisplayId.Equals(displayId))
            {
                ReleaseVideoDisplay();
                _videoDisplay = DisplayInformation.CreateForDisplayId(displayId);
                _videoDisplayId = displayId;
                _displayGeneration = Interlocked.Increment(ref s_nextDisplayGeneration);
                _videoDisplay.AdvancedColorInfoChanged += VideoDisplay_Changed;
                _videoDisplay.Destroyed += VideoDisplay_Destroyed;
            }

            WatchVideoMonitor(displayId);
            var output = _displayOutput ??= ReadMonitorOutput(displayId);
            return Capabilities(_videoDisplay, output) with { DisplayGeneration = _displayGeneration };
        }
        catch (Exception error)
        {
            Debug.WriteLine($"Cannot query advanced color, using SDR: {error.Message}");
            ReleaseVideoDisplay();
            return new() { QueryFailed = true };
        }
    }

    private static (int Refresh, string Profile, string Key, string Name) ReadMonitorOutput(DisplayId displayId)
    {
        var monitor = Win32Interop.GetMonitorFromDisplayId(displayId);
        var (refresh, profile) = MonitorProbe.ReadOutput(monitor);
        var (id, name) = MonitorProbe.Identify(monitor);
        var key = id is null ? "" : ProfileKey(id);
        return (refresh, profile, key, name);
    }

    internal static VideoDisplayCapabilities ReadSettingsDisplay(WindowId window, ref ulong lastDisplay,
        VideoDisplayCapabilities? cached)
    {
        try
        {
            var id = DisplayArea.GetFromWindowId(window, DisplayAreaFallback.Nearest).DisplayId;
            if (lastDisplay == id.Value && cached is { QueryFailed: false }) return cached;
            lastDisplay = id.Value;
            using var display = DisplayInformation.CreateForDisplayId(id);
            return Capabilities(display, ReadMonitorOutput(id));
        }
        catch (Exception error)
        {
            Debug.WriteLine($"Cannot query settings display: {error.Message}");
            return new() { QueryFailed = true };
        }
    }

    internal static async Task<string?> MonitorModelAsync(WindowId window, string expectedKey)
    {
        try
        {
            var displayId = DisplayArea.GetFromWindowId(window, DisplayAreaFallback.Nearest).DisplayId;
            var (id, _) = MonitorProbe.Identify(Win32Interop.GetMonitorFromDisplayId(displayId));
            if (id == null || ProfileKey(id) != expectedKey) return null;
            var monitor = await Windows.Devices.Display.DisplayMonitor.FromInterfaceIdAsync(id);
            return monitor?.DisplayName;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Monitor model unavailable: {ex.Message}");
            return null;
        }
    }

    private static string ProfileKey(string id) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
        System.Text.Encoding.UTF8.GetBytes(id.ToUpperInvariant())));

    private static VideoDisplayCapabilities Capabilities(DisplayInformation display,
        (int Refresh, string Profile, string Key, string Name) output)
    {
        var info = display.GetAdvancedColorInfo();
        return new VideoDisplayCapabilities(
            info.CurrentAdvancedColorKind == DisplayAdvancedColorKind.HighDynamicRange,
            ValidNits(info.MaxLuminanceInNits), ValidNits(info.SdrWhiteLevelInNits))
            { RefreshRate = output.Refresh, ProfilePath = output.Profile, MonitorKey = output.Key, MonitorName = output.Name };
        static double ValidNits(double value) => value > 0 && double.IsFinite(value) ? value : 0;
    }

    // Keep the topology watcher independent of DisplayInformation. It must
    // survive a monitor disappearing and a failed attempt to bind a new one.
    private void EnsureDisplayAreaWatcher()
    {
        if (_displayAreas is not null) return;
        try
        {
            _displayAreas = DisplayArea.CreateWatcher();
            _displayAreas.Added += DisplayArea_Changed;
            _displayAreas.Updated += DisplayArea_Changed;
            _displayAreas.Removed += DisplayArea_Removed;
            _displayAreas.Stopped += DisplayAreas_Stopped;
            _displayAreas.Start();
        }
        catch (Exception error)
        {
            Debug.WriteLine($"Cannot monitor display topology: {error.Message}");
            StopDisplayAreaWatcher();
        }
    }

    private void DisplayArea_Changed(DisplayAreaWatcher sender, DisplayArea area) =>
        DispatcherQueue.TryEnqueue(() =>
        {
            // Added also fires during initial enumeration. Coalesce those
            // events without invalidating a working observer on the same display.
            if (sender != _displayAreas) return;
            _displayOutput = null;
            ScheduleDisplayUpdate();
        });

    private void DisplayArea_Removed(DisplayAreaWatcher sender, DisplayArea area) =>
        DispatcherQueue.TryEnqueue(() =>
        {
            if (sender != _displayAreas) return;
            DisplayId? removed;
            try { removed = area.DisplayId; }
            catch (Exception error)
            {
                // A detached device may already be unavailable. Revalidate the
                // current observer even when Windows can no longer identify it.
                Debug.WriteLine($"Could not identify the disconnected display: {error.Message}");
                removed = null;
            }
            if (removed is null || Nullable.Equals(_videoDisplayId, removed)) ReleaseVideoDisplay();
            ScheduleDisplayUpdate();
        });

    private void DisplayAreas_Stopped(DisplayAreaWatcher sender, object args) =>
        DispatcherQueue.TryEnqueue(() =>
        {
            if (sender != _displayAreas) return;
            StopDisplayAreaWatcher();
            RetryDisplayUpdate();
        });

    private void StopDisplayAreaWatcher()
    {
        if (_displayAreas is not { } watcher) return;
        _displayAreas = null;
        try
        {
            watcher.Added -= DisplayArea_Changed;
            watcher.Updated -= DisplayArea_Changed;
            watcher.Removed -= DisplayArea_Removed;
            watcher.Stopped -= DisplayAreas_Stopped;
            if (watcher.Status is DisplayAreaWatcherStatus.Started or DisplayAreaWatcherStatus.EnumerationCompleted)
                watcher.Stop();
        }
        catch (Exception error)
        {
            Debug.WriteLine($"Could not stop display topology monitoring: {error.Message}");
        }
    }

    private void VideoDisplay_Changed(DisplayInformation sender, object args) =>
        DispatcherQueue.TryEnqueue(() =>
        {
            if (sender != _videoDisplay) return;
            _displayOutput = null;
            ScheduleDisplayUpdate();
        });

    private void VideoDisplay_Destroyed(DisplayInformation sender, object args) =>
        DispatcherQueue.TryEnqueue(() =>
        {
            if (sender != _videoDisplay) return;
            ReleaseVideoDisplay();
            ScheduleDisplayUpdate();
        });

    private void ReleaseVideoDisplay()
    {
        var display = _videoDisplay;
        _videoDisplay = null;
        _videoDisplayId = null;
        _displayOutput = null;
        _displayGeneration = 0;
        if (display is null) return;
        try
        {
            using (display)
            {
                display.AdvancedColorInfoChanged -= VideoDisplay_Changed;
                display.Destroyed -= VideoDisplay_Destroyed;
            }
        }
        catch (Exception error)
        {
            Debug.WriteLine($"Could not release the video display monitor: {error.Message}");
        }
    }

    private void StopDisplayUpdates()
    {
        Interlocked.Exchange(ref _monitorProbe, null)?.Dispose();
        if (_displayTimer is not null)
        {
            _displayTimer.Stop();
            _displayTimer.Tick -= DisplayTimer_Tick;
            _displayTimer = null;
        }
        _displayLifetime?.Cancel();
        _displayLifetime?.Dispose();
        _displayLifetime = null;
        _reportedDisplay = null;
        _displayRetries = 0;
        StopDisplayAreaWatcher();
        ReleaseVideoDisplay();
    }
}
