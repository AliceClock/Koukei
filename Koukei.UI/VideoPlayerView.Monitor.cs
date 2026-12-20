using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Koukei.UI.Helpers;
using Koukei.Video;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;

namespace Koukei.UI;

public sealed partial class VideoPlayerView
{
    private volatile MonitorProbe? _monitorProbe;
    private int _transferringOutput;
    private bool _minimizedForDisplayLoss;

    private void WatchVideoMonitor(DisplayId displayId)
    {
        if (_player is not MpvVideoPlaybackService service) return;
        var count = DisplayArea.FindAll().Count;
        var monitor = Win32Interop.GetMonitorFromDisplayId(displayId);
        var current = _monitorProbe;
        if (current != null && current.Monitor == monitor && current.Count == count) return;
        // The UI notification can win the race, particularly on a paused frame.
        if (current != null && count < current.Count) current.Disconnected();
        var next = monitor != 0 && count > 1 ? new MonitorProbe(this, service, monitor, count, DispatcherQueue) : null;
        Interlocked.Exchange(ref _monitorProbe, next)?.Dispose();
        next?.Observe(_playbackState);
    }

    // The display configuration lock can block before WM_DISPLAYCHANGE and
    // before the old HMONITOR becomes invalid. Never block the mpv event loop.
    private sealed class MonitorProbe(VideoPlayerView view, MpvVideoPlaybackService player, nint monitor, int count,
        DispatcherQueue dispatcher) : IDisposable
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct MonitorInfo
        {
            public int Size;
            public int Left, Top, Right, Bottom, WorkLeft, WorkTop, WorkRight, WorkBottom, Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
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

        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);

        [DllImport("gdi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern nint CreateDCW(string driver, string device, nint output, nint init);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
        [DllImport("gdi32.dll")] private static extern int GetDeviceCaps(nint dc, int index);
        [DllImport("gdi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern bool GetICMProfileW(nint dc, ref uint size, System.Text.StringBuilder path);

        internal static (int Refresh, string Profile) ReadOutput(nint handle)
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfoW(handle, ref info)) return (0, "");
            var dc = CreateDCW("DISPLAY", info.Device, 0, 0);
            if (dc == 0) return (0, "");
            try
            {
                const int VRefresh = 116;
                uint length = 1024;
                var buffer = new System.Text.StringBuilder((int)length);
                var profile = GetICMProfileW(dc, ref length, buffer) ? buffer.ToString() : "";
                return (GetDeviceCaps(dc, VRefresh), System.IO.File.Exists(profile) ? profile : "");
            }
            finally { DeleteDC(dc); }
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern bool EnumDisplayDevicesW(string device, uint index, ref DisplayDevice info, uint flags);

        [DllImport("user32.dll")]
        private static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);

        // A topology change can replace the IDs of even the surviving screens.
        // Resolve the physical monitor interface once per screen assignment.
        private static string? Identity(nint handle) => Identify(handle).Id;

        internal static (string? Id, string Name) Identify(nint handle)
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfoW(handle, ref info)) return (null, "");
            var device = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
            const uint GetDeviceInterfaceName = 1;
            // DISPLAY1 can be reassigned on unplug. Never use a transient number as a preference key.
            var name = info.Device.Split('\\')[^1];
            if (!EnumDisplayDevicesW(info.Device, 0, ref device, GetDeviceInterfaceName) ||
                string.IsNullOrEmpty(device.Interface)) return (null, name);
            return (device.Interface, $"{name} · {device.Description}");
        }

        private readonly string? _identity = Identity(monitor);
        public nint Monitor => monitor;
        public int Count => count;

        public bool Lost() => LostFrom(DisplayArea.FindAll());

        public bool LostFrom(IReadOnlyList<DisplayArea> screens)
        {
            if (screens.Count == 0 || screens.Count >= Count) return false;
            // The WinRT display list supports indexed reads even when its
            // iterator interface is unavailable during a topology transition.
            for (var i = 0; i < screens.Count; i++)
            {
                var handle = Win32Interop.GetMonitorFromDisplayId(screens[i].DisplayId);
                if (handle == Monitor) return false;
                if (_identity == null) continue;
                var id = Identity(handle);
                if (id == null || StringComparer.OrdinalIgnoreCase.Equals(id, _identity)) return false;
            }
            return true;
        }

        private Timer? _timer;
        private volatile VideoPlaybackState? _state;
        private long _started, _presents;
        private uint _paths;

        public void Observe(VideoPlaybackState state)
        {
            var previous = _state;
            _state = state;
            if (previous?.Status == state.Status && previous.IsPaused == state.IsPaused) return;
            var period = state.Status switch
            {
                VideoPlaybackStatus.Playing when !state.IsPaused => 10,
                VideoPlaybackStatus.Paused => 250,
                _ => Timeout.Infinite
            };
            _timer ??= new Timer(static p => ((MonitorProbe)p!).Query(), this, -1, -1);
            _timer.Change(period == Timeout.Infinite ? Timeout.Infinite : 0, period);
        }

        private void Query()
        {
            if (view._monitorProbe != this || _state is not { } state || Volatile.Read(ref view._transferringOutput) != 0) return;
            var pending = Interlocked.CompareExchange(ref _started, Stopwatch.GetTimestamp(), 0);
            if (pending != 0)
            {
                // A slow frame alone is not evidence of a display interruption.
                var frames = player.PresentedFrames;
                if (!state.IsPaused && Stopwatch.GetElapsedTime(pending).TotalMilliseconds >= 9 &&
                    Interlocked.Exchange(ref _presents, frames) == frames && Volatile.Read(ref _started) == pending)
                    Interrupt(state, "blocked");
                return;
            }
            try
            {
                Interlocked.Exchange(ref _presents, player.PresentedFrames);
                const uint OnlyActivePaths = 2;
                if (GetDisplayConfigBufferSizes(OnlyActivePaths, out var paths, out _) == 0)
                {
                    if (paths < _paths) Interrupt(state, "disconnected");
                    _paths = paths;
                }
            }
            finally { Volatile.Write(ref _started, 0); }
        }

        public void Disconnected()
        {
            if (_state is { } state) Interrupt(state, "topology");
        }

        private void Interrupt(VideoPlaybackState state, string reason)
        {
            if (view._monitorProbe == this && Interlocked.CompareExchange(ref view._transferringOutput, 1, 0) == 0)
                _ = view.TransferVideoOutputAsync(player, state, reason, dispatcher, this);
        }

        public void Dispose() => _timer?.Dispose();
    }

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hwnd, int command);

    private void HandleDisplayLoss()
    {
        _restorePause = _dragPause = null;
        if (!Host._options.Current.VideoBehavior.MinimizeOnDisplayLoss)
        {
            if (AppWindow.Presenter is OverlappedPresenter window)
            {
                if (window.State == OverlappedPresenterState.Minimized) window.Restore(false);
                var area = DisplayArea.Primary.WorkArea;
                AppWindow.Move(new Windows.Graphics.PointInt32(area.X + Math.Max(0, (area.Width - AppWindow.Size.Width) / 2),
                    area.Y + Math.Max(0, (area.Height - AppWindow.Size.Height) / 2)));
            }
            if (NativeWindowEffects.IsForegroundWindow(_hwnd)) HandleWindowActivation(WindowActivationState.CodeActivated);
            return;
        }
        _minimizedForDisplayLoss = true;
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            if (presenter.State != OverlappedPresenterState.Minimized) presenter.Minimize();
        }
        else ShowWindow(_hwnd, 6); // SW_MINIMIZE, keep the fullscreen presenter.
        App.WriteStartupDiagnostic("Video monitor disconnected, paused and minimized");
    }

    private void RefreshRestoredInput()
    {
        if (!_minimizedForDisplayLoss || _isClosing || _isClosed || !_isAttached ||
            AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } ||
            !NativeWindowEffects.IsForegroundWindow(_hwnd)) return;
        _minimizedForDisplayLoss = false;
        ScheduleDisplayUpdate();
        if (_isMiniMode) return;
        // Windows can restore the HWND without a matching XAML activation.
        if (!_isWindowActive) HandleWindowActivation(WindowActivationState.CodeActivated);
        else
        {
            NotifyPlayerInteraction();
            FocusAfterActivation();
        }
    }

    private async Task TransferVideoOutputAsync(MpvVideoPlaybackService player, VideoPlaybackState state, string reason,
        DispatcherQueue dispatcher, MonitorProbe origin)
    {
        try
        {
            await using var pause = await player.PauseForDisplayLossAsync(state.SessionId).ConfigureAwait(false);
            App.WriteStartupDiagnostic($"Monitor {reason}, checking paused output");
            var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!dispatcher.TryEnqueue(DispatcherQueuePriority.High, async () =>
            {
                try
                {
                    // Wait for the new topology before deciding if this was the
                    // playback display. Do not minimize on a move or a mode change.
                    if (reason == "blocked") await Task.Delay(450);
                    while (_isAttached && !_isClosing && !_isClosed && state.SessionId == player.SessionId)
                    {
                        // HDMI audio can disappear first, promoting the temporary hold to
                        // an ordinary pause. The lost display still needs its window action.
                        if (origin.Lost() && (pause?.IsCurrent == true || _playbackState.IsPaused ||
                            (await player.GetPlaybackStateAsync()).IsPaused))
                        {
                            if (_isClosing || _isClosed || state.SessionId != player.SessionId) break;
                            if (Interlocked.CompareExchange(ref _monitorProbe, null, origin) == origin) origin.Dispose();
                            HandleDisplayLoss();
                            ScheduleDisplayUpdate();
                            break;
                        }
                        if (pause == null || !pause.IsCurrent) break;
                        _displayLifetime ??= new();
                        await UpdateVideoDisplayAsync(_displayLifetime.Token);
                        var output = _boundVideoOutput;
                        var display = _reportedDisplay;
                        if (display != null && _videoDisplay != null && _swapChainReference != null && IsCurrentVideoOutput(output))
                        {
                            var count = player.PresentedFrames;
                            if (!await pause.RedrawAsync()) break;
                            await Task.Delay(60);
                            if (player.PresentedFrames > count && display == _reportedDisplay && output == _boundVideoOutput &&
                                IsCurrentVideoOutput(output) && !origin.Lost())
                            {
                                ready.TrySetResult(true);
                                return;
                            }
                        }
                        await Task.Delay(80);
                    }
                    ready.TrySetResult(false);
                }
                catch (Exception e) { ready.TrySetException(e); }
            })) return;
            if (await ready.Task.WaitAsync(TimeSpan.FromSeconds(8)).ConfigureAwait(false) && pause != null)
                await pause.ResumeAsync().ConfigureAwait(false);
        }
        catch (Exception error) { App.WriteStartupDiagnostic("Monitor transfer stopped", error); }
        finally { Volatile.Write(ref _transferringOutput, 0); }
    }
}
