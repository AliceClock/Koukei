using Koukei.Audio;
using Koukei.Application.Models;
using Koukei.Video;

namespace Koukei.Application.Playback;

public sealed partial class PlaybackCoordinator
{
    private sealed record RecoverySnapshot(PlaybackQueueEntry Item, AudioPlaybackState? Audio,
        VideoPlaybackState? Video, bool IsPaused, bool WasStarted, long Generation,
        IReadOnlyList<VideoTrackInfo> Tracks, VideoDisplayOptions? Display, VideoTransform? Transform);
    private RecoverySnapshot? _recovery;
    private bool _suspended;
    private (Guid? Media, Guid? Version, Guid? Part, string Path, Guid? Request)? _synchronizationKey;

    // The active snapshot is cleared on suspend. Only the saved, still-current
    // video should delay recovery while the Windows desktop is locked.
    internal bool HasPendingVideoRecovery
    {
        get { lock (_queueLock) return _suspended && _recovery?.Item.Kind == MediaLibraryItemKind.Video; }
    }

    public async Task SuspendAsync(CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        PlaybackSnapshot snapshot;
        PlaybackQueueEntry? item;
        lock (_queueLock)
        {
            if (_suspended) return;
            _suspended = true;
            snapshot = Snapshot;
            item = _queue.Current;
        }
        (_audioPlaybackService as IAudioPlaybackLifecycle)?.SetOutputRecoverySuspended(true);
        CancelActivation();
        var generation = Volatile.Read(ref _activationGeneration);
        await _playbackGate.WaitAsync(token);
        try
        {
            if (generation != Volatile.Read(ref _activationGeneration) || item is null) return;
            var audio = snapshot.Audio;
            var video = snapshot.Video;
            if (audio?.Status is AudioPlaybackStatus.Stopped or AudioPlaybackStatus.None or AudioPlaybackStatus.Failed ||
                video?.Status is VideoPlaybackStatus.Idle or VideoPlaybackStatus.Stopped or VideoPlaybackStatus.Failed) return;
            var tracks = item.Kind == MediaLibraryItemKind.Audio ? Array.Empty<VideoTrackInfo>() : await _videoPlaybackService.GetTracksAsync(token);
            lock (_queueLock)
            {
                if (generation != _activationGeneration) return;
                _recovery = new(item, audio, video, audio?.Status == AudioPlaybackStatus.Paused || video?.IsPaused == true,
                    audio?.Status is AudioPlaybackStatus.Playing or AudioPlaybackStatus.Paused || video?.Status is VideoPlaybackStatus.Playing or VideoPlaybackStatus.Paused,
                    generation, tracks, (_videoPlaybackService as ISubtitlePresentation)?.CurrentDisplay,
                    (_videoPlaybackService as MpvVideoPlaybackService)?.Transform);
                InvalidateActivePlaybackNoLock();
            }
            await StopEnginesAsync();
            SnapshotChanged?.Invoke(this, new(Snapshot));
        }
        finally { _playbackGate.Release(); }
    }

    public async Task ResumeAsync(CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        RecoverySnapshot? recovery;
        ActivationRequest activation;
        lock (_queueLock)
        {
            if (!_suspended) return;
            _suspended = false;
            recovery = _recovery;
            if (recovery is null || recovery.Generation != _activationGeneration)
            { (_audioPlaybackService as IAudioPlaybackLifecycle)?.SetOutputRecoverySuspended(false); return; }
            activation = BeginActivation(token);
        }
        using (activation)
        {
            var entered = false;
            try
            {
                await _playbackGate.WaitAsync(activation.Token);
                entered = true;
                if (_queue.Current?.QueueEntryId != recovery.Item.QueueEntryId) return;
                await ActivateItemAsync(recovery.Item, PlayerActivationIntent.BackgroundContinuation, activation.Token, recovery);
            }
            finally
            {
                (_audioPlaybackService as IAudioPlaybackLifecycle)?.SetOutputRecoverySuspended(false);
                if (entered) _playbackGate.Release();
            }
        }
    }

    private async Task<double> RestoreAudioAsync(RecoverySnapshot recovery, AudioPlaybackState state, CancellationToken token)
    {
        var position = recovery.Audio?.Position ?? recovery.Item.PlaybackPosition?.TotalSeconds ?? 0;
        position = state.IsSeekable && state.Duration > 0 ? Math.Clamp(position, 0, state.Duration) : 0;
        if (position > 0) await _audioPlaybackService.SeekAbsoluteAsync(position, token);
        await _audioPlaybackService.SetPausedAsync(recovery.IsPaused, token);
        return position;
    }

    private async Task RestoreVideoTracksAsync(PlaybackQueueEntry item, RecoverySnapshot recovery, CancellationToken token)
    {
        var available = await _videoPlaybackService.GetTracksAsync(token);
        foreach (var selected in recovery.Tracks.Where(x => x.IsSelected && !x.IsSecondary))
        {
            var match = available.FirstOrDefault(x => x.Type == selected.Type &&
                (selected.ExternalPath is not null ? string.Equals(x.ExternalPath, selected.ExternalPath, StringComparison.OrdinalIgnoreCase) : x.ExternalPath == null && selected.FfIndex is not null && x.FfIndex == selected.FfIndex));
            if (match is null && selected.ExternalPath is { } path && System.IO.File.Exists(path))
            {
                if (selected.Type == VideoTrackType.Audio) await _videoPlaybackService.AddAudioTrackAsync(path, token);
                else await _videoPlaybackService.AddSubtitleTrackAsync(path, token);
                available = await _videoPlaybackService.GetTracksAsync(token);
                match = available.FirstOrDefault(x => x.Type == selected.Type && string.Equals(x.ExternalPath, path, StringComparison.OrdinalIgnoreCase));
            }
            if (match is null) { RaiseTrackSelectionFallback(item, selected.Type == VideoTrackType.Audio ? TrackSelectionFallbackKind.Audio : TrackSelectionFallbackKind.Subtitle); continue; }
            if (match.Type == VideoTrackType.Audio) await _videoPlaybackService.SelectAudioTrackAsync(match.Id, token);
            else await _videoPlaybackService.SelectSubtitleTrackAsync(match.Id, token);
        }
        if (!recovery.Tracks.Any(x => x.Type == VideoTrackType.Subtitle && x.IsSelected && !x.IsSecondary)) await _videoPlaybackService.SelectSubtitleTrackAsync(null, token);
    }
}
