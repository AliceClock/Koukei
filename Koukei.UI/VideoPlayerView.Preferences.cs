using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Koukei.Audio;
using Koukei.UI.Services;
using Koukei.Video;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Windowing;

namespace Koukei.UI;

public sealed partial class VideoPlayerView
{
    private VideoBehaviorOptions Behavior => Host._options.Current.VideoBehavior;
    private VideoInteractionOptions Interaction => Host._options.Current.VideoInteraction;
    private readonly IAudioOutputService _outputDevices = App.Services.GetRequiredService<IAudioOutputService>();
    private bool _wasMinimized;
    private object? _restorePause;
    private object? _dragPause;
    private Guid _dragSession;
    private int _dragGeneration;
    private string? _activeEndpoint;
    private string? _chosenEndpoint;
    private int _deviceRefresh;
    private WindowMessage? _sessionMessages;

    private void AttachVideoPreferences()
    {
        Host._options.Changed += VideoPreferencesChanged;
        if (_player is IVideoColorOutput color)
        {
            _queueMapping = color.ColorStatus.Mapping;
            color.ColorStatusChanged += VideoMappingChanged;
        }
        _playbackCoordinator.VideoQueueFinished += VideoQueueFinished;
        _outputDevices.OutputDevicesChanged += VideoDevicesChanged;
        BindVideoWindowMessages();
    }

    private void BindVideoWindowMessages()
    {
        _wasMinimized = IsMinimized();
        ConfigureInteraction();
        _sessionMessages = OnWindowMessage;
        if (!SetWindowSubclass(_hwnd, _sessionMessages, (nuint)GetHashCode(), 0) ||
            !WTSRegisterSessionNotification(_hwnd, 0))
            App.WriteStartupDiagnostic("Unable to subscribe to session lock notifications");
    }

    private void DetachVideoPreferences()
    {
        if (App.MainWindow is { } host) host._options.Changed -= VideoPreferencesChanged;
        if (_player is IVideoColorOutput color) color.ColorStatusChanged -= VideoMappingChanged;
        _playbackCoordinator.VideoQueueFinished -= VideoQueueFinished;
        _outputDevices.OutputDevicesChanged -= VideoDevicesChanged;
        CancelVideoClick();
        UnbindVideoWindowMessages();
    }

    private void UnbindVideoWindowMessages()
    {
        if (_sessionMessages != null)
        {
            WTSUnRegisterSessionNotification(_hwnd);
            RemoveWindowSubclass(_hwnd, _sessionMessages, (nuint)GetHashCode());
            _sessionMessages = null;
        }
    }

    private void VideoPreferencesChanged(object? sender, EventArgs args) => DispatcherQueue.TryEnqueue(() =>
    {
        if (_isClosed || _isClosing) return;
        ConfigureInteraction();
        if (_chosenEndpoint != Host._options.Current.VideoDevice) TrackVideoEndpoint(reset: true);
    });

    private void VideoSessionChanged(Guid session)
    {
        _restorePause = _dragPause = null;
        _wheelRemainder = 0;
        CancelVideoClick();
        if (session != Guid.Empty) TrackVideoEndpoint(reset: true);
    }

    private void VideoQueueFinished(Guid session, VideoEndAction action) => DispatcherQueue.TryEnqueue(async () =>
    {
        if (!_isAttached || _isClosed || _isClosing || session != _player.SessionId ||
            _playbackCoordinator.Snapshot.Video?.Status != VideoPlaybackStatus.Stopped) return;
        if (action == VideoEndAction.Home)
        {
            if (_isMiniMode) return;
            Host.ReturnHomeOnVideoEnd(this);
            await EnterMiniModeAsync();
        }
        else if (action == VideoEndAction.Close) await CloseWithAnimationAsync(userInitiated: false);
    });

    private bool IsMinimized() => AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized }
        || IsIconic(_hwnd);

    private void CheckMinimizedState()
    {
        if (!_isAttached || _isClosed || _isClosing || _player is not MpvVideoPlaybackService video) return;
        var minimized = IsMinimized();
        if (minimized == _wasMinimized) return;
        _wasMinimized = minimized;
        var session = _player.SessionId;
        if (minimized)
        {
            CancelVideoClick();
            if (!Behavior.PauseOnMinimize || _minimizedForDisplayLoss || _transferringOutput != 0) return;
            // If minimizing interrupts a drag, the window now owns that pause.
            var owner = _dragPause ?? new object();
            _dragPause = null;
            _restorePause = Behavior.ResumeOnRestore ? owner : null;
            _ = ExecutePlaybackCommandAsync(() => video.PauseTemporarilyAsync(session, owner));
        }
        else
        {
            var owner = _restorePause;
            _restorePause = null;
            if (owner != null && Behavior.PauseOnMinimize && Behavior.ResumeOnRestore &&
                !_minimizedForDisplayLoss && _transferringOutput == 0 && PlaybackPowerSession.IsSessionLocked() == false)
                _ = ExecutePlaybackCommandAsync(() => video.ResumeTemporaryPauseAsync(session, owner));
        }
    }

    private void BeginDragPause()
    {
        _dragSession = _player.SessionId;
        ++_dragGeneration;
        if (!Interaction.PauseWhileSeeking || _player is not MpvVideoPlaybackService video) return;
        var session = _dragSession;
        var owner = _dragPause ??= new object();
        _ = ExecutePlaybackCommandAsync(() => video.PauseTemporarilyAsync(session, owner));
    }

    private Task EndDragPauseAsync(Guid session, int generation)
    {
        if (generation != _dragGeneration || _dragSession != session || _dragPause is not { } owner ||
            _player is not MpvVideoPlaybackService video)
            return Task.CompletedTask;
        _dragPause = null;
        return ExecutePlaybackCommandAsync(() => video.ResumeTemporaryPauseAsync(session, owner));
    }

    private void PauseForInterruption(Guid session)
    {
        if (_isClosing || _isClosed || session != _player.SessionId || _playbackCoordinator.HasPendingVideoRecovery) return;
        _restorePause = _dragPause = null;
        CancelVideoClick();
        if (_playbackState.Status is VideoPlaybackStatus.Playing or VideoPlaybackStatus.Paused)
            _ = ExecutePlaybackCommandAsync(() => _playbackCoordinator.SetPausedAsync(true, session));
    }

    private void VideoDevicesChanged(object? sender, EventArgs args) =>
        DispatcherQueue.TryEnqueue(() => TrackVideoEndpoint(reset: false));

    private async void TrackVideoEndpoint(bool reset)
    {
        if (_isClosing || _isClosed || _player is not MpvVideoPlaybackService video) return;
        var session = _player.SessionId;
        var choice = Host._options.Current.VideoDevice;
        var version = ++_deviceRefresh;
        if (reset) { _activeEndpoint = null; _chosenEndpoint = choice; }
        try
        {
            var devices = await _outputDevices.GetOutputDevicesAsync();
            if (_isClosed || _isClosing || version != _deviceRefresh || session != _player.SessionId) return;
            await ApplyVideoEndpointsAsync(video, session, devices);
        }
        catch (Exception error) { App.WriteStartupDiagnostic("Checking video audio output failed", error); }
    }

    private async Task ApplyVideoEndpointsAsync(MpvVideoPlaybackService video, Guid session,
        IReadOnlyList<AudioOutputDevice> devices)
    {
        var previous = _activeEndpoint;
        // A temporary fallback changes the live device, not the saved preference.
        var live = video.CurrentDisplay.Device;
        var system = devices.FirstOrDefault(d => d.IsDefault && d.IsAvailable)?.Id;
        _activeEndpoint = live == "auto" ? system : devices.FirstOrDefault(d => d.IsAvailable && d.Id == live)?.Id;
        if (previous == null || devices.Any(d => d.IsAvailable && d.Id == previous)) return;
        if (Behavior.PauseOnDeviceLoss || system == null) PauseForInterruption(session);
        else if (live != "auto")
        {
            await video.UseDefaultDeviceAsync(session, live);
            if (session == _player.SessionId && video.CurrentDisplay.Device == "auto") _activeEndpoint = system;
        }
    }

    private void SessionLocked(Guid session)
    {
        if (!_isClosing && !_isClosed && Behavior.PauseOnLock) PauseForInterruption(session);
    }

    private delegate nint WindowMessage(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data);

    private nint OnWindowMessage(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data)
    {
        const uint SessionChange = 0x02B1, SessionLock = 7;
        if (message == SessionChange && wParam == SessionLock)
        {
            var session = _player.SessionId;
            DispatcherQueue.TryEnqueue(() => SessionLocked(session));
        }
        return DefSubclassProc(hwnd, message, wParam, lParam);
    }

    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
    [DllImport("wtsapi32.dll")] private static extern bool WTSRegisterSessionNotification(nint hwnd, uint flags);
    [DllImport("wtsapi32.dll")] private static extern bool WTSUnRegisterSessionNotification(nint hwnd);
    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(nint hwnd, WindowMessage proc, nuint id, nuint data);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(nint hwnd, WindowMessage proc, nuint id);
    [DllImport("comctl32.dll")] private static extern nint DefSubclassProc(nint hwnd, uint message, nuint wParam, nint lParam);
}
