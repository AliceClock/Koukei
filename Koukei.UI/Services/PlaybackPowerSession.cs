using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Koukei.Application.Playback;
using Koukei.Audio;
using Koukei.Video;
using Microsoft.UI.Dispatching;
using Microsoft.Win32.SafeHandles;

namespace Koukei.UI.Services;

internal sealed class PlaybackPowerSession : IDisposable
{
    private readonly PlaybackCoordinator _playback;
    private readonly DispatcherQueue _dispatcher;
    private readonly AudioPlayerSession _audio;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly PowerCallback _callback;
    private IntPtr _registration;
    private readonly PowerHandle _request;
    private bool _system, _display, _disposed;
    private DispatcherQueueTimer? _unlockTimer;
    private Task _pending = Task.CompletedTask;

    public PlaybackPowerSession(DispatcherQueue dispatcher, PlaybackCoordinator playback, AudioPlayerSession audio)
    {
        _dispatcher = dispatcher; _playback = playback; _audio = audio;
        var reason = Marshal.StringToHGlobalUni(new Microsoft.Windows.ApplicationModel.Resources.ResourceLoader().GetString("Playback_PowerReason"));
        try { var context = new ReasonContext { Flags = 1, Reason = reason }; _request = PowerCreateRequest(ref context); }
        finally { Marshal.FreeHGlobal(reason); }
        if (_request.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
        _callback = Notification;
        var parameters = new Subscription { Callback = _callback };
        var error = PowerRegisterSuspendResumeNotification(2, ref parameters, out _registration);
        if (error != 0) { _request.Dispose(); throw new Win32Exception((int)error); }
        playback.SnapshotChanged += Changed;
        VideoPlayerView.PlaybackVisibilityChanged += VisibilityChanged;
        Update(playback.Snapshot);
    }
    private uint Notification(IntPtr context, uint type, IntPtr setting)
    {
        if (type is 4 or 7 or 18)
            _dispatcher.TryEnqueue(() => { if (!_disposed) _pending = ApplyLifecycleAsync(_pending, type == 4); });
        return 0;
    }
    private async Task ApplyLifecycleAsync(Task previous, bool suspend)
    {
        try {
            await previous;
            if (_disposed) return;
            if (suspend)
            {
                StopWaitingForUnlock();
                await _playback.SuspendAsync(_lifetime.Token);
            }
            else if (_playback.HasPendingVideoRecovery && IsSessionLocked() == true)
            {
                // Windows can send both resume notifications before the user's
                // desktop is available. Keep the original snapshot and coalesce them.
                if (_unlockTimer != null) return;
                _unlockTimer = _dispatcher.CreateTimer();
                _unlockTimer.Interval = TimeSpan.FromMilliseconds(250);
                _unlockTimer.Tick += CheckUnlock;
                _unlockTimer.Start();
                App.WriteStartupDiagnostic("Video recovery waiting for session unlock.");
            }
            else
            {
                StopWaitingForUnlock();
                await _playback.ResumeAsync(_lifetime.Token);
            }
        } catch (OperationCanceledException) { }
        catch (Exception ex) { if (!_disposed) _audio.ReportError(ex); }
    }
    private void CheckUnlock(DispatcherQueueTimer sender, object args)
    {
        if (_disposed || sender != _unlockTimer) return;
        if (_playback.HasPendingVideoRecovery && IsSessionLocked() == true) return;
        StopWaitingForUnlock();
        App.WriteStartupDiagnostic("Video recovery released.");
        _pending = ApplyLifecycleAsync(_pending, suspend: false);
    }

    private void StopWaitingForUnlock()
    {
        if (_unlockTimer is null) return;
        _unlockTimer.Stop();
        _unlockTimer.Tick -= CheckUnlock;
        _unlockTimer = null;
    }

    // WTSInfoEx, current session. On x64 WTSINFOEX_LEVEL1_W is 8-byte aligned.
    // Unknown state falls back to the normal resume path.
    internal static bool? IsSessionLocked()
    {
        if (!WTSQuerySessionInformationW(0, -1, 25, out var data, out var size)) return null;
        try
        {
            if (size < 20 || Marshal.ReadInt32(data) != 1) return null;
            return Marshal.ReadInt32(data, 16) switch { 0 => true, 1 => false, _ => null };
        }
        finally { WTSFreeMemory(data); }
    }

    [DllImport("wtsapi32.dll")]
    private static extern bool WTSQuerySessionInformationW(nint server, int session, int infoClass, out nint data, out int size);
    [DllImport("wtsapi32.dll")] private static extern void WTSFreeMemory(nint data);

    private void Changed(object? sender, PlaybackSnapshotChangedEventArgs e) => _dispatcher.TryEnqueue(() => { if (!_disposed) Update(e.Snapshot); });
    private void VisibilityChanged(object? sender, EventArgs e) { if (!_disposed) Update(_playback.Snapshot); }
    private void Update(PlaybackSnapshot state)
    {
        var video = state.Video?.Status == VideoPlaybackStatus.Playing;
        var system = video || state.Audio?.Status == AudioPlaybackStatus.Playing;
        Set(1, system, ref _system);
        Set(0, video && VideoPlayerView.IsVideoVisible, ref _display);
    }
    private void Set(int type, bool enabled, ref bool current)
    {
        if (enabled == current) return;
        var success = enabled ? PowerSetRequest(_request, type) : PowerClearRequest(_request, type);
        if (success || !enabled) current = enabled;
        else App.WriteStartupDiagnostic("Playback power request failed.", new Win32Exception(Marshal.GetLastWin32Error()));
    }
    public void Dispose()
    {
        if (_disposed) return; _disposed = true;
        StopWaitingForUnlock();
        _lifetime.Cancel();
        _playback.SnapshotChanged -= Changed; VideoPlayerView.PlaybackVisibilityChanged -= VisibilityChanged;
        if (_registration != IntPtr.Zero) { PowerUnregisterSuspendResumeNotification(_registration); _registration = IntPtr.Zero; }
        Set(0, false, ref _display); Set(1, false, ref _system); _request.Dispose(); _lifetime.Dispose();
    }
    [StructLayout(LayoutKind.Explicit, Size = 32)] private struct ReasonContext
    {
        [FieldOffset(0)] public uint Version;
        [FieldOffset(4)] public uint Flags;
        [FieldOffset(8)] public IntPtr Reason;
    }
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate uint PowerCallback(IntPtr context, uint type, IntPtr setting);
    [StructLayout(LayoutKind.Sequential)] private struct Subscription { public PowerCallback Callback; public IntPtr Context; }
    private sealed class PowerHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public PowerHandle() : base(true) { }
        protected override bool ReleaseHandle() => CloseHandle(handle);
    }
    [DllImport("kernel32.dll", SetLastError = true)] private static extern PowerHandle PowerCreateRequest(ref ReasonContext context);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool PowerSetRequest(PowerHandle request, int type);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool PowerClearRequest(PowerHandle request, int type);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("powrprof.dll")] private static extern uint PowerRegisterSuspendResumeNotification(uint flags, ref Subscription parameters, out IntPtr registration);
    [DllImport("powrprof.dll")] private static extern uint PowerUnregisterSuspendResumeNotification(IntPtr registration);
}
