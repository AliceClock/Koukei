using Koukei.Application.Models;
using Koukei.Audio;
using Koukei.Video;
using System.Diagnostics;

namespace Koukei.Application.Playback;

public enum AudioRepeatMode
{
    Off,
    All,
    One
}

public enum PlayerActivationIntent
{
    UserInitiated,
    BackgroundContinuation
}

public enum TrackSelectionFallbackKind
{
    Audio,
    Subtitle,
    Generic
}

public sealed class TrackSelectionFallbackEventArgs(
    Guid? mediaId,
    TrackSelectionFallbackKind kind) : EventArgs
{
    public Guid? MediaId { get; } = mediaId;

    public TrackSelectionFallbackKind Kind { get; } = kind;
}

public sealed partial class PlaybackCoordinator : IPlaybackService
{
    private readonly IAudioPlaybackService _audioPlaybackService;
    private readonly IAudioOutputService _audioOutput;
    private readonly IVideoPlaybackService _videoPlaybackService;
    private readonly IPlaybackHistory _history;
    private readonly IPlaybackPresentation _presentation;
    private readonly IPlaybackPreferences _preferences;
    private readonly IPlayerOptions? _options;
    private static readonly PlayerOptions Defaults = new();
    private PlayerOptions Options => _options?.Current ?? Defaults;
    private bool _audioInitialized;
    private bool _videoInitialized;
    private readonly object _queueLock = new();
    private readonly SemaphoreSlim _playbackGate = new(1, 1);
    private AudioPlaybackRequest? _activeAudioPlaybackRequest;
    private PlaybackQueueEntry? _pendingAudioActivation;
    private string? _activeVideoPath;
    private Guid _activeVideoSessionId;
    private volatile AudioPlaybackState? _audioSnapshot;
    private volatile VideoPlaybackState? _videoSnapshot;
    public event EventHandler? PlaybackQueueChanged;
    public event EventHandler<PlaybackSnapshotChangedEventArgs>? SnapshotChanged;

    public event EventHandler? AudioPlaybackOptionsChanged;

    /// <summary>
    /// Raised when a one-time detail-page track selection no longer maps to
    /// the current file. Playback continues with mpv's default selection.
    /// </summary>
    public event EventHandler<TrackSelectionFallbackEventArgs>? TrackSelectionFallback;

    public PlaybackSnapshot Snapshot
    {
        get
        {
            var output = _audioOutput.Output;
            lock (_queueLock)
            {
                var (previous, next) = _queue.Navigation;
                return new PlaybackSnapshot(_queue.Current?.QueueEntryId,
                    _activeAudioPlaybackRequest?.SessionId ?? _activeVideoSessionId, _queue.Rows,
                    previous, next, _audioSnapshot, output, _videoSnapshot) { CurrentIndex = _queue.CurrentIndex };
            }
        }
    }

    public PlaybackCoordinator(
        IAudioPlaybackService audioPlaybackService,
        IVideoPlaybackService videoPlaybackService,
        IPlaybackHistory history,
        IPlaybackPresentation presentation,
        IPlaybackPreferences preferences, IPlayerOptions? optionsProvider = null,
        IVideoPreferences? videoPreferences = null)
    {
        _audioPlaybackService = audioPlaybackService;
        _audioOutput = audioPlaybackService as IAudioOutputService
            ?? throw new ArgumentException("The audio backend must also provide output controls.", nameof(audioPlaybackService));
        _videoPlaybackService = videoPlaybackService;
        _history = history;
        _presentation = presentation;
        _preferences = preferences;
        _options = optionsProvider;
        _videoPreferences = videoPreferences;
        var options = _preferences.Load();
        _queue.SetOptions(options.IsShuffleEnabled, options.RepeatMode);
        _audioPlaybackService.StateChanged += AudioPlaybackService_StateChanged;
        _audioPlaybackService.PlaybackEnded += AudioPlaybackService_PlaybackEnded;
        _videoPlaybackService.PlaybackStateChanged += VideoPlaybackService_PlaybackStateChanged;
        _videoPlaybackService.PlaybackEnded += VideoPlaybackService_PlaybackEnded;
        _videoPlaybackService.PlaybackClosed += VideoPlaybackService_PlaybackClosed;
        _audioOutput.OutputChanged += AudioOutputChanged;
    }

    private void AudioOutputChanged(object? sender, AudioOutputChangedEventArgs args) => SnapshotChanged?.Invoke(this, new(Snapshot));

    public Task<IReadOnlyList<AudioOutputDevice>> GetOutputDevicesAsync(CancellationToken cancellationToken = default) => _audioOutput.GetOutputDevicesAsync(cancellationToken);
    public Task SetOutputPreferencesAsync(AudioOutputPreferences preferences, CancellationToken cancellationToken = default) =>
        ChangeAudioOutputAsync(token => _audioOutput.SetOutputPreferencesAsync(preferences, token), cancellationToken);
    public Task RetryOutputAsync(AudioOutputRetry? retry = null, CancellationToken cancellationToken = default) =>
        ChangeAudioOutputAsync(token => _audioOutput.RetryOutputAsync(retry, token), cancellationToken);

    private async Task ChangeAudioOutputAsync(Func<CancellationToken, Task> change, CancellationToken token)
    {
        await _playbackGate.WaitAsync(token);
        try
        {
            await change(token);
            await CompletePendingAudioActivationCoreAsync(token);
        }
        finally { _playbackGate.Release(); }
    }
    private async Task CompletePendingAudioActivationAsync()
    {
        await _playbackGate.WaitAsync();
        try { await CompletePendingAudioActivationCoreAsync(CancellationToken.None); }
        catch (Exception ex) { Debug.WriteLine($"Failed to finish recovered audio activation: {ex.Message}"); }
        finally { _playbackGate.Release(); }
    }
    private async Task CompletePendingAudioActivationCoreAsync(CancellationToken token)
    {
        PlaybackQueueEntry? item;
        lock (_queueLock)
        {
            item = _pendingAudioActivation;
            if (item is null || _queue.Current?.QueueEntryId != item.QueueEntryId) return;
        }
        var state = await _audioPlaybackService.GetPlaybackStateAsync(token);
        if (state.SessionId != _activeAudioPlaybackRequest?.SessionId ||
            state.Status is not (AudioPlaybackStatus.Playing or AudioPlaybackStatus.Paused)) return;
        var requested = item.Network?.Start ?? (item.RequestId is not null || Options.Resume(item.Kind) ? item.PlaybackPosition : null);
        var position = await ApplyResumePositionAsync(item, requested, state.Duration, state.IsSeekable, token);
        TrackActivatedItem(item, requested, position, state.Duration, state.IsSeekable);
        _pendingAudioActivation = null;
        await RecordPlaybackStartedAsync(item, position);
    }

    public async Task SetPausedAsync(bool isPaused, Guid? expectedSessionId = null, CancellationToken cancellationToken = default)
    {
        await _playbackGate.WaitAsync(cancellationToken);
        try
        {
            var snapshot = Snapshot;
            if (expectedSessionId is { } expected && expected != snapshot.SessionId) return;
            if (snapshot.QueueEntryId is null) return;
            if (!isPaused && (snapshot.Audio?.Status is AudioPlaybackStatus.Stopped or AudioPlaybackStatus.Failed || snapshot.Video?.Status is VideoPlaybackStatus.Stopped or VideoPlaybackStatus.Failed))
            {
                using var activation = BeginActivation(cancellationToken);
                await ReplayCurrentCoreAsync(PlayerActivationIntent.BackgroundContinuation, activation.Token);
            }
            else if (snapshot.Audio is not null) await _audioPlaybackService.SetPausedAsync(isPaused, cancellationToken);
            else if (snapshot.Video is not null) await _videoPlaybackService.SetPausedAsync(isPaused, cancellationToken);
        }
        finally { _playbackGate.Release(); }
    }

    public Task SeekAbsoluteAsync(double seconds, Guid? expectedSessionId = null, CancellationToken cancellationToken = default)
    {
        if (!double.IsFinite(seconds) || seconds < 0) throw new ArgumentOutOfRangeException(nameof(seconds));
        return ControlCurrentAsync(expectedSessionId, async snapshot =>
        {
            if (snapshot.Audio is { IsSeekable: true, Duration: > 0 } audio && audio.Status is AudioPlaybackStatus.Playing or AudioPlaybackStatus.Paused)
                await _audioPlaybackService.SeekAbsoluteAsync(Math.Min(seconds, audio.Duration), cancellationToken);
            else if (snapshot.Video is { IsSeekable: true, Duration: > 0 } video && video.Status is VideoPlaybackStatus.Playing or VideoPlaybackStatus.Paused)
                await _videoPlaybackService.SeekAbsoluteAsync(Math.Min(seconds, video.Duration), cancellationToken);
        }, cancellationToken);
    }

    public Task SetSpeedAsync(double speed, Guid? expectedSessionId = null, CancellationToken cancellationToken = default)
    {
        if (!double.IsFinite(speed) || speed < .25 || speed > 4) throw new ArgumentOutOfRangeException(nameof(speed));
        return ControlCurrentAsync(expectedSessionId, snapshot => snapshot.Audio is not null
            ? _audioPlaybackService.SetSpeedAsync(speed, cancellationToken)
            : _videoPlaybackService.SetSpeedAsync(speed, cancellationToken), cancellationToken);
    }

    public async Task SetVideoDelaysAsync(double? audioDelay, double? subtitleDelay, Guid queueEntryId, Guid expectedSessionId, CancellationToken cancellationToken = default)
    {
        if (audioDelay is { } audio && !double.IsFinite(audio)) throw new ArgumentOutOfRangeException(nameof(audioDelay));
        if (subtitleDelay is { } subtitle && !double.IsFinite(subtitle)) throw new ArgumentOutOfRangeException(nameof(subtitleDelay));
        await _playbackGate.WaitAsync(cancellationToken);
        try
        {
            var snapshot = Snapshot;
            if (snapshot.QueueEntryId != queueEntryId || snapshot.SessionId != expectedSessionId || snapshot.Video is null) return;
            if (audioDelay is { } a) await _videoPlaybackService.SetAudioDelayAsync(a, cancellationToken);
            if (subtitleDelay is { } s) await _videoPlaybackService.SetSubtitleDelayAsync(s, cancellationToken);
            RememberVideo(expectedSessionId, prefs => prefs with
            {
                AudioDelay = audioDelay ?? prefs.AudioDelay,
                SubtitleDelay = subtitleDelay ?? prefs.SubtitleDelay
            });
        }
        finally { _playbackGate.Release(); }
    }

    private async Task ControlCurrentAsync(Guid? expectedSessionId, Func<PlaybackSnapshot, Task> control, CancellationToken token)
    {
        await _playbackGate.WaitAsync(token);
        try
        {
            var snapshot = Snapshot;
            if (snapshot.QueueEntryId is null || expectedSessionId is { } expected && expected != snapshot.SessionId) return;
            await control(snapshot);
        }
        finally { _playbackGate.Release(); }
    }

    public async Task StopAllAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CancelActivation();
        await _playbackGate.WaitAsync(cancellationToken);
        try
        {
            lock (_queueLock)
            {
                _queue.Deselect();
                InvalidateActivePlaybackNoLock();
            }
            RaisePlaybackQueueChanged();
            await StopEnginesAsync();
            await FlushPlaybackProgressAsync();
        }
        finally
        {
            _playbackGate.Release();
        }
    }

    public async Task CloseAudioPlaybackAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_queueLock)
        {
            if (_queue.Current?.Kind == MediaLibraryItemKind.Audio) CancelActivation();
        }
        await _playbackGate.WaitAsync(cancellationToken);
        try
        {
            var currentWasAudio = false;
            lock (_queueLock)
            {
                currentWasAudio = _queue.Current?.Kind == MediaLibraryItemKind.Audio;
                if (currentWasAudio) _queue.Deselect();
                _activeAudioPlaybackRequest = null;
                _pendingAudioActivation = null;
                _audioSnapshot = null;
            }
            SnapshotChanged?.Invoke(this, new(Snapshot));

            if (currentWasAudio)
            {
                RaisePlaybackQueueChanged();
                await PersistAndClearActivePlaybackPositionAsync();
            }
            await _audioPlaybackService.CloseAsync(CancellationToken.None);
        }
        finally
        {
            _playbackGate.Release();
        }
    }

    private async Task StopEnginesAsync()
    {
        await PersistAndClearActivePlaybackPositionAsync();
        await _audioPlaybackService.CloseAsync(CancellationToken.None);
        await _presentation.CloseCurrentAsync();
    }
}
