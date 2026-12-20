using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Koukei.Application.Models;
using Koukei.Application.Playback;
using Koukei.Audio;
using Koukei.Video;
using Microsoft.UI.Dispatching;
using Windows.Media;
using Windows.Storage.Streams;

namespace Koukei.UI.Services;

/// <summary>One application-owned SMTC session, bound to the main window.</summary>
internal sealed class SystemMediaSession : IDisposable
{
    private readonly PlaybackCoordinator _playback;
    private readonly AudioPlayerSession _audio;
    private readonly DispatcherQueue _dispatcher;
    private readonly SystemMediaTransportControls _controls;
    private NowPlayingDetails? _metadata;
    private readonly object _dispatchLock = new();
    private bool _updateQueued;
    private long _lastTimeline;
    private Guid _lastSession;
    private double _lastDuration;
    private double _lastRate;
    private bool _lastSeekable;
    private double _lastPosition;
    private MediaPlaybackStatus _lastStatus;
    private bool _disposed;
    private IRandomAccessStream? _artworkStream;
    private int _artworkGeneration;

    private bool _hideDetails;
    internal event Action<bool, bool, bool, bool>? TransportChanged;
    internal void ShellTransport(int command)
    {
        Dispatch(id => command switch
        {
            2 when _playback.CanPlayPrevious => _playback.PlayPreviousAsync(activationIntent: PlayerActivationIntent.BackgroundContinuation),
            3 => _playback.SetPausedAsync(_controls.PlaybackStatus == MediaPlaybackStatus.Playing, id),
            4 when _playback.CanPlayNext => _playback.PlayNextAsync(activationIntent: PlayerActivationIntent.BackgroundContinuation),
            _ => Task.CompletedTask
        });
    }


    public void SetPrivacy(bool hide)
    {
        if (_hideDetails == hide) return;
        _hideDetails = hide;
        QueueUpdate();
    }

    public SystemMediaSession(IntPtr hwnd, DispatcherQueue dispatcher, PlaybackCoordinator playback, AudioPlayerSession audio, bool hideDetails)
    {
        _hideDetails = hideDetails;
        _dispatcher = dispatcher; _playback = playback; _audio = audio;
        _controls = SystemMediaTransportControlsInterop.GetForWindow(hwnd);
        _controls.ButtonPressed += ButtonPressed;
        _controls.PlaybackPositionChangeRequested += PositionRequested;
        _controls.PlaybackRateChangeRequested += RateRequested;
        _controls.ShuffleEnabledChangeRequested += ShuffleRequested;
        _controls.AutoRepeatModeChangeRequested += RepeatRequested;
        playback.SnapshotChanged += SnapshotChanged;
        playback.AudioPlaybackOptionsChanged += OptionsChanged;
        audio.MediaChanged += OptionsChanged;
        Update(playback.Snapshot);
    }

    private void Dispatch(Func<Guid, Task> operation)
    {
        if (_disposed) return;
        var session = _playback.Snapshot.SessionId;
        _dispatcher.TryEnqueue(async () =>
        {
            if (_disposed || _playback.Snapshot is not { QueueEntryId: not null } state || state.SessionId != session) return;
            try { await operation(session); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { ReportError(ex); }
        });
    }

    private void ButtonPressed(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs e)
    {
        var button = e.Button;
        Dispatch(id => button switch
        {
            SystemMediaTransportControlsButton.Play => _playback.SetPausedAsync(false, id),
            SystemMediaTransportControlsButton.Pause => _playback.SetPausedAsync(true, id),
            SystemMediaTransportControlsButton.Stop => _playback.StopAllAsync(),
            SystemMediaTransportControlsButton.Previous when _playback.CanPlayPrevious => _playback.PlayPreviousAsync(activationIntent: PlayerActivationIntent.BackgroundContinuation),
            SystemMediaTransportControlsButton.Next when _playback.CanPlayNext => _playback.PlayNextAsync(activationIntent: PlayerActivationIntent.BackgroundContinuation),
            _ => Task.CompletedTask
        });
    }
    private void PositionRequested(SystemMediaTransportControls sender, PlaybackPositionChangeRequestedEventArgs e)
    {
        var seconds = e.RequestedPlaybackPosition.TotalSeconds;
        Dispatch(id => _playback.SeekAbsoluteAsync(Math.Max(0, seconds), id));
    }

    private void RateRequested(SystemMediaTransportControls sender, PlaybackRateChangeRequestedEventArgs e)
    {
        var speed = e.RequestedPlaybackRate;
        if (speed is >= .25 and <= 4) Dispatch(id => _playback.SetSpeedAsync(speed, id));
    }

    private void ShuffleRequested(SystemMediaTransportControls sender, ShuffleEnabledChangeRequestedEventArgs e)
    {
        var enabled = e.RequestedShuffleEnabled;
        Dispatch(_ => { _playback.IsShuffleEnabled = enabled; return Task.CompletedTask; });
    }

    private void RepeatRequested(SystemMediaTransportControls sender, AutoRepeatModeChangeRequestedEventArgs e)
    {
        var mode = e.RequestedAutoRepeatMode switch
        {
            MediaPlaybackAutoRepeatMode.Track => AudioRepeatMode.One,
            MediaPlaybackAutoRepeatMode.List => AudioRepeatMode.All,
            _ => AudioRepeatMode.Off
        };
        Dispatch(_ => { _playback.RepeatMode = mode; return Task.CompletedTask; });
    }

    private void OptionsChanged(object? sender, EventArgs e) => QueueUpdate();
    private void SnapshotChanged(object? sender, PlaybackSnapshotChangedEventArgs e) => QueueUpdate();

    private void QueueUpdate()
    {
        lock (_dispatchLock)
        {
            if (_disposed || _updateQueued) return;
            _updateQueued = true;
        }
        if (!_dispatcher.TryEnqueue(() =>
        {
            lock (_dispatchLock) _updateQueued = false;
            if (_disposed) return;
            // Native events, queue edits and metadata can arrive on different threads.
            // Read the latest state once on the window thread instead of replaying stale events.
            try { Update(_playback.Snapshot); }
            catch (Exception ex) { ReportError(ex); }
        })) lock (_dispatchLock) _updateQueued = false;
    }

    private void Update(PlaybackSnapshot state)
    {
        var details = NowPlayingDetails.From(state, _audio);
        if (_hideDetails && details is { } original)
            details = new(original.Entry, original.Kind, "Koukei", null, null, null, null);
        var active = details.HasValue;
        var status = state.Audio?.Status switch
        {
            AudioPlaybackStatus.Playing => MediaPlaybackStatus.Playing,
            AudioPlaybackStatus.Paused => MediaPlaybackStatus.Paused,
            AudioPlaybackStatus.Loading => MediaPlaybackStatus.Changing,
            _ => state.Video?.Status switch
            {
                VideoPlaybackStatus.Playing => MediaPlaybackStatus.Playing,
                VideoPlaybackStatus.Paused => MediaPlaybackStatus.Paused,
                VideoPlaybackStatus.Loading => MediaPlaybackStatus.Changing,
                _ => MediaPlaybackStatus.Stopped
            }
        };
        var canPlay = active && status != MediaPlaybackStatus.Changing;
        var canPause = active && status is MediaPlaybackStatus.Playing or MediaPlaybackStatus.Paused;
        TransportChanged?.Invoke(state.CanPlayPrevious, canPlay, status == MediaPlaybackStatus.Playing, state.CanPlayNext);
        if (_controls.IsEnabled != active) _controls.IsEnabled = active;
        if (_controls.IsPlayEnabled != canPlay) _controls.IsPlayEnabled = canPlay;
        if (_controls.IsPauseEnabled != canPause) _controls.IsPauseEnabled = canPause;
        if (_controls.IsStopEnabled != active) _controls.IsStopEnabled = active;
        if (_controls.IsPreviousEnabled != state.CanPlayPrevious) _controls.IsPreviousEnabled = state.CanPlayPrevious;
        if (_controls.IsNextEnabled != state.CanPlayNext) _controls.IsNextEnabled = state.CanPlayNext;
        if (_controls.PlaybackStatus != status) _controls.PlaybackStatus = status;
        var rate = state.Audio?.Speed ?? state.Video?.Speed ?? 1;
        if (_controls.PlaybackRate != rate) _controls.PlaybackRate = rate;
        if (_controls.ShuffleEnabled != _playback.IsShuffleEnabled) _controls.ShuffleEnabled = _playback.IsShuffleEnabled;
        var repeat = _playback.RepeatMode switch
        {
            AudioRepeatMode.One => MediaPlaybackAutoRepeatMode.Track,
            AudioRepeatMode.All => MediaPlaybackAutoRepeatMode.List,
            _ => MediaPlaybackAutoRepeatMode.None
        };
        if (_controls.AutoRepeatMode != repeat) _controls.AutoRepeatMode = repeat;
        if (_metadata != details) UpdateMetadata(details);
        UpdateTimeline(state, status, rate, canPause);
    }

    private void UpdateTimeline(PlaybackSnapshot state, MediaPlaybackStatus status, double rate, bool canControl)
    {
        var rawDuration = state.Audio?.Duration ?? state.Video?.Duration ?? 0;
        var rawPosition = state.Audio?.Position ?? state.Video?.Position ?? 0;
        var duration = double.IsFinite(rawDuration) ? Math.Max(0, rawDuration) : 0;
        var position = double.IsFinite(rawPosition) ? Math.Clamp(rawPosition, 0, duration) : 0;
        var seekable = canControl && duration > 0 && (state.Audio?.IsSeekable ?? state.Video?.IsSeekable ?? false);
        var elapsed = Stopwatch.GetElapsedTime(_lastTimeline).TotalSeconds;
        var playing = _lastStatus == MediaPlaybackStatus.Playing;
        var expected = _lastPosition + (playing ? elapsed * _lastRate : 0);
        // Let Windows advance a playing clock. A paused clock must also receive sub-second seeks.
        if (_lastTimeline != 0 && state.SessionId == _lastSession && status == _lastStatus &&
            rate == _lastRate && seekable == _lastSeekable && duration == _lastDuration &&
            (playing ? elapsed < 5 && Math.Abs(position - expected) < .35 : position == _lastPosition)) return;

        var end = TimeSpan.FromSeconds(duration);
        _controls.UpdateTimelineProperties(new SystemMediaTransportControlsTimelineProperties
        {
            StartTime = TimeSpan.Zero, MinSeekTime = TimeSpan.Zero, Position = TimeSpan.FromSeconds(position),
            MaxSeekTime = seekable ? end : TimeSpan.Zero, EndTime = end
        });
        _lastTimeline = Stopwatch.GetTimestamp();
        _lastSession = state.SessionId;
        _lastPosition = position;
        _lastDuration = duration;
        _lastStatus = status;
        _lastRate = rate;
        _lastSeekable = seekable;
    }

    private void UpdateMetadata(NowPlayingDetails? details)
    {
        var generation = ++_artworkGeneration;
        var updater = _controls.DisplayUpdater;
        updater.ClearAll();
        if (details is { } item)
        {
            if (item.Kind == MediaLibraryItemKind.Audio)
            {
                updater.Type = MediaPlaybackType.Music;
                updater.MusicProperties.Title = item.Title;
                updater.MusicProperties.Artist = item.Artist ?? string.Empty;
                updater.MusicProperties.AlbumTitle = item.Album ?? string.Empty;
            }
            else
            {
                updater.Type = MediaPlaybackType.Video;
                updater.VideoProperties.Title = item.Title;
            }
        }
        updater.Update();
        _metadata = details;
        _lastTimeline = 0;
        _artworkStream?.Dispose();
        _artworkStream = null;
        if (details is { } media) _ = UpdateArtworkAsync(media, generation);
    }

    private async Task UpdateArtworkAsync(NowPlayingDetails media, int generation)
    {
        IRandomAccessStream? stream = null;
        try
        {
            if (media.ThumbnailPath is { } path && File.Exists(path))
            {
                var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(Path.GetFullPath(path));
                stream = await file.OpenReadAsync();
            }
            else if (media.AlbumArt is { Length: > 0 } bytes)
            {
                // Windows opens a clone of the published stream outside this process.
                stream = new InMemoryRandomAccessStream();
                using var writer = new DataWriter(stream.GetOutputStreamAt(0));
                writer.WriteBytes(bytes);
                await writer.StoreAsync();
                stream.Seek(0);
            }
            if (stream is null || _disposed || generation != _artworkGeneration) return;
            _controls.DisplayUpdater.Thumbnail = RandomAccessStreamReference.CreateFromStream(stream);
            _controls.DisplayUpdater.Update();
            _artworkStream = stream;
        }
        catch (Exception ex)
        {
            if (!_disposed && generation == _artworkGeneration)
                App.WriteStartupDiagnostic("System media artwork unavailable.", ex);
        }
        finally { if (!ReferenceEquals(_artworkStream, stream)) stream?.Dispose(); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _playback.SnapshotChanged -= SnapshotChanged;
        _playback.AudioPlaybackOptionsChanged -= OptionsChanged;
        _audio.MediaChanged -= OptionsChanged;
        _controls.IsEnabled = false;
        _controls.ButtonPressed -= ButtonPressed;
        _controls.PlaybackPositionChangeRequested -= PositionRequested;
        _controls.PlaybackRateChangeRequested -= RateRequested;
        _controls.ShuffleEnabledChangeRequested -= ShuffleRequested;
        _controls.AutoRepeatModeChangeRequested -= RepeatRequested;
        _controls.DisplayUpdater.ClearAll(); _controls.DisplayUpdater.Update();
        _artworkGeneration++;
        _artworkStream?.Dispose(); _artworkStream = null;
    }
    private void ReportError(Exception error)
    {
        if (_playback.Snapshot.Video is null || !VideoPlayerView.ReportPlaybackError(error)) _audio.ReportError(error);
    }
}
