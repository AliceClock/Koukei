using Koukei.Mpv;
using LibMpv.Managed.Interop;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Koukei.Video;

public sealed partial class MpvVideoPlaybackService
{
    private const ulong FullscreenObservationId = 1;
    private const ulong AlwaysOnTopObservationId = 2;
    private const ulong PauseObservationId = 3;
    private const ulong TimePositionObservationId = 4;
    private const ulong DurationObservationId = 5;
    private const ulong VolumeObservationId = 6;
    private const ulong MuteObservationId = 7;
    private const ulong SpeedObservationId = 8;
    private const ulong SeekableObservationId = 9;
    private const ulong PlaylistPositionObservationId = 10;
    private const ulong PlaylistCountObservationId = 11;
    private const ulong EofReachedObservationId = 12;
    private const ulong HardwareDecodingObservationId = 13;
    private const ulong ActiveDecoderObservationId = 14;
    private const ulong AudioDelayObservationId = 15;
    private const ulong SubtitleDelayObservationId = 16;

    private const ulong CaptionObservation = 30;
    private const ulong NetworkObservation = 100;
    private long _networkUpdatedAt;

    private string? NetworkProperty(string key)
    {
        // Cache properties are numbers and flags, not string-valued mpv nodes.
        var pointer = MpvNative.MpvGetPropertyStringPointer(_handle, key);
        if (pointer == IntPtr.Zero) return null;
        try { return Marshal.PtrToStringUTF8(pointer); }
        finally { MpvNative.MpvFree(pointer); }
    }

    private void ObserveWindowStateProperties()
    {
        for (var i = 0; i < NetworkMedia.Properties.Length; i++)
            _ = MpvNative.MpvObserveProperty(_handle, NetworkObservation + (ulong)i, NetworkMedia.Properties[i], MpvFormat.None);
        _ = MpvNative.MpvObserveProperty(_handle, FullscreenObservationId, "fullscreen", MpvFormat.Flag);
        _ = MpvNative.MpvObserveProperty(_handle, AlwaysOnTopObservationId, "ontop", MpvFormat.Flag);
        _ = MpvNative.MpvObserveProperty(_handle, PauseObservationId, "pause", MpvFormat.Flag);
        _ = MpvNative.MpvObserveProperty(_handle, TimePositionObservationId, "time-pos", MpvFormat.Double);
        _ = MpvNative.MpvObserveProperty(_handle, DurationObservationId, "duration", MpvFormat.Double);
        _ = MpvNative.MpvObserveProperty(_handle, VolumeObservationId, "volume", MpvFormat.Double);
        _ = MpvNative.MpvObserveProperty(_handle, MuteObservationId, "mute", MpvFormat.Flag);
        _ = MpvNative.MpvObserveProperty(_handle, SpeedObservationId, "speed", MpvFormat.Double);
        _ = MpvNative.MpvObserveProperty(_handle, SeekableObservationId, "seekable", MpvFormat.Flag);
        _ = MpvNative.MpvObserveProperty(_handle, PlaylistPositionObservationId, "playlist-pos", MpvFormat.Int64);
        _ = MpvNative.MpvObserveProperty(_handle, PlaylistCountObservationId, "playlist-count", MpvFormat.Int64);
        _ = MpvNative.MpvObserveProperty(_handle, EofReachedObservationId, "eof-reached", MpvFormat.Flag);
        _ = MpvNative.MpvObserveProperty(_handle, HardwareDecodingObservationId, "hwdec", MpvFormat.String);
        _ = MpvNative.MpvObserveProperty(_handle, ActiveDecoderObservationId, "hwdec-current", MpvFormat.String);
        _ = MpvNative.MpvObserveProperty(_handle, AudioDelayObservationId, "audio-delay", MpvFormat.Double);
        foreach (var name in new[] { "sub-text", "secondary-sub-text", "sid", "secondary-sid", "osd-dimensions" })
            _ = MpvNative.MpvObserveProperty(_handle, CaptionObservation, name, MpvFormat.None);
        _ = MpvNative.MpvObserveProperty(_handle, SubtitleDelayObservationId, "sub-delay", MpvFormat.Double);
    }

    private volatile NvidiaVideoBoost? _videoBoost;

    private VideoGpuLoad ReadGpuLoad(MpvHandle handle) =>
        _renderer != null && TryGetVideoDimensions(handle, "video-params/w", "video-params/h", out var width, out var height)
            && TryGetPropertyDouble(handle, "container-fps", out var fps)
            ? new(width, height, fps) : default;

    private void StartEventLoop()
    {
        _eventLoopCancellation = new CancellationTokenSource();
        var token = _eventLoopCancellation.Token;
        var handle = _handle;
        var sessionId = _sessionId;
        _eventLoopHandle = handle;

        _eventLoopTask = Task.Run(() =>
        {
            // This loop ends before the renderer is disposed, including error
            // and cancellation paths. Keep all device requests on this thread.
            using var boost = _videoBoost = new NvidiaVideoBoost();
            VideoGpuLoad load = default;
            try
            {
                while (!token.IsCancellationRequested)
                {
                    bool needsSdr = false;
                    lock (_outputLifetimeLock)
                    {
                        if (!_outputClosing && handle.Handle == _handle.Handle)
                        {
                            _renderer?.ThrowIfFailed();
                            needsSdr = _renderer is { RequiresSdrFallback: true };
                        }
                    }
                    // Color changes can publish a new chain and take the lifetime lock.
                    if (needsSdr) RecoverRejectedColorSpace(handle);
                    if (_renderer is { } output && (load != default || boost.Active))
                    {
                        VideoPlaybackState state;
                        lock (_playbackStateLock) state = _playbackState;
                        boost.Update(output, load.NeedsBoost(state, _renderOptions.Preset, _displayPause != null));
                    }
                    var eventPointer = MpvNative.MpvWaitEvent(handle, 0.25);
                    if (eventPointer == IntPtr.Zero)
                    {
                        continue;
                    }

                    if (token.IsCancellationRequested || sessionId != _sessionId) break;
                    var mpvEvent = Marshal.PtrToStructure<MpvEvent>(eventPointer);
                    if (mpvEvent.EventId is MpvEventId.StartFile or MpvEventId.EndFile) load = default;
                    if (mpvEvent.EventId is MpvEventId.FileLoaded or MpvEventId.VideoReconfig or
                        MpvEventId.PlaybackRestart or MpvEventId.QueueOverflow) load = ReadGpuLoad(handle);
                    if (mpvEvent.EventId == MpvEventId.LogMessage) { _diagnostics.Record(mpvEvent.Data); continue; }
                    if (mpvEvent.EventId == MpvEventId.QueueOverflow)
                    {
                        CancelPendingCommands(new MpvException("The native event queue overflowed; command outcome is unknown."));
                        RefreshPlaybackStateAfterOverflow(handle);
                    }
                    if (mpvEvent.EventId == MpvEventId.CommandReply &&
                        _pendingCommands.TryRemove(mpvEvent.ReplyUserdata, out var commandCompletion))
                    {
                        commandCompletion.TrySetResult(mpvEvent.Error);
                    }

                    if (mpvEvent.EventId is MpvEventId.Seek or MpvEventId.PlaybackRestart)
                        ObserveSeek(handle, mpvEvent.EventId);
                    if (mpvEvent.EventId == MpvEventId.PlaybackRestart)
                    {
                        if (ColorStatus.Source == VideoTransfer.Unknown) RefreshVideoSignal(handle, final: true);
                        if (_displayPause is { } hold) hold.PlaybackReady = true;
                    }

                    if (mpvEvent.EventId == MpvEventId.PropertyChange)
                    {
                        HandleObservedPropertyChange(mpvEvent);
                    }

                    if (mpvEvent.EventId == MpvEventId.StartFile)
                    {
                        BeginColorTransition();
                        MarkNativeFileLoadStarted();
                        _isInitialVideoSizePending = true;
                        _hasRaisedPlaybackEndedForCurrentFile = false;
                        ResetPlaybackStateForFileTransition();
                    }

                    if (mpvEvent.EventId == MpvEventId.FileLoaded &&
                        TryGetPropertyString(handle, "path", out var loadedFilePath) &&
                        !string.IsNullOrWhiteSpace(loadedFilePath))
                    {
                        _currentFilePath = _network?.Key ?? loadedFilePath;
                    }

                    if (mpvEvent.EventId == MpvEventId.FileLoaded && _isInitialVideoSizePending)
                    {
                        _isInitialVideoSizePending = !TryNotifyVideoSizeChanged(handle);
                    }

                    if (mpvEvent.EventId == MpvEventId.FileLoaded)
                    {
                        RefreshVideoSignal(handle);
                        MarkCurrentFileLoaded();
                        QueueCaptionRefresh();
                        UpdateChapters(ReadChapters(handle));
                    }

                    if (mpvEvent.EventId == MpvEventId.VideoReconfig)
                    {
                        if (_isInitialVideoSizePending)
                        {
                            _isInitialVideoSizePending = !TryNotifyVideoSizeChanged(handle);
                        }

                        if (_playbackMode == MpvPlaybackMode.D3D11Composition)
                        {
                            RefreshVideoSignal(handle);
                            TryNotifyDisplaySwapChainChanged(handle);
                        }
                        else
                        {
                            TryLoadBundledScripts(handle);
                        }
                    }

                    if (mpvEvent.EventId == MpvEventId.EndFile)
                    {
                        EndColorTransition();
                        ResetSeek();
                        HandleEndFile(mpvEvent);
                    }

                    if (mpvEvent.EventId == MpvEventId.Shutdown)
                    {
                        if (_handle.Handle == handle.Handle)
                        {
                            _isShutdown = true;
                            CancelPendingCommands();
                            // Never destroy the mpv handle from its own event-loop task.
                            _ = Task.Run(() => ReleaseHandleAfterShutdownAsync(handle));
                            FailEventLoop(new MpvException("The native video event loop shut down unexpectedly."));
                        }

                        break;
                    }
                }
            }
            catch (Exception exception) when (!token.IsCancellationRequested)
            {
                var loopFailure = new MpvException(
                    "The mpv event loop stopped before the pending command completed.",
                    exception);
                CancelPendingCommands(loopFailure);

                if (_handle.Handle == handle.Handle)
                {
                    _isShutdown = true;
                    _ = Task.Run(() => ReleaseHandleAfterShutdownAsync(handle));
                    FailEventLoop(loopFailure);
                }
            }
        }, CancellationToken.None);
    }

    private Guid _closedSessionId;
    private void FailEventLoop(Exception error)
    {
        Trace.TraceError("libmpv video event loop: {0}", error);
        lock (_fileLoadLock) _fileLoadedCompletion?.TrySetException(error);
        UpdatePlaybackState(state => state with { Status = VideoPlaybackStatus.Failed, ErrorMessage = error.Message });
    }

    private void RefreshPlaybackStateAfterOverflow(MpvHandle handle)
    {
        UpdatePlaybackState(state => state with
        {
            Position = TryGetPropertyDouble(handle, "time-pos", out var position) ? position : state.Position,
            Duration = TryGetPropertyDouble(handle, "duration", out var duration) ? duration : state.Duration,
            IsSeekable = TryGetPropertyFlag(handle, "seekable", out var seekable) && seekable,
            Volume = TryGetPropertyDouble(handle, "volume", out var volume) ? volume : state.Volume,
            Speed = TryGetPropertyDouble(handle, "speed", out var speed) ? speed : state.Speed,
            IsMuted = TryGetPropertyFlag(handle, "mute", out var mute) && mute,
            IsPaused = UserPaused(handle, state.IsPaused),
            AudioDelay = TryGetPropertyDouble(handle, "audio-delay", out var audioDelay) ? audioDelay : state.AudioDelay,
            SubtitleDelay = TryGetPropertyDouble(handle, "sub-delay", out var subtitleDelay) ? subtitleDelay : state.SubtitleDelay,
            ActiveHardwareDecoder = TryGetPropertyString(handle, "hwdec-current", out var decoder) ? decoder : state.ActiveHardwareDecoder
        });
        RefreshPlaylistStateFromNative();
        UpdateChapters(ReadChapters(handle));
        RefreshVideoSignal(handle);
        TryNotifyDisplaySwapChainChanged(handle);
        if (TryGetPropertyInt64(handle, "track-list/count", out var tracks) && tracks > 0 &&
            TryGetPropertyString(handle, "path", out var path) && (_network != null || path == _currentFilePath)) MarkCurrentFileLoaded();
        if (TryGetPropertyFlag(handle, "eof-reached", out var eof) && eof) RaisePlaybackEndedOnce();
    }
    private void PublishClosed(VideoPlaybackState state)
    {
        lock (_playbackStateLock)
        {
            if (state.SessionId == Guid.Empty || _closedSessionId == state.SessionId) return;
            _closedSessionId = state.SessionId;
        }
        RaiseEventSafely(PlaybackClosed, new VideoPlaybackClosedEventArgs(state));
    }

    private void HandleEndFile(MpvEvent mpvEvent)
    {
        if (mpvEvent.Data == IntPtr.Zero)
        {
            return;
        }

        var endFile = Marshal.PtrToStructure<MpvEventEndFile>(mpvEvent.Data);
        if (endFile.Reason == MpvEndFileReason.Error)
        {
            var error = new MpvException("mpv media loading or playback failed", endFile.Error);
            lock (_fileLoadLock)
            {
                _isCurrentFileLoaded = false;
                _fileLoadedCompletion?.TrySetException(error);
            }
            UpdatePlaybackState(state => state with { Status = VideoPlaybackStatus.Failed, IsPaused = true, IsSeekable = false, ErrorMessage = error.Message });
            return;
        }
        if (endFile.Reason == MpvEndFileReason.Stop)
        {
            CancelPendingFileLoad();
            UpdatePlaybackState(state => state with { Status = VideoPlaybackStatus.Stopped, IsPaused = true });
        }
        if (endFile.Reason == MpvEndFileReason.Eof)
        {
            var endedBeforeLoad = false;
            lock (_fileLoadLock)
            {
                if (!_isCurrentFileLoaded)
                {
                    _fileLoadedCompletion?.TrySetException(new InvalidOperationException("Media ended before loading completed."));
                    endedBeforeLoad = true;
                }
            }
            if (endedBeforeLoad)
            {
                UpdatePlaybackState(state => state with { Status = VideoPlaybackStatus.Failed, IsPaused = true, IsSeekable = false,
                    ErrorMessage = "Media ended before loading completed." });
                return;
            }
            RaisePlaybackEndedOnce();
        }

        if (endFile.Reason == MpvEndFileReason.Quit)
        {
            PublishClosed(GetPlaybackStateAsync().GetAwaiter().GetResult());
        }
    }

    private void HandleObservedPropertyChange(MpvEvent mpvEvent)
    {
        if (mpvEvent.ReplyUserdata == CaptionObservation)
        {
            QueueCaptionRefresh();
            return;
        }
        if (mpvEvent.ReplyUserdata >= NetworkObservation &&
            mpvEvent.ReplyUserdata < NetworkObservation + (ulong)NetworkMedia.Properties.Length)
        {
            if (_network is not { } source || !_isCurrentFileLoaded) return;
            var now = Environment.TickCount64;
            if (mpvEvent.ReplyUserdata != NetworkObservation && now - _networkUpdatedAt < 200) return;
            _networkUpdatedAt = now;
            TryGetPropertyDouble(_handle, "duration", out var duration);
            var network = source.Read(NetworkProperty, duration);
            VideoPlaybackState prior;
            lock (_playbackStateLock) prior = _playbackState;
            if (network.NeedsBufferUpdate(prior.Network, prior.Position)) network.AdjustBuffer(_handle, prior.Position);
            var seekable = TryGetPropertyFlag(_handle, "seekable", out var flag) && flag;
            UpdatePlaybackState(state => state with { Network = network, IsSeekable = seekable });
            return;
        }
        if (mpvEvent.Data == IntPtr.Zero)
        {
            return;
        }

        var eventProperty = Marshal.PtrToStructure<MpvEventProperty>(mpvEvent.Data);
        if (eventProperty.Data == IntPtr.Zero)
        {
            return;
        }

        switch (mpvEvent.ReplyUserdata)
        {
            case HardwareDecodingObservationId:
                var requested = Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(eventProperty.Data));
                UpdatePlaybackState(state => state with { HardwareDecoding = requested == "no" ? HardwareDecodingMode.Software : HardwareDecodingMode.Auto });
                break;
            case ActiveDecoderObservationId:
                var decoder = Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(eventProperty.Data));
                UpdatePlaybackState(state => state with { ActiveHardwareDecoder = decoder });
                break;
            case AudioDelayObservationId:
                if (TryReadDouble(eventProperty, out var audioDelay)) UpdatePlaybackState(state => state with { AudioDelay = audioDelay });
                break;
            case SubtitleDelayObservationId:
                if (TryReadDouble(eventProperty, out var subtitleDelay)) UpdatePlaybackState(state => state with { SubtitleDelay = subtitleDelay });
                break;
            case FullscreenObservationId:
                if (TryReadFlag(eventProperty, out var isFullscreen))
                {
                    RaiseEventSafely(
                        WindowStateChanged,
                        new VideoWindowStateChangedEventArgs(isFullscreen: isFullscreen) { SessionId = _sessionId });
                }

                break;
            case AlwaysOnTopObservationId:
                if (TryReadFlag(eventProperty, out var isAlwaysOnTop))
                {
                    RaiseEventSafely(
                        WindowStateChanged,
                        new VideoWindowStateChangedEventArgs(isAlwaysOnTop: isAlwaysOnTop) { SessionId = _sessionId });
                }

                break;
            case PauseObservationId:
                if (TryReadFlag(eventProperty, out var isPaused))
                {
                    // The queued event can predate a newer pause/resume command.
                    if (_displayPause == null)
                        PublishPause(TryGetPropertyFlag(_handle, "pause", out var currentPause) ? currentPause : isPaused);
                }

                break;
            case TimePositionObservationId:
                if (TryReadDouble(eventProperty, out var position))
                {
                    UpdatePlaybackState(state => state with { Position = Math.Max(0, position) });
                }

                break;
            case DurationObservationId:
                if (TryReadDouble(eventProperty, out var duration))
                {
                    UpdatePlaybackState(state => state with { Duration = Math.Max(0, duration) });
                }

                break;
            case VolumeObservationId:
                if (TryReadDouble(eventProperty, out var volume))
                {
                    UpdatePlaybackState(state => state with { Volume = Math.Clamp(volume, 0, 100) });
                }

                break;
            case MuteObservationId:
                if (TryReadFlag(eventProperty, out var isMuted))
                {
                    UpdatePlaybackState(state => state with { IsMuted = isMuted });
                }

                break;
            case SpeedObservationId:
                if (TryReadDouble(eventProperty, out var speed))
                {
                    UpdatePlaybackState(state => state with { Speed = Math.Max(0.01, speed) });
                }

                break;
            case SeekableObservationId:
                if (TryReadFlag(eventProperty, out var isSeekable))
                {
                    UpdatePlaybackState(state => state with { IsSeekable = isSeekable });
                }

                break;
            case PlaylistPositionObservationId:
                if (TryReadInt64(eventProperty, out var playlistPosition))
                {
                    UpdatePlaybackState(state => state with { PlaylistPosition = playlistPosition });
                }

                break;
            case PlaylistCountObservationId:
                if (TryReadInt64(eventProperty, out var playlistCount))
                {
                    UpdatePlaybackState(state => state with { PlaylistCount = Math.Max(0, playlistCount) });
                }

                break;
            case EofReachedObservationId:
                if (TryReadFlag(eventProperty, out var hasReachedEnd) && hasReachedEnd)
                {
                    RaisePlaybackEndedOnce();
                }

                break;
        }
    }

    private void RaisePlaybackEndedOnce()
    {
        if (!_isCurrentFileLoaded || _hasRaisedPlaybackEndedForCurrentFile ||
            string.IsNullOrWhiteSpace(_currentFilePath))
        {
            return;
        }

        _hasRaisedPlaybackEndedForCurrentFile = true;
        VideoPlaybackState last;
        lock (_playbackStateLock) last = _playbackState;
        if (_network != null && last.Network?.IsInterrupted(last.Position, last.Duration) == true)
        {
            UpdatePlaybackState(state => state with { Status = VideoPlaybackStatus.Failed, IsPaused = true,
                IsSeekable = false, ErrorMessage = "Stream interrupted." });
            return;
        }
        UpdatePlaybackState(state => state with { Status = VideoPlaybackStatus.Stopped });
        RaiseEventSafely(
            PlaybackEnded,
            new VideoPlaybackEndedEventArgs(_currentFilePath, _sessionId));
    }

    private void ResetPlaybackStateForNewFile()
    {
        UpdateChapters(Array.Empty<VideoChapterInfo>());
        UpdatePlaybackState(state => state with
        {
            IsPaused = _startPaused,
            Network = _network?.Connecting,
            Status = VideoPlaybackStatus.Loading,
            Position = 0,
            Duration = 0,
            IsSeekable = false,
            PlaylistPosition = -1,
            PlaylistCount = 0,
            ErrorMessage = null
        });
    }

    private void ResetPlaybackStateForFileTransition()
    {
        UpdateChapters(Array.Empty<VideoChapterInfo>());
        UpdatePlaybackState(state => state with
        {
            Position = 0,
            Network = _network?.Connecting,
            Status = VideoPlaybackStatus.Loading,
            Duration = 0,
            IsSeekable = false,
            ErrorMessage = null
        });
    }

    private void UpdatePlaybackState(Func<VideoPlaybackState, VideoPlaybackState> update)
    {
        VideoPlaybackState updatedState;
        lock (_playbackStateLock)
        {
            updatedState = update(_playbackState) with { SessionId = _sessionId };
            if (_network == null && updatedState.Network != null) updatedState = updatedState with { Network = null };
            if (_network != null && (updatedState.Duration <= 0 || updatedState.Network?.Live == true))
                updatedState = updatedState with { IsSeekable = false };
            if (updatedState == _playbackState)
            {
                return;
            }

            _playbackState = updatedState;
        }

        RaiseEventSafely(PlaybackStateChanged, new VideoPlaybackStateChangedEventArgs(updatedState));
    }

    private static bool TryReadFlag(MpvEventProperty eventProperty, out bool value)
    {
        if (eventProperty.Format == MpvFormat.Flag && eventProperty.Data != IntPtr.Zero)
        {
            value = Marshal.ReadInt32(eventProperty.Data) != 0;
            return true;
        }

        value = false;
        return false;
    }

    private static bool TryReadDouble(MpvEventProperty eventProperty, out double value)
    {
        if (eventProperty.Format == MpvFormat.Double && eventProperty.Data != IntPtr.Zero)
        {
            value = Marshal.PtrToStructure<double>(eventProperty.Data);
            return !double.IsNaN(value);
        }

        value = 0;
        return false;
    }

    private static bool TryReadInt64(MpvEventProperty eventProperty, out long value)
    {
        if (eventProperty.Format == MpvFormat.Int64 && eventProperty.Data != IntPtr.Zero)
        {
            value = Marshal.ReadInt64(eventProperty.Data);
            return true;
        }

        value = 0;
        return false;
    }

    private void RaiseEventSafely(EventHandler? eventHandler, EventArgs eventArgs)
    {
        if (eventHandler is null)
        {
            return;
        }

        foreach (EventHandler handler in eventHandler.GetInvocationList())
        {
            try
            {
                handler(this, eventArgs);
            }
            catch
            {
                // A UI subscriber must not terminate libmpv's event loop.
            }
        }
    }

    private void RaiseEventSafely<TEventArgs>(EventHandler<TEventArgs>? eventHandler, TEventArgs eventArgs)
        where TEventArgs : EventArgs
    {
        if (eventHandler is null)
        {
            return;
        }

        foreach (EventHandler<TEventArgs> handler in eventHandler.GetInvocationList())
        {
            try
            {
                handler(this, eventArgs);
            }
            catch
            {
                // A UI subscriber must not terminate libmpv's event loop.
            }
        }
    }

    private void StopEventLoop()
    {
        var cancellation = _eventLoopCancellation;
        var eventLoopTask = _eventLoopTask;

        _eventLoopCancellation = null;
        _eventLoopTask = null;

        if (cancellation is null)
        {
            return;
        }

        try
        {
            cancellation.Cancel();

            if (_eventLoopHandle.Handle != IntPtr.Zero)
            {
                try
                {
                    MpvNative.MpvWakeup(_eventLoopHandle);
                }
                catch (DllNotFoundException)
                {
                }
                catch (EntryPointNotFoundException)
                {
                }
            }

            if (eventLoopTask is not null)
            {
                try
                {
                    // libmpv forbids destroying a context while another thread is using it.
                    // Cancellation plus mpv_wakeup makes mpv_wait_event return immediately;
                    // wait for the loop to finish instead of destroying after an arbitrary timeout.
                    eventLoopTask.GetAwaiter().GetResult();
                }
                catch (OperationCanceledException)
                {
                }
                catch
                {
                    // The loop is no longer running, so native cleanup can safely continue.
                }
            }
        }
        finally
        {
            cancellation.Dispose();
        }
    }
}
