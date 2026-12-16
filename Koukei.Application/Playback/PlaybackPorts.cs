using Koukei.Audio;

namespace Koukei.Application.Playback;

public interface IPlaybackPresentation
{
    void ShowAudio();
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
    bool IsShuffleEnabled { get; set; }
    AudioRepeatMode RepeatMode { get; set; }
    Task SetPausedAsync(bool isPaused, Guid? expectedSessionId = null, CancellationToken cancellationToken = default);
    Task SeekAbsoluteAsync(double seconds, Guid? expectedSessionId = null, CancellationToken cancellationToken = default);
    Task SetSpeedAsync(double speed, Guid? expectedSessionId = null, CancellationToken cancellationToken = default);
    Task SetVideoDelaysAsync(double? audioDelay, double? subtitleDelay, Guid queueEntryId, Guid expectedSessionId, CancellationToken cancellationToken = default);
    Task ReplayCurrentAsync(CancellationToken cancellationToken = default);
    Task PlayItemAsync(PlaybackQueueEntry item, CancellationToken cancellationToken = default);
    Task PlayPlaylistAsync(IReadOnlyList<PlaybackQueueEntry> items, int startIndex, CancellationToken cancellationToken = default);
    Task PlayPreviousAsync(CancellationToken cancellationToken = default, PlayerActivationIntent activationIntent = PlayerActivationIntent.UserInitiated);
    Task PlayNextAsync(CancellationToken cancellationToken = default, PlayerActivationIntent activationIntent = PlayerActivationIntent.UserInitiated);
    Task StopAllAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AudioOutputDevice>> GetOutputDevicesAsync(CancellationToken cancellationToken = default);
    Task SetOutputPreferencesAsync(AudioOutputPreferences preferences, CancellationToken cancellationToken = default);
    Task RetryOutputAsync(AudioOutputRetry? retry = null, CancellationToken cancellationToken = default);
}

public enum QueuePlacement { Before, After }

public sealed class PlaybackSnapshotChangedEventArgs(PlaybackSnapshot snapshot) : EventArgs
{ public PlaybackSnapshot Snapshot { get; } = snapshot; }
