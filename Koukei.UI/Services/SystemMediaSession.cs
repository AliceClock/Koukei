using System;
using System.Linq;
using System.Threading.Tasks;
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
    private Guid? _metadataId;
    private (string Title, string? Artist, string? Album, string? Artwork)? _metadataStamp;
    private readonly object _dispatchLock = new();
    private PlaybackSnapshot? _pendingSnapshot;
    private bool _updateQueued;
    private DateTimeOffset _lastTimeline;
    private double _lastPosition;
    private MediaPlaybackStatus _lastStatus;
    private bool _disposed;
    private byte[]? _metadataAlbumArt;
    private InMemoryRandomAccessStream? _artworkStream;
    private int _artworkGeneration;

    public SystemMediaSession(IntPtr hwnd, DispatcherQueue dispatcher, PlaybackCoordinator playback, AudioPlayerSession audio)
    {
        _dispatcher = dispatcher; _playback = playback; _audio = audio;
        _controls = SystemMediaTransportControlsInterop.GetForWindow(hwnd);
        _controls.IsPlayEnabled = _controls.IsPauseEnabled = _controls.IsStopEnabled = true;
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

    private void Dispatch(Func<Task> operation)
    {
        if (_disposed) return;
        _dispatcher.TryEnqueue(async () =>
        {
            if (_disposed) return;
            try { await operation(); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { ReportError(ex); }
        });
    }

    private void ButtonPressed(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs e)
    {
        var id = _playback.Snapshot.SessionId;
        Dispatch(() => e.Button switch
        {
            SystemMediaTransportControlsButton.Play => _playback.SetPausedAsync(false, id),
            SystemMediaTransportControlsButton.Pause => _playback.SetPausedAsync(true, id),
            SystemMediaTransportControlsButton.Stop => _playback.StopAllAsync(),
            SystemMediaTransportControlsButton.Previous => _playback.PlayPreviousAsync(activationIntent: PlayerActivationIntent.BackgroundContinuation),
            SystemMediaTransportControlsButton.Next => _playback.PlayNextAsync(activationIntent: PlayerActivationIntent.BackgroundContinuation),
            _ => Task.CompletedTask
        });
    }
    private void PositionRequested(SystemMediaTransportControls sender, PlaybackPositionChangeRequestedEventArgs e)
    { var id = _playback.Snapshot.SessionId; Dispatch(() => _playback.SeekAbsoluteAsync(e.RequestedPlaybackPosition.TotalSeconds, id)); }
    private void RateRequested(SystemMediaTransportControls sender, PlaybackRateChangeRequestedEventArgs e)
    { var id = _playback.Snapshot.SessionId; Dispatch(() => _playback.SetSpeedAsync(e.RequestedPlaybackRate, id)); }
    private void ShuffleRequested(SystemMediaTransportControls sender, ShuffleEnabledChangeRequestedEventArgs e)
    { Dispatch(() => { _playback.IsShuffleEnabled = e.RequestedShuffleEnabled; return Task.CompletedTask; }); }
    private void RepeatRequested(SystemMediaTransportControls sender, AutoRepeatModeChangeRequestedEventArgs e)
    { Dispatch(() => { _playback.RepeatMode = e.RequestedAutoRepeatMode switch { MediaPlaybackAutoRepeatMode.Track => AudioRepeatMode.One, MediaPlaybackAutoRepeatMode.List => AudioRepeatMode.All, _ => AudioRepeatMode.Off }; return Task.CompletedTask; }); }
    private void OptionsChanged(object? sender, EventArgs e) => SnapshotChanged(sender, new(_playback.Snapshot));
    private void SnapshotChanged(object? sender, PlaybackSnapshotChangedEventArgs e)
    {
        lock (_dispatchLock) { if (_disposed) return; _pendingSnapshot = e.Snapshot; if (_updateQueued) return; _updateQueued = true; }
        if (!_dispatcher.TryEnqueue(() =>
        {
            PlaybackSnapshot? snapshot;
            lock (_dispatchLock) { snapshot = _pendingSnapshot; _pendingSnapshot = null; _updateQueued = false; }
            if (_disposed || snapshot is null) return;
            try { Update(snapshot); } catch (Exception ex) { ReportError(ex); }
        })) lock (_dispatchLock) { _pendingSnapshot = null; _updateQueued = false; }
    }

    private void Update(PlaybackSnapshot state)
    {
        var item = state.Queue.FirstOrDefault(x => x.QueueEntryId == state.QueueEntryId);
        var status = state.Audio?.Status switch
        {
            AudioPlaybackStatus.Playing => MediaPlaybackStatus.Playing,
            AudioPlaybackStatus.Paused => MediaPlaybackStatus.Paused,
            _ => state.Video?.Status switch { VideoPlaybackStatus.Playing => MediaPlaybackStatus.Playing, VideoPlaybackStatus.Paused => MediaPlaybackStatus.Paused, _ => MediaPlaybackStatus.Stopped }
        };
        _controls.IsEnabled = item is not null;
        _controls.PlaybackStatus = status;
        _controls.IsPreviousEnabled = state.CanPlayPrevious;
        _controls.IsNextEnabled = state.CanPlayNext;
        _controls.PlaybackRate = state.Audio?.Speed ?? state.Video?.Speed ?? 1;
        _controls.ShuffleEnabled = _playback.IsShuffleEnabled;
        _controls.AutoRepeatMode = _playback.RepeatMode switch { AudioRepeatMode.One => MediaPlaybackAutoRepeatMode.Track, AudioRepeatMode.All => MediaPlaybackAutoRepeatMode.List, _ => MediaPlaybackAutoRepeatMode.None };
        var audioMetadata = state.Audio is not null && _audio.State.SessionId == state.SessionId ? _audio.Metadata : null;
        (string Title, string? Artist, string? Album, string? Artwork)? metadata = item is null ? null :
            (audioMetadata?.Title ?? item.Title, audioMetadata?.Artist ?? item.Artist, audioMetadata?.Album ?? item.Album, item.ThumbnailPath);
        if (_metadataId != state.QueueEntryId || metadata != _metadataStamp || !ReferenceEquals(_metadataAlbumArt, audioMetadata?.AlbumArt))
        {
            var artworkGeneration = ++_artworkGeneration;
            _metadataAlbumArt = audioMetadata?.AlbumArt;
            _metadataId = state.QueueEntryId;
            _metadataStamp = metadata;
            var updater = _controls.DisplayUpdater;
            updater.ClearAll();
            if (item is not null)
            {
                updater.Type = state.Audio is not null ? MediaPlaybackType.Music : MediaPlaybackType.Video;
                if (state.Audio is not null) { updater.MusicProperties.Title = metadata!.Value.Title; updater.MusicProperties.Artist = metadata.Value.Artist ?? ""; updater.MusicProperties.AlbumTitle = metadata.Value.Album ?? ""; }
                else updater.VideoProperties.Title = item.Title;
                if (item.ThumbnailPath is { } path && System.IO.File.Exists(path))
                    updater.Thumbnail = RandomAccessStreamReference.CreateFromUri(new Uri(System.IO.Path.GetFullPath(path)));
            }
            updater.Update();
            _artworkStream?.Dispose(); _artworkStream = null;
            if (item?.ThumbnailPath is not { } thumbnail || !System.IO.File.Exists(thumbnail))
                if (_metadataAlbumArt is { Length: > 0 } art) _ = UpdateEmbeddedArtworkAsync(art, artworkGeneration);
            _lastTimeline = default;
        }
        var rawPosition = state.Audio?.Position ?? state.Video?.Position ?? 0;
        var rawDuration = state.Audio?.Duration ?? state.Video?.Duration ?? 0;
        var position = double.IsFinite(rawPosition) ? Math.Max(0, rawPosition) : 0;
        var duration = double.IsFinite(rawDuration) ? Math.Max(position, rawDuration) : position;
        var elapsed = DateTimeOffset.UtcNow - _lastTimeline;
        var expectedPosition = _lastPosition + (_lastStatus == MediaPlaybackStatus.Playing ? elapsed.TotalSeconds * _controls.PlaybackRate : 0);
        if (status != _lastStatus || Math.Abs(position - expectedPosition) > 1 || elapsed >= TimeSpan.FromSeconds(5))
        {
            _controls.UpdateTimelineProperties(new SystemMediaTransportControlsTimelineProperties { StartTime = TimeSpan.Zero, MinSeekTime = TimeSpan.Zero, Position = TimeSpan.FromSeconds(position), MaxSeekTime = TimeSpan.FromSeconds(duration), EndTime = TimeSpan.FromSeconds(duration) });
            _lastTimeline = DateTimeOffset.UtcNow; _lastPosition = position; _lastStatus = status;
        }
    }

    private async Task UpdateEmbeddedArtworkAsync(byte[] art, int generation)
    {
        var stream = new InMemoryRandomAccessStream();
        try
        {
            using (var writer = new DataWriter(stream))
            {
                writer.WriteBytes(art);
                await writer.StoreAsync();
                writer.DetachStream();
            }
            if (_disposed || generation != _artworkGeneration) return;
            stream.Seek(0);
            _controls.DisplayUpdater.Thumbnail = RandomAccessStreamReference.CreateFromStream(stream);
            _controls.DisplayUpdater.Update();
            _artworkStream = stream;
        }
        catch (Exception ex) { if (!_disposed) ReportError(ex); }
        finally { if (!ReferenceEquals(_artworkStream, stream)) stream.Dispose(); }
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
        if (_playback.Snapshot.Video is null || !PlayerWindow.ReportPlaybackError(error)) _audio.ReportError(error);
    }
}
