using Koukei.Audio;
using Koukei.Mpv;
using Koukei.Video;

namespace Koukei.Application.Playback;

internal sealed partial class PlaybackQueueState
{
    internal PlaybackQueueEntry RefreshStream(NetworkMedia source)
    {
        var item = Current!;
        _version++;
        return _entries[CurrentIndex] = item with
        {
            Network = source, FilePath = source.Key, Title = source.ExplicitTitle ?? item.Title,
            PlaybackPosition = null
        };
    }
}

public sealed partial class PlaybackCoordinator
{
    internal PlaybackQueueEntry? StreamEntry
    {
        get { lock (_queueLock) return _queue.Current is { Network: not null } entry ? entry : null; }
    }

    private (Guid Id, VideoPlaybackState? Video, AudioPlaybackState? Audio)? _lastStream;
    private Guid _subtitleEntry;
    private string? _initialStreamSubtitle;
    private readonly List<string> _streamSubtitles = [];

    private void RememberStream()
    {
        if (_queue.Current is not { Network: not null } current) return;
        if (_videoSnapshot is { Status: VideoPlaybackStatus.Playing or VideoPlaybackStatus.Paused, Position: > 0 } ||
            _audioSnapshot is { Status: AudioPlaybackStatus.Playing or AudioPlaybackStatus.Paused, Position: > 0 })
            _lastStream = (current.QueueEntryId, _videoSnapshot, _audioSnapshot);
    }

    internal async Task<bool> RefreshStreamAsync(PlaybackQueueEntry expected, Guid session, NetworkMedia? replacement,
        CancellationToken token, double? stalledPosition = null)
    {
        await _playbackGate.WaitAsync(token);
        try
        {
            PlaybackSnapshot state;
            PlaybackQueueEntry item;
            ActivationRequest activation;
            lock (_queueLock)
            {
                state = Snapshot;
                if (_closingSession || _suspended || _pendingActivation != null || state.SessionId != session ||
                    _queue.Current is not { Network: not null } current || current.QueueEntryId != expected.QueueEntryId ||
                    current.RequestId != expected.RequestId || current.Network != expected.Network) return false;
                if (stalledPosition.HasValue && (state.Video?.Position ?? state.Audio?.Position) != stalledPosition) return false;
                item = current;
                activation = BeginActivation(token);
            }
            using var request = activation;
            var failed = state.Video?.Status == VideoPlaybackStatus.Failed || state.Audio?.Status == AudioPlaybackStatus.Failed;
            IReadOnlyList<VideoTrackInfo> tracks = [];
            if (state.Video != null)
            {
                // A truncated stream may still have a loaded final frame and
                // usable manual track selections. A failed open has neither.
                try { tracks = await _videoPlaybackService.GetTracksAsync(request.Token); }
                catch (Exception ex) when (failed && ex is MpvException or InvalidOperationException) { }
            }
            lock (_queueLock)
            {
                request.Token.ThrowIfCancellationRequested();
                if (stalledPosition.HasValue && !failed &&
                    (_videoSnapshot?.Network ?? _audioSnapshot?.Network)?.Buffering != true) return false;
                if (failed && _lastStream is { } last && last.Id == item.QueueEntryId)
                    state = state with { Video = last.Video, Audio = last.Audio };
                if (replacement != null)
                {
                    replacement.InheritPresentation(item.Network!);
                    item = _queue.RefreshStream(replacement);
                    if (replacement.HasSubtitle && !replacement.InheritsSubtitle)
                    {
                        _initialStreamSubtitle = null;
                        tracks = tracks.Where(t => t.Type != VideoTrackType.Subtitle).ToArray();
                    }
                }
                InvalidateActivePlaybackNoLock();
            }
            var recovery = new RecoverySnapshot(item, state.Audio, state.Video,
                state.Audio?.Status == AudioPlaybackStatus.Paused || state.Video?.Status == VideoPlaybackStatus.Paused,
                state.Audio?.Position > 0 || state.Video?.Position > 0, _activationGeneration, tracks,
                (_videoPlaybackService as ISubtitlePresentation)?.CurrentDisplay,
                (_videoPlaybackService as MpvVideoPlaybackService)?.Transform);
            RaisePlaybackQueueChanged();
            await ActivateItemAsync(item, PlayerActivationIntent.BackgroundContinuation, request.Token, recovery);
            return true;
        }
        finally { _playbackGate.Release(); }
    }

    private async Task<string> FetchSubtitleAsync(Guid entry, NetworkMedia source, Uri? address, CancellationToken token)
    {
        var (bytes, extension) = await source.SubtitleAsync(token, address);
        return await SaveSubtitleAsync(entry, bytes, extension, token);
    }

    // Keep the path stable for the existing encoding, styling and resume logic.
    private async Task<string> SaveSubtitleAsync(Guid entry, byte[] bytes, string extension, CancellationToken token)
    {
        var path = Path.Combine(Path.GetTempPath(), $"Koukei-{Guid.NewGuid():N}{extension}");
        _subtitleEntry = entry;
        _streamSubtitles.Add(path);
        await File.WriteAllBytesAsync(path, bytes, token);
        return path;
    }

    internal async Task AddStreamSubtitleAsync(Guid session, string url, CancellationToken token = default)
    {
        if (!NetworkMedia.TryAddress(url, out var uri)) throw new StreamException(StreamFailure.Subtitle);
        var snapshot = Snapshot;
        if (session == Guid.Empty || snapshot.SessionId != session || snapshot.QueueEntryId is not { } id) return;
        var source = StreamEntry?.Network ?? new NetworkMedia(url);
        var (bytes, extension) = await source.SubtitleAsync(token, uri);
        await _playbackGate.WaitAsync(token);
        try
        {
            if (_activeVideoSessionId != session || _queue.Current?.QueueEntryId != id) return;
            var path = await SaveSubtitleAsync(id, bytes, extension, token);
            await _videoPlaybackService.AddSubtitleTrackAsync(path, select: true, token);
        }
        finally { _playbackGate.Release(); }
    }

    internal void ClearStreamSubtitles()
    {
        foreach (var file in _streamSubtitles)
        {
            try { File.Delete(file); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        _streamSubtitles.Clear();
        _initialStreamSubtitle = null;
        _subtitleEntry = Guid.Empty;
    }
}
