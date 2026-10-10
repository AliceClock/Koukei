using Koukei.Audio;

namespace Koukei.Application.Playback;

public interface IPlaybackPresentation
{
    Task ClearQueueAsync();
    Task CloseCurrentAsync();
    Task RequestCurrentForegroundActivationAsync();
    Task ShowPlaylistAsync(IReadOnlyList<(string Title, string FilePath)> items, int startIndex,
        PlayerActivationIntent activationIntent, bool deferForegroundActivation, CancellationToken cancellationToken);
}

public interface IPlaybackPreferences
{
    (bool IsShuffleEnabled, AudioRepeatMode RepeatMode) Load();
    void Save(bool shuffle, AudioRepeatMode repeatMode);
}

public interface IPlaybackService
{
    event EventHandler? PlaybackQueueChanged;
    event EventHandler<PlaybackSnapshotChangedEventArgs>? SnapshotChanged;
    IReadOnlyList<PlaybackQueueItem> PlaybackQueue { get; }
    PlaybackSnapshot Snapshot { get; }
    bool CanPlayPrevious { get; }
    bool CanPlayNext { get; }
    Task PlayItemAsync(PlaybackQueueEntry item, CancellationToken cancellationToken = default);
    Task PlayPlaylistAsync(IReadOnlyList<PlaybackQueueEntry> items, int startIndex, CancellationToken cancellationToken = default);
    Task PlayPreviousAsync(CancellationToken cancellationToken = default);
    Task PlayNextAsync(CancellationToken cancellationToken = default);
    Task StopAllAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AudioOutputDevice>> GetOutputDevicesAsync(CancellationToken cancellationToken = default);
    Task SetOutputPreferencesAsync(AudioOutputPreferences preferences, CancellationToken cancellationToken = default);
    Task RetryOutputAsync(AudioOutputRetry? retry = null, CancellationToken cancellationToken = default);
}

public sealed class PlaybackSnapshotChangedEventArgs(PlaybackSnapshot snapshot) : EventArgs
{ public PlaybackSnapshot Snapshot { get; } = snapshot; }
