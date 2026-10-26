using Koukei.Audio;
using System.Collections.Immutable;
using Koukei.Application.Models;
using Koukei.Application.Services;

using Koukei.Video;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;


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
    private const string AudioShuffleSettingKey = "AudioPlayback_IsShuffleEnabled";
    private const string AudioRepeatModeSettingKey = "AudioPlayback_RepeatMode";
    private const int MaximumShuffleHistoryLength = 512;
    public Task<IReadOnlyList<AudioOutputDevice>> GetOutputDevicesAsync(CancellationToken cancellationToken = default) => ((IAudioOutputService)_audioPlaybackService).GetOutputDevicesAsync(cancellationToken);
    public Task SetOutputPreferencesAsync(AudioOutputPreferences preferences, CancellationToken cancellationToken = default) =>
        ChangeAudioOutputAsync(token => ((IAudioOutputService)_audioPlaybackService).SetOutputPreferencesAsync(preferences, token), cancellationToken);
    public Task RetryOutputAsync(AudioOutputRetry? retry = null, CancellationToken cancellationToken = default) =>
        ChangeAudioOutputAsync(token => ((IAudioOutputService)_audioPlaybackService).RetryOutputAsync(retry, token), cancellationToken);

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
            if (item is null || _currentIndex < 0 || _currentIndex >= _queue.Count ||
                _queue[_currentIndex].QueueEntryId != item.QueueEntryId) return;
        }
        var state = await _audioPlaybackService.GetPlaybackStateAsync(token);
        if (state.SessionId != _activeAudioPlaybackRequest?.SessionId ||
            state.Status is not (AudioPlaybackStatus.Playing or AudioPlaybackStatus.Paused)) return;
        var position = await ApplyResumePositionAsync(item, item.PlaybackPosition, state.Duration, state.IsSeekable, token);
        TrackActivatedItem(item, item.PlaybackPosition, position, state.Duration, state.IsSeekable);
        _pendingAudioActivation = null;
        await RecordPlaybackStartedAsync(item, position);
    }
    private static readonly TimeSpan PlaybackPositionSaveInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MinimumResumePosition = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan CompletedMediaMargin = TimeSpan.FromSeconds(10);

    private readonly IAudioPlaybackService _audioPlaybackService;
    private readonly IVideoPlaybackService _videoPlaybackService;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IPlaybackPresentation _presentation;
    private readonly IPlaybackPreferences _preferences;
    private readonly object _queueLock = new();
    private readonly object _progressLock = new();
    private CancellationTokenSource? _activationCancellation;
    private long _activationGeneration;
    private long _activePlaybackGeneration;
    private Guid _completedPlaybackSessionId;
    private CancellationTokenSource BeginActivation(CancellationToken token) {
        lock (_queueLock) {
            _recovery = null;
            _activationGeneration++;
            try { _activationCancellation?.Cancel(); } catch (ObjectDisposedException) { }
            return _activationCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        }
    }
    private void CancelActivation() { lock (_queueLock) { _recovery = null; _activationGeneration++; try { _activationCancellation?.Cancel(); } catch (ObjectDisposedException) { } } }
    public void CancelPendingVideoActivation(Guid sessionId)
    {
        lock (_queueLock)
        {
            if (_currentIndex < 0 || _currentIndex >= _queue.Count || _queue[_currentIndex].Kind != MediaLibraryItemKind.Video) return;
            if (_activeVideoSessionId != Guid.Empty && _activeVideoSessionId != sessionId) return;
            CancelActivation();
        }
    }
    private readonly SemaphoreSlim _playbackGate = new(1, 1);
    private readonly SemaphoreSlim _progressPersistenceGate = new(1, 1);
    private Task _videoClosePersistence = Task.CompletedTask;
    public async Task FlushPlaybackProgressAsync()
    {
        Task closing;
        lock (_progressLock) closing = _videoClosePersistence;
        await closing;
        await _progressPersistenceGate.WaitAsync();
        _progressPersistenceGate.Release();
    }
    private readonly HashSet<int> _shuffleVisitedIndices = [];
    private readonly List<int> _shufflePreviousHistory = [];
    private readonly List<int> _shuffleForwardHistory = [];

    private List<PlaybackQueueEntry> _queue = [];
    private int _currentIndex = -1;
    private AudioPlaybackRequest? _activeAudioPlaybackRequest;
    private PlaybackQueueEntry? _pendingAudioActivation;
    private string? _activeVideoPath;
    private Guid _activeVideoSessionId;
    private bool _isShuffleEnabled;
    private AudioRepeatMode _repeatMode;
    private ActivePlaybackProgress? _activeProgress;
    private PendingPlaybackResume? _pendingResume;
    private DateTimeOffset _lastPositionPersistedAt = DateTimeOffset.MinValue;
    private int _positionSaveQueued;
    private int _pendingResumeApplyQueued;

    public PlaybackSnapshot Snapshot {
        get { var output = (_audioPlaybackService as IAudioOutputService)?.Output; lock (_queueLock) return new(_currentIndex >= 0 && _currentIndex < _queue.Count ? _queue[_currentIndex].QueueEntryId : null,
            _activeAudioPlaybackRequest?.SessionId ?? _activeVideoSessionId, QueueProjectionNoLock(), CanPlayPrevious, CanPlayNext,
            _audioSnapshot, output, _videoSnapshot); }
    }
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

    public bool IsShuffleEnabled
    {
        get
        {
            lock (_queueLock)
            {
                return _isShuffleEnabled;
            }
        }
        set => SetPlaybackOptions(isShuffleEnabled: value, repeatMode: null);
    }

    public AudioRepeatMode RepeatMode
    {
        get
        {
            lock (_queueLock)
            {
                return _repeatMode;
            }
        }
        set
        {
            if (value is not AudioRepeatMode.Off and
                not AudioRepeatMode.All and
                not AudioRepeatMode.One)
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }

            SetPlaybackOptions(isShuffleEnabled: null, repeatMode: value);
        }
    }

    public bool CanPlayPrevious
    {
        get
        {
            lock (_queueLock)
            {
                return CanNavigateNoLock(PlaybackNavigationDirection.Previous);
            }
        }
    }

    public bool CanPlayNext
    {
        get
        {
            lock (_queueLock)
            {
                return CanNavigateNoLock(PlaybackNavigationDirection.Next);
            }
        }
    }

    public IReadOnlyList<PlaybackQueueItem> PlaybackQueue
    {
        get
        {
            lock (_queueLock)
            {
                return QueueProjectionNoLock();
            }
        }
    }

    private ImmutableArray<PlaybackQueueItem> _queueProjection;
    private ImmutableArray<PlaybackQueueEntry> _projectionEntries;
    private int _projectionCurrentIndex = int.MinValue;
    private ImmutableArray<PlaybackQueueItem> QueueProjectionNoLock()
    {
        if (_queueProjection.IsDefault || _projectionCurrentIndex != _currentIndex || !_queue.SequenceEqual(_projectionEntries))
        {
            _projectionCurrentIndex = _currentIndex;
            _projectionEntries = _queue.ToImmutableArray();
            _queueProjection = _queue
                    .Select((item, index) => new PlaybackQueueItem(
                        item.MediaId,
                        item.Title,
                        item.FilePath,
                        item.Kind,
                        index == _currentIndex,
                        item.Artist,
                        item.Album,
                        item.ThumbnailPath,
                        item.PlaybackPosition,
                        item.PreferredAttachmentPath) { QueueEntryId = item.QueueEntryId })
                    .ToImmutableArray();
        }
        return _queueProjection;
    }

    public void UpdateQueueItemMetadata(
        IReadOnlyList<PlaybackQueueMetadataUpdate> updates)
    {
        ArgumentNullException.ThrowIfNull(updates);
        if (updates.Count == 0)
        {
            return;
        }

        var updatesByPath = updates
            .Where(update =>
                !string.IsNullOrWhiteSpace(update.FilePath) &&
                !string.IsNullOrWhiteSpace(update.Title))
            .GroupBy(update => update.FilePath, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                group => group.Key,
                group => group.Last(),
                StringComparer.OrdinalIgnoreCase);

        var changed = false;
        lock (_queueLock)
        {
            for (var index = 0; index < _queue.Count; index++)
            {
                var entry = _queue[index];
                if (updatesByPath.TryGetValue(entry.FilePath, out var update))
                {
                    var updatedEntry = entry with
                    {
                        Title = update.Title.Trim(),
                        Artist = update.Artist,
                        Album = update.Album,
                        ThumbnailPath = update.ThumbnailPath
                    };
                    if (updatedEntry != entry)
                    {
                        _queue[index] = updatedEntry;
                        changed = true;
                    }
                }
            }
        }

        if (changed)
        {
            RaisePlaybackQueueChanged();
        }
    }

    public void SynchronizeQueueItems(
        IReadOnlyList<PlaybackQueueEntry> libraryItems)
    {
        ArgumentNullException.ThrowIfNull(libraryItems);
        if (libraryItems.Count == 0)
        {
            return;
        }

        var itemsByPath = libraryItems
            .Where(item =>
                item.MediaId is not null &&
                !string.IsNullOrWhiteSpace(item.FilePath))
            .GroupBy(item => item.FilePath, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                group => group.Key,
                group => group.ToArray(),
                StringComparer.OrdinalIgnoreCase);
        if (itemsByPath.Count == 0)
        {
            return;
        }

        PlaybackQueueEntry? Match(Guid? mediaId, Guid? partId, string path, MediaLibraryItemKind kind) =>
            itemsByPath.TryGetValue(path, out var candidates)
                ? PlaybackQueueIdentity.Match(candidates, mediaId, partId, path, kind) : null;

        var changed = false;
        lock (_queueLock)
        {
            for (var index = 0; index < _queue.Count; index++)
            {
                var queuedItem = _queue[index];
                var libraryItem = Match(queuedItem.MediaId, queuedItem.VersionPartId, queuedItem.FilePath, queuedItem.Kind);
                if (libraryItem is null)
                {
                    continue;
                }

                var replacement = queuedItem with
                {
                    MediaId = libraryItem.MediaId,
                    MediaFileId = libraryItem.MediaFileId,
                    VersionPartId = libraryItem.VersionPartId,
                    VersionId = libraryItem.VersionId,
                    Title = libraryItem.Title,
                    Artist = libraryItem.Artist,
                    Album = libraryItem.Album,
                    ThumbnailPath = libraryItem.ThumbnailPath,
                    PlaybackPosition = libraryItem.PlaybackPosition,
                    PreferredAttachmentPath = libraryItem.PreferredAttachmentPath,
                    AvailableSubtitlePaths = libraryItem.AvailableSubtitlePaths
                };
                if (replacement != queuedItem)
                {
                    _queue[index] = replacement;
                    changed = true;
                }
            }
        }

        PlaybackQueueEntry? newlyBoundActiveItem = null;
        var newlyBoundActivePosition = 0d;
        lock (_progressLock)
        {
            if (_activeProgress is { } active &&
                Match(active.MediaId, active.VersionPartId, active.FilePath, active.Kind) is { } activeLibraryItem)
            {
                if (active.MediaId is null && activeLibraryItem.MediaId is not null)
                {
                    newlyBoundActiveItem = activeLibraryItem;
                    newlyBoundActivePosition = active.Position;
                }
                _activeProgress = active with
                {
                    MediaId = activeLibraryItem.MediaId,
                    VersionPartId = activeLibraryItem.VersionPartId
                };
            }

            if (_pendingResume is { } pending &&
                Match(pending.MediaId, pending.VersionPartId, pending.FilePath, pending.Kind) is { } pendingLibraryItem)
            {
                _pendingResume = pending with
                {
                    MediaId = pendingLibraryItem.MediaId,
                    VersionPartId = pendingLibraryItem.VersionPartId
                };
            }
        }

        if (changed)
        {
            RaisePlaybackQueueChanged();
        }
        if (newlyBoundActiveItem is not null)
        {
            _ = RecordPlaybackStartedAsync(
                newlyBoundActiveItem,
                newlyBoundActivePosition);
        }
    }

    public void DetachQueueItemFromLibrary(Guid mediaId)
    {
        var changed = false;
        lock (_queueLock)
        {
            for (var index = 0; index < _queue.Count; index++)
            {
                var queuedItem = _queue[index];
                if (queuedItem.MediaId != mediaId)
                {
                    continue;
                }

                _queue[index] = queuedItem with
                {
                    MediaId = null,
                    PlaybackPosition = null
                };
                changed = true;
            }
        }

        lock (_progressLock)
        {
            if (_activeProgress is { MediaId: var activeMediaId } active &&
                activeMediaId == mediaId)
            {
                _activeProgress = active with { MediaId = null };
            }
            if (_pendingResume is { MediaId: var pendingMediaId } pending &&
                pendingMediaId == mediaId)
            {
                _pendingResume = pending with { MediaId = null };
            }
        }

        if (changed)
        {
            RaisePlaybackQueueChanged();
        }
    }

    public void ClearQueueThumbnailsUnder(string rootPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
        var changed = false;
        lock (_queueLock)
        {
            for (var index = 0; index < _queue.Count; index++)
            {
                var queuedItem = _queue[index];
                if (!IsPathUnderRoot(queuedItem.ThumbnailPath, rootPath))
                {
                    continue;
                }

                _queue[index] = queuedItem with { ThumbnailPath = null };
                changed = true;
            }
        }

        if (changed)
        {
            RaisePlaybackQueueChanged();
        }
    }

    public void UpdateQueueItemThumbnail(
        Guid? mediaId,
        string filePath,
        string? thumbnailPath)
    {
        var changed = false;
        lock (_queueLock)
        {
            for (var index = 0; index < _queue.Count; index++)
            {
                var entry = _queue[index];
                if ((mediaId is not null && entry.MediaId == mediaId) ||
                    IsSameMediaPath(entry.FilePath, filePath))
                {
                    var updatedEntry = entry with { ThumbnailPath = thumbnailPath };
                    if (updatedEntry != entry)
                    {
                        _queue[index] = updatedEntry;
                        changed = true;
                    }
                }
            }
        }

        if (changed)
        {
            RaisePlaybackQueueChanged();
        }
    }

    public void UpdateQueueItemAttachment(Guid mediaId, string? preferredAttachmentPath)
    {
        var changed = false;
        lock (_queueLock)
        {
            for (var index = 0; index < _queue.Count; index++)
            {
                var entry = _queue[index];
                if (entry.MediaId != mediaId)
                {
                    continue;
                }

                var availableSubtitlePaths = entry.AvailableSubtitlePaths;
                if (entry.Kind != MediaLibraryItemKind.Audio &&
                    !string.IsNullOrWhiteSpace(preferredAttachmentPath))
                {
                    availableSubtitlePaths = (availableSubtitlePaths ?? [])
                        .Append(preferredAttachmentPath)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToArray();
                }

                var updatedEntry = entry with
                {
                    PreferredAttachmentPath = preferredAttachmentPath,
                    AvailableSubtitlePaths = availableSubtitlePaths
                };
                if (updatedEntry != entry)
                {
                    _queue[index] = updatedEntry;
                    changed = true;
                }
            }
        }

        if (changed)
        {
            RaisePlaybackQueueChanged();
        }
    }

    public PlaybackCoordinator(
        IAudioPlaybackService audioPlaybackService,
        IVideoPlaybackService videoPlaybackService,
        IServiceScopeFactory scopeFactory,
        IPlaybackPresentation presentation,
        IPlaybackPreferences preferences)
    {
        _audioPlaybackService = audioPlaybackService;
        _videoPlaybackService = videoPlaybackService;
        _scopeFactory = scopeFactory;
        _presentation = presentation;
        _preferences = preferences;
        (_isShuffleEnabled, _repeatMode) = LoadPlaybackOptions();
        _audioPlaybackService.StateChanged += AudioPlaybackService_StateChanged;
        _audioPlaybackService.PlaybackEnded += AudioPlaybackService_PlaybackEnded;
        _videoPlaybackService.PlaybackStateChanged += VideoPlaybackService_PlaybackStateChanged;
        _videoPlaybackService.PlaybackEnded += VideoPlaybackService_PlaybackEnded;
        _videoPlaybackService.PlaybackClosed += VideoPlaybackService_PlaybackClosed;
        if (_audioPlaybackService is IAudioOutputService output) output.OutputChanged += AudioOutputChanged;
    }

    private void AudioOutputChanged(object? sender, AudioOutputChangedEventArgs args) => SnapshotChanged?.Invoke(this, new(Snapshot));

    public Task PlayItemAsync(
        PlaybackQueueEntry item,
        CancellationToken cancellationToken = default) =>
        PlayOrAppendAsync(item, cancellationToken);

    public Task PlayPlaylistAsync(
        IReadOnlyList<PlaybackQueueEntry> items,
        int startIndex = 0,
        CancellationToken cancellationToken = default) =>
        ReplaceQueueAndPlayAsync(items, startIndex, cancellationToken);

    public Task EnqueueItemAsync(
        PlaybackQueueEntry item,
        CancellationToken cancellationToken = default) =>
        EnqueueAsync(item, cancellationToken);

    public Task EnqueuePlaylistAsync(
        IReadOnlyList<PlaybackQueueEntry> items,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        cancellationToken.ThrowIfCancellationRequested();
        if (items.Count == 0)
        {
            return Task.CompletedTask;
        }

        lock (_queueLock)
        {
            _queue.AddRange(items);
            if (_currentIndex < 0)
            {
                ResetShuffleStateNoLock();
            }
        }

        RaisePlaybackQueueChanged();
        return Task.CompletedTask;
    }

    public Task PlayContextAsync(
        PlaybackQueueContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Items.Count == 0 ||
            context.StartIndex < 0 ||
            context.StartIndex >= context.Items.Count)
        {
            throw new ArgumentException("The playback queue context is invalid.", nameof(context));
        }
        if (context.Kind is not MediaLibraryItemKind.Audio and not MediaLibraryItemKind.Video)
        {
            throw new ArgumentException("Only audio and video queues can be played.", nameof(context));
        }

        return ReplaceQueueAndPlayAsync(
            context.Items,
            context.StartIndex,
            cancellationToken);
    }

    public async Task PlayQueueItemAsync(
        Guid queueEntryId,
        CancellationToken cancellationToken = default)
    {
        using var activation = BeginActivation(cancellationToken);
        cancellationToken = activation.Token;

        await _playbackGate.WaitAsync(cancellationToken);
        try
        {
            PlaybackQueueEntry? item;
            lock (_queueLock)
            {
                var index = _queue.FindIndex(entry => entry.QueueEntryId == queueEntryId);
                if (index < 0 || index >= _queue.Count)
                {
                    return;
                }

                _currentIndex = index;
                item = _queue[index];
                ResetShuffleStateNoLock();
                InvalidateActivePlaybackNoLock();
            }

            RaisePlaybackQueueChanged();
            await ActivateItemAsync(
                item,
                PlayerActivationIntent.UserInitiated,
                cancellationToken);
        }
        finally
        {
            _playbackGate.Release();
        }
    }

    public Task PlayPreviousAsync(CancellationToken cancellationToken = default, PlayerActivationIntent activationIntent = PlayerActivationIntent.UserInitiated)
    {
        return NavigateAsync(PlaybackNavigationDirection.Previous, cancellationToken, activationIntent);
    }

    public Task PlayNextAsync(CancellationToken cancellationToken = default, PlayerActivationIntent activationIntent = PlayerActivationIntent.UserInitiated)
    {
        return NavigateAsync(PlaybackNavigationDirection.Next, cancellationToken, activationIntent);
    }

    public async Task ReplayCurrentAsync(CancellationToken cancellationToken = default)
    {
        using var activation = BeginActivation(cancellationToken);
        cancellationToken = activation.Token;
        await _playbackGate.WaitAsync(cancellationToken);
        try
        {
            await ReplayCurrentCoreAsync(
                PlayerActivationIntent.UserInitiated,
                cancellationToken);
        }
        finally
        {
            _playbackGate.Release();
        }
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

    public Task MoveQueueItemAsync(
        Guid queueEntryId,
        Guid targetQueueEntryId,
        QueuePlacement placement,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_queueLock)
        {
            var index = _queue.FindIndex(entry => entry.QueueEntryId == queueEntryId);
            var targetIndex = _queue.FindIndex(entry => entry.QueueEntryId == targetQueueEntryId);
            if (index < 0 ||
                index >= _queue.Count ||
                targetIndex < 0 ||
                targetIndex >= _queue.Count ||
                index == targetIndex)
            {
                return Task.CompletedTask;
            }

            if (!Enum.IsDefined(placement)) throw new ArgumentOutOfRangeException(nameof(placement));
            var first = VersionPlaybackQueue.First(_queue, index);
            var last = index;
            while (VersionPlaybackQueue.Adjacent(_queue, last, 1) is >= 0 and var next) last = next;
            if (targetIndex >= first && targetIndex <= last) return Task.CompletedTask;
            var currentId = _currentIndex >= 0 && _currentIndex < _queue.Count ? _queue[_currentIndex].QueueEntryId : (Guid?)null;
            var targetFirst = VersionPlaybackQueue.First(_queue, targetIndex);
            var targetLast = targetIndex;
            while (VersionPlaybackQueue.Adjacent(_queue, targetLast, 1) is >= 0 and var next) targetLast = next;
            var insertion = placement == QueuePlacement.Before ? targetFirst : targetLast + 1;
            var group = _queue.GetRange(first, last - first + 1);
            _queue.RemoveRange(first, group.Count);
            if (insertion > first) insertion -= group.Count;
            _queue.InsertRange(insertion, group);
            _currentIndex = currentId is { } id ? _queue.FindIndex(entry => entry.QueueEntryId == id) : -1;

            ResetShuffleStateNoLock();
        }

        RaisePlaybackQueueChanged();
        return Task.CompletedTask;
    }

    public async Task RemoveQueueItemAsync(
        Guid queueEntryId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var removedInactive = false;
        lock (_queueLock)
        {
            var index = _queue.FindIndex(entry => entry.QueueEntryId == queueEntryId);
            if (index < 0) return;
            if (index != _currentIndex)
            {
                _queue.RemoveAt(index);
                if (index < _currentIndex) _currentIndex--;
                ResetShuffleStateNoLock();
                removedInactive = true;
            }
        }
        if (removedInactive) { RaisePlaybackQueueChanged(); return; }
        using var activation = BeginActivation(cancellationToken);
        cancellationToken = activation.Token;
        await _playbackGate.WaitAsync(cancellationToken);
        try
        {
            PlaybackQueueEntry? replacement = null;
            var removedCurrent = false;
            var queueIsEmpty = false;
            lock (_queueLock)
            {
                var index = _queue.FindIndex(entry => entry.QueueEntryId == queueEntryId);
                if (index < 0 || index >= _queue.Count)
                {
                    return;
                }

                removedCurrent = index == _currentIndex;
                _queue.RemoveAt(index);
                if (_queue.Count == 0)
                {
                    _currentIndex = -1;
                    queueIsEmpty = true;
                }
                else if (index < _currentIndex)
                {
                    _currentIndex--;
                }
                else if (removedCurrent)
                {
                    _currentIndex = Math.Min(index, _queue.Count - 1);
                    replacement = _queue[_currentIndex];
                }

                if (removedCurrent)
                {
                    InvalidateActivePlaybackNoLock();
                }
                ResetShuffleStateNoLock();
            }

            RaisePlaybackQueueChanged();
            if (queueIsEmpty)
            {
                await StopEnginesAsync();
            }
            else if (replacement is not null)
            {
                await ActivateItemAsync(
                    replacement,
                    PlayerActivationIntent.UserInitiated,
                    cancellationToken);
            }
        }
        finally
        {
            _playbackGate.Release();
        }
    }

    public async Task ClearQueueAsync(CancellationToken cancellationToken = default)
    {
        CancelActivation();
        await _playbackGate.WaitAsync(cancellationToken);
        try
        {
            lock (_queueLock)
            {
                _queue.Clear();
                _currentIndex = -1;
                ResetShuffleStateNoLock();
                InvalidateActivePlaybackNoLock();
            }

            RaisePlaybackQueueChanged();
            await StopEnginesAsync();
            await _presentation.ClearQueueAsync();
        }
        finally
        {
            _playbackGate.Release();
        }
    }

    public async Task StopAllAsync(CancellationToken cancellationToken = default)
    {
        CancelActivation();
        await _playbackGate.WaitAsync(cancellationToken);
        try
        {
            lock (_queueLock)
            {
                _currentIndex = -1;
                InvalidateActivePlaybackNoLock();
                ResetShuffleStateNoLock();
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
        CancelActivation();
        await _playbackGate.WaitAsync(cancellationToken);
        try
        {
            var currentWasAudio = false;
            lock (_queueLock)
            {
                currentWasAudio = _currentIndex >= 0 &&
                    _currentIndex < _queue.Count &&
                    _queue[_currentIndex].Kind == MediaLibraryItemKind.Audio;
                if (currentWasAudio)
                {
                    _currentIndex = -1;
                    ResetShuffleStateNoLock();
                }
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

    private async Task PlayOrAppendAsync(
        PlaybackQueueEntry item,
        CancellationToken cancellationToken)
    {
        using var activation = BeginActivation(cancellationToken);
        cancellationToken = activation.Token;

        await _playbackGate.WaitAsync(cancellationToken);
        try
        {
            lock (_queueLock)
            {
                var existingIndex = _queue.FindIndex(candidate =>
                    PlaybackQueueIdentity.SameSelection(candidate, item));
                if (existingIndex < 0)
                {
                    _queue.Add(item);
                    existingIndex = _queue.Count - 1;
                }
                else
                {
                    item = PlaybackQueueIdentity.ReuseSelection(_queue[existingIndex], item);
                    _queue[existingIndex] = item;
                }

                _currentIndex = existingIndex;
                ResetShuffleStateNoLock();
                InvalidateActivePlaybackNoLock();
            }

            RaisePlaybackQueueChanged();
            await ActivateItemAsync(
                item,
                PlayerActivationIntent.UserInitiated,
                cancellationToken);
        }
        finally
        {
            _playbackGate.Release();
        }
    }

    private Task EnqueueAsync(
        PlaybackQueueEntry item,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_queueLock)
        {
            _queue.Add(item);
            if (_currentIndex < 0)
            {
                ResetShuffleStateNoLock();
            }
        }
        RaisePlaybackQueueChanged();
        return Task.CompletedTask;
    }

    private async Task ReplaceQueueAndPlayAsync(
        IReadOnlyList<PlaybackQueueEntry> items,
        int startIndex,
        CancellationToken cancellationToken)
    {
        using var activation = BeginActivation(cancellationToken);
        cancellationToken = activation.Token;

        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0)
        {
            return;
        }
        if (startIndex < 0 || startIndex >= items.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(startIndex));
        }

        await _playbackGate.WaitAsync(cancellationToken);
        try
        {
            lock (_queueLock)
            {
                _queue = items.ToList();
                _currentIndex = startIndex;
                ResetShuffleStateNoLock();
                InvalidateActivePlaybackNoLock();
            }

            RaisePlaybackQueueChanged();
            await ActivateItemAsync(
                items[startIndex],
                PlayerActivationIntent.UserInitiated,
                cancellationToken);
        }
        finally
        {
            _playbackGate.Release();
        }
    }

    private async Task NavigateAsync(
        PlaybackNavigationDirection direction,
        CancellationToken cancellationToken,
        PlayerActivationIntent activationIntent)
    {
        lock (_queueLock) { if (!CanNavigateNoLock(direction)) return; }
        using var activation = BeginActivation(cancellationToken);
        cancellationToken = activation.Token;
        await _playbackGate.WaitAsync(cancellationToken);
        try
        {
            await NavigateCoreAsync(
                direction,
                activationIntent,
                cancellationToken);
        }
        finally
        {
            _playbackGate.Release();
        }
    }

    private async Task<bool> NavigateCoreAsync(
        PlaybackNavigationDirection direction,
        PlayerActivationIntent activationIntent,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        PlaybackQueueEntry? item;
        var currentIndexChanged = false;
        lock (_queueLock)
        {
            var previousIndex = _currentIndex;
            item = SelectNavigationTargetNoLock(direction);
            currentIndexChanged = previousIndex != _currentIndex;
            if (item is not null)
            {
                InvalidateActivePlaybackNoLock();
            }
        }

        if (item is null)
        {
            return false;
        }
        if (currentIndexChanged)
        {
            RaisePlaybackQueueChanged();
        }
        await ActivateItemAsync(item, activationIntent, cancellationToken);
        return true;
    }

    private async Task<bool> ReplayCurrentCoreAsync(
        PlayerActivationIntent activationIntent,
        CancellationToken cancellationToken)
    {
        PlaybackQueueEntry? item = null;
        lock (_queueLock)
        {
            if (_currentIndex >= 0 && _currentIndex < _queue.Count)
            {
                item = _queue[_currentIndex];
                InvalidateActivePlaybackNoLock();
            }
        }

        if (item is null)
        {
            return false;
        }
        await ActivateItemAsync(item, activationIntent, cancellationToken);
        return true;
    }

    private async Task ActivateItemAsync(
        PlaybackQueueEntry item,
        PlayerActivationIntent activationIntent,
        CancellationToken cancellationToken,
        RecoverySnapshot? recovery = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_queueLock) _activePlaybackGeneration = _activationGeneration;
        await PersistAndClearActivePlaybackPositionAsync();
        item = await HydrateQueueEntryAsync(item, cancellationToken);
        item = await ExpandVersionAsync(item, cancellationToken);
        var synchronizationKey = (item.MediaId, item.VersionId, item.VersionPartId, item.FilePath);
        if (_synchronizationKey != synchronizationKey)
        {
            await _videoPlaybackService.SetAudioDelayAsync(0, cancellationToken);
            await _videoPlaybackService.SetSubtitleDelayAsync(0, cancellationToken);
            _synchronizationKey = synchronizationKey;
        }
        var resumePosition = item.PlaybackPosition;
        if (item.Kind == MediaLibraryItemKind.Audio)
        {
            await _presentation.CloseCurrentAsync();
            cancellationToken.ThrowIfCancellationRequested();
            _pendingAudioActivation = item;
            if (recovery?.Audio is { } controls)
            {
                await _audioPlaybackService.SetVolumeAsync(controls.Volume, cancellationToken);
                await _audioPlaybackService.SetMutedAsync(controls.IsMuted, cancellationToken);
                await _audioPlaybackService.SetSpeedAsync(controls.Speed, cancellationToken);
            }
            await PlayAudioEntryAsync(item, cancellationToken, startPaused: recovery is not null);
            var state = await _audioPlaybackService.GetPlaybackStateAsync(cancellationToken);
            _audioSnapshot = state;
            SnapshotChanged?.Invoke(this, new(Snapshot));
            var resumedPosition = recovery is not null ? await RestoreAudioAsync(recovery, state, cancellationToken) : await ApplyResumePositionAsync(
                item,
                resumePosition,
                state.Duration,
                state.IsSeekable,
                cancellationToken);
            TrackActivatedItem(
                item,
                resumePosition,
                resumedPosition,
                state.Duration,
                state.IsSeekable);
            _pendingAudioActivation = null;
            if (recovery is null || !recovery.WasStarted) await RecordPlaybackStartedAsync(item, resumedPosition);
            return;
        }

        lock (_queueLock)
        {
            _activeAudioPlaybackRequest = null;
            _activeVideoPath = item.FilePath;
        }
        await _audioPlaybackService.CloseAsync(CancellationToken.None);
        cancellationToken.ThrowIfCancellationRequested();
        await _videoPlaybackService.PrepareLoadAsync(recovery is not null, cancellationToken);
        if (recovery?.Video is { } videoControls)
        {
            await _videoPlaybackService.SetVolumeAsync(videoControls.Volume, cancellationToken);
            await _videoPlaybackService.SetMutedAsync(videoControls.IsMuted, cancellationToken);
            await _videoPlaybackService.SetSpeedAsync(videoControls.Speed, cancellationToken);
            await _videoPlaybackService.SetHardwareDecodingAsync(videoControls.HardwareDecoding, cancellationToken);
            await _videoPlaybackService.SetAudioDelayAsync(videoControls.AudioDelay, cancellationToken);
            await _videoPlaybackService.SetSubtitleDelayAsync(videoControls.SubtitleDelay, cancellationToken);
        }
        try
        {
            await _presentation.ShowPlaylistAsync(
                [(item.Title, item.FilePath)],
                startIndex: 0,
                activationIntent: activationIntent,
                deferForegroundActivation: activationIntent == PlayerActivationIntent.UserInitiated,
                cancellationToken: cancellationToken);
            await TryLoadLinkedSubtitleAsync(item, cancellationToken);
            await ApplyRequestedTrackSelectionAsync(item, cancellationToken);
            var videoState = await _videoPlaybackService.GetPlaybackStateAsync(cancellationToken);
            lock (_queueLock) { _activeVideoSessionId = videoState.SessionId; _videoSnapshot = videoState; }
            SnapshotChanged?.Invoke(this, new(Snapshot));
            var resumedVideoPosition = recovery is not null ? await RestoreVideoAsync(item, recovery, videoState, cancellationToken) : await ApplyResumePositionAsync(
                item,
                resumePosition,
                videoState.Duration,
                videoState.IsSeekable,
                cancellationToken);
            TrackActivatedItem(
                item,
                resumePosition,
                resumedVideoPosition,
                videoState.Duration,
                videoState.IsSeekable);
            if (recovery is null || !recovery.WasStarted) await RecordPlaybackStartedAsync(item, resumedVideoPosition);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var failed = await _videoPlaybackService.GetPlaybackStateAsync(CancellationToken.None);
            lock (_queueLock) { _activeVideoSessionId = failed.SessionId; _videoSnapshot = failed with { Status = VideoPlaybackStatus.Failed, ErrorMessage = ex.Message }; }
            SnapshotChanged?.Invoke(this, new(Snapshot));
            throw;
        }
        finally
        {
            if (activationIntent == PlayerActivationIntent.UserInitiated)
            {
                try
                {
                    await _presentation.RequestCurrentForegroundActivationAsync();
                }
                catch (Exception ex)
                {
                    Debug.WriteLine(
                        $"Failed to request player foreground activation: {ex.Message}");
                }
            }
        }
    }

    private async Task TryLoadLinkedSubtitleAsync(
        PlaybackQueueEntry item,
        CancellationToken cancellationToken)
    {
        var automaticSubtitlePaths = VideoSubtitleSidecar.FindMatches(item.FilePath);
        var availableSubtitlePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var subtitlePath in automaticSubtitlePaths)
        {
            if (!string.IsNullOrWhiteSpace(subtitlePath) && File.Exists(subtitlePath))
            {
                availableSubtitlePaths.Add(Path.GetFullPath(subtitlePath));
            }
        }

        foreach (var subtitlePath in item.AvailableSubtitlePaths ?? [])
        {
            if (!string.IsNullOrWhiteSpace(subtitlePath) && File.Exists(subtitlePath))
            {
                availableSubtitlePaths.Add(Path.GetFullPath(subtitlePath));
            }
        }

        string? preferredSubtitlePath = null;
        if (!string.IsNullOrWhiteSpace(item.PreferredAttachmentPath) &&
            File.Exists(item.PreferredAttachmentPath))
        {
            preferredSubtitlePath = Path.GetFullPath(item.PreferredAttachmentPath);
            availableSubtitlePaths.Add(preferredSubtitlePath);
        }

        if (item.MediaId is { } mediaId)
        {
            var persistedPaths = new HashSet<string>(
                item.AvailableSubtitlePaths ?? [],
                StringComparer.OrdinalIgnoreCase);
            foreach (var automaticSubtitlePath in automaticSubtitlePaths)
            {
                if (!persistedPaths.Contains(automaticSubtitlePath))
                {
                    await PersistDiscoveredLinkedFileAsync(
                        mediaId,
                        item.MediaFileId,
                        automaticSubtitlePath,
                        cancellationToken);
                }
            }
        }

        // Load the explicitly requested subtitle last. External mpv tracks do
        // not expose a stable source path in track-list, so the selection code
        // can reliably identify the requested entry as the final external track.
        var orderedSubtitlePaths = availableSubtitlePaths
            .Where(path => !string.Equals(
                path,
                preferredSubtitlePath,
                StringComparison.OrdinalIgnoreCase))
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (preferredSubtitlePath is not null)
        {
            orderedSubtitlePaths.Add(preferredSubtitlePath);
        }

        foreach (var subtitlePath in orderedSubtitlePaths)
        {
            try
            {
                await _videoPlaybackService.AddSubtitleTrackAsync(
                    subtitlePath,
                    select: false,
                    cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.WriteLine(
                    $"Failed to load linked subtitle '{subtitlePath}': {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Maps a persisted ffprobe stream index to mpv's runtime track id. A
    /// remux can invalidate that mapping; in that case the player keeps its
    /// default selection and playback remains uninterrupted.
    /// </summary>
    private async Task ApplyRequestedTrackSelectionAsync(
        PlaybackQueueEntry item,
        CancellationToken cancellationToken)
    {
        if (item.PreferredAudioFfIndex is null && item.PreferredSubtitleFfIndex is null &&
            !item.DisableSubtitles && string.IsNullOrWhiteSpace(item.PreferredAttachmentPath))
        {
            return;
        }

        try
        {
            var tracks = await _videoPlaybackService.GetTracksAsync(cancellationToken);
            if (item.PreferredAudioFfIndex is { } audioIndex)
            {
                var audio = tracks.FirstOrDefault(track =>
                    track.Type == VideoTrackType.Audio && track.FfIndex == audioIndex);
                if (audio is not null)
                {
                    await _videoPlaybackService.SelectAudioTrackAsync(audio.Id, cancellationToken);
                }
                else
                {
                    Debug.WriteLine($"Requested audio ff-index {audioIndex} is unavailable; using mpv default.");
                    RaiseTrackSelectionFallback(item, TrackSelectionFallbackKind.Audio);
                }
            }

            if (item.DisableSubtitles)
            {
                await _videoPlaybackService.SelectSubtitleTrackAsync(null, cancellationToken);
                return;
            }

            VideoTrackInfo? subtitle = item.PreferredSubtitleFfIndex is { } subtitleIndex
                ? tracks.FirstOrDefault(track =>
                    track.Type == VideoTrackType.Subtitle && track.FfIndex == subtitleIndex)
                : !string.IsNullOrWhiteSpace(item.PreferredAttachmentPath)
                    ? tracks.FirstOrDefault(track =>
                        track.Type == VideoTrackType.Subtitle &&
                        !string.IsNullOrWhiteSpace(track.ExternalPath) &&
                        IsSameMediaPath(track.ExternalPath, item.PreferredAttachmentPath)) ??
                      tracks.LastOrDefault(track =>
                        track.Type == VideoTrackType.Subtitle &&
                        (!string.IsNullOrWhiteSpace(track.ExternalPath) || track.FfIndex is null))
                    : null;
            if (subtitle is not null)
            {
                await _videoPlaybackService.SelectSubtitleTrackAsync(subtitle.Id, cancellationToken);
            }
            else if (item.PreferredSubtitleFfIndex is not null)
            {
                Debug.WriteLine($"Requested subtitle ff-index {item.PreferredSubtitleFfIndex} is unavailable; using mpv default.");
                RaiseTrackSelectionFallback(item, TrackSelectionFallbackKind.Subtitle);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Track selection could not be applied; using mpv default: {ex.Message}");
            RaiseTrackSelectionFallback(item, TrackSelectionFallbackKind.Generic);
        }
    }

    private void RaiseTrackSelectionFallback(
        PlaybackQueueEntry item,
        TrackSelectionFallbackKind kind)
    {
        TrackSelectionFallback?.Invoke(this, new TrackSelectionFallbackEventArgs(item.MediaId, kind));
    }

    private async Task PersistDiscoveredLinkedFileAsync(
        Guid mediaId,
        Guid? mediaFileId,
        string attachmentPath,
        CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var files = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
            // This background discovery starts a new request, independent of an edit draft.
            var library = scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>();
            var detail = await library.GetDetailAsync(mediaId, cancellationToken)
                ?? throw new InvalidOperationException("The linked-file media no longer exists.");
            var original = await files.ReadFileRegistrationConfirmationAsync(
                mediaId,
                detail.Revision,
                attachmentPath,
                Path.GetExtension(attachmentPath).Equals(".lrc", StringComparison.OrdinalIgnoreCase)
                    ? Koukei.Application.Models.MediaFileRole.Lyrics
                    : Koukei.Application.Models.MediaFileRole.Subtitle,
                parentFileId: mediaFileId,
                cancellationToken: cancellationToken);
            await files.RegisterFileAsync(original, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Debug.WriteLine(
                $"Failed to persist linked subtitle '{attachmentPath}': {ex.Message}");
        }
    }

    private async Task PlayAudioEntryAsync(PlaybackQueueEntry item, CancellationToken cancellationToken, bool startPaused = false)
    {
        var request = new AudioPlaybackRequest(
            item.FilePath,
            item.Title,
            Guid.NewGuid(), startPaused);
        lock (_queueLock)
        {
            _activeAudioPlaybackRequest = request;
            _activeVideoPath = null;
        }

        try
        {
            await _audioPlaybackService.PlayAsync(request, cancellationToken);
        }
        catch { throw; }
    }

    private async Task StopEnginesAsync()
    {
        await PersistAndClearActivePlaybackPositionAsync();
        await _audioPlaybackService.CloseAsync(CancellationToken.None);
        await _presentation.CloseCurrentAsync();
    }

    private async Task<PlaybackQueueEntry> ExpandVersionAsync(PlaybackQueueEntry item, CancellationToken cancellationToken)
    {
        if (item.VersionSequenceId is not null || item.MediaId is not { } mediaId || item.VersionId is not { } versionId) return item;
        using var scope = _scopeFactory.CreateScope();
        var parts = await scope.ServiceProvider.GetRequiredService<IMediaFileBus>()
            .GetVersionPlaybackAsync(mediaId, versionId, cancellationToken);
        var entries = parts.Select(part => new PlaybackQueueEntry(part.MediaItemId, part.Title, part.Path, part.Kind,
            part.Artist, part.Album, part.ThumbnailPath, part.PlaybackPosition,
            MediaAttachmentSelector.FindPreferredPath(part.Attachments, part.Kind),
            MediaFileId: part.MediaFileId,
            AvailableSubtitlePaths: MediaAttachmentSelector.FindAllPaths(part.Attachments, part.Kind),
            VersionPartId: part.VersionPartId, VersionId: part.VersionId)).ToArray();
        lock (_queueLock)
        {
            if (_currentIndex < 0 || _currentIndex >= _queue.Count || !PlaybackQueueIdentity.SameSelection(_queue[_currentIndex], item)) return item;
            var expansion = VersionPlaybackQueue.Expand(_queue, _currentIndex, entries);
            var visited = _shuffleVisitedIndices.Where(index => index >= 0 && index < expansion.IndexMap.Count)
                .Select(index => expansion.IndexMap[index]).ToArray();
            for (var index = 0; index < _shufflePreviousHistory.Count; index++) _shufflePreviousHistory[index] = expansion.IndexMap[_shufflePreviousHistory[index]];
            for (var index = 0; index < _shuffleForwardHistory.Count; index++) _shuffleForwardHistory[index] = expansion.IndexMap[_shuffleForwardHistory[index]];
            _queue = expansion.Items.ToList(); _currentIndex = expansion.CurrentIndex;
            _shuffleVisitedIndices.Clear(); _shuffleVisitedIndices.UnionWith(visited);
            _shuffleVisitedIndices.Add(VersionPlaybackQueue.First(_queue, _currentIndex));
            item = _queue[_currentIndex];
        }
        RaisePlaybackQueueChanged();
        return item;
    }

    private async Task<PlaybackQueueEntry> HydrateQueueEntryAsync(
        PlaybackQueueEntry item,
        CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var files = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
            MediaLibraryPlaybackItem? persistedItem;
            if (item.MediaId is { } itemId && item.VersionPartId is { } partId)
            {
                persistedItem = await files.GetPartPlaybackAsync(itemId, partId, cancellationToken);
            }
            else
            {
                var candidates = (await files.GetPlaybackItemsByPathsAsync([item.FilePath], cancellationToken))
                    .Where(candidate => candidate.Kind == item.Kind &&
                        (item.MediaId is null || candidate.MediaItemId == item.MediaId) &&
                        IsSameMediaPath(candidate.Path, item.FilePath)).Take(2).ToArray();
                if (candidates.Length > 1) throw new InvalidOperationException("The file belongs to more than one media identity.");
                persistedItem = candidates.SingleOrDefault();
            }
            if (persistedItem is null)
            {
                return item;
            }

            // Library rows may still contain the first file after another part saved its progress.
            // Only implicit selections follow resume; an explicit part remains the requested part.
            if (item.MediaId is not null && item.VersionPartId is null && persistedItem.VersionId is { } resumeVersion)
            {
                var parts = await files.GetVersionPlaybackAsync(persistedItem.MediaItemId, resumeVersion, cancellationToken);
                persistedItem = parts.FirstOrDefault(part => part.PlaybackPosition is { TotalSeconds: > 0 }) ?? persistedItem;
            }
            var sameFile = IsSameMediaPath(item.FilePath, persistedItem.Path);

            var hydratedItem = item with
            {
                Kind = persistedItem.Kind,
                MediaId = persistedItem.Id,
                FilePath = persistedItem.Path,
                MediaFileId = persistedItem.MediaFileId,
                VersionPartId = persistedItem.VersionPartId,
                VersionId = persistedItem.VersionId,
                Title = string.IsNullOrWhiteSpace(persistedItem.Title)
                    ? item.Title
                    : persistedItem.Title.Trim(),
                Artist = persistedItem.Artist,
                Album = persistedItem.Album,
                ThumbnailPath = persistedItem.ThumbnailPath,
                PlaybackPosition = persistedItem.PlaybackPosition,
                PreferredAttachmentPath = (sameFile ? item.PreferredAttachmentPath : null) ??
                    MediaAttachmentSelector.FindPreferredPath(
                        persistedItem.Attachments,
                        persistedItem.Kind),
                AvailableSubtitlePaths = sameFile && persistedItem.Kind == MediaLibraryItemKind.Audio
                    ? item.AvailableSubtitlePaths
                    : MediaAttachmentSelector.FindAllPaths(
                        persistedItem.Attachments,
                        persistedItem.Kind)
            };
            ReplaceQueueEntryFromLibrary(item, hydratedItem);
            return hydratedItem;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (item.VersionPartId is null)
        {
            Debug.WriteLine($"Failed to hydrate playback data for '{item.FilePath}': {ex.Message}");
            return item;
        }
    }

    private void ReplaceQueueEntryFromLibrary(
        PlaybackQueueEntry originalItem,
        PlaybackQueueEntry hydratedItem)
    {
        var changed = false;
        lock (_queueLock)
        {
            for (var index = 0; index < _queue.Count; index++)
            {
                var queuedItem = _queue[index];
                if (queuedItem.Kind != originalItem.Kind ||
                    queuedItem.MediaId != originalItem.MediaId || queuedItem.VersionPartId != originalItem.VersionPartId ||
                    !IsSameMediaPath(queuedItem.FilePath, originalItem.FilePath))
                {
                    continue;
                }

                var replacement = queuedItem with
                {
                    MediaId = hydratedItem.MediaId,
                    FilePath = hydratedItem.FilePath,
                    MediaFileId = hydratedItem.MediaFileId,
                    VersionPartId = hydratedItem.VersionPartId,
                    VersionId = hydratedItem.VersionId,
                    Title = hydratedItem.Title,
                    Artist = hydratedItem.Artist,
                    Album = hydratedItem.Album,
                    ThumbnailPath = hydratedItem.ThumbnailPath,
                    PlaybackPosition = hydratedItem.PlaybackPosition,
                    PreferredAttachmentPath = hydratedItem.PreferredAttachmentPath,
                    AvailableSubtitlePaths = hydratedItem.AvailableSubtitlePaths
                };
                if (replacement != queuedItem)
                {
                    _queue[index] = replacement;
                    changed = true;
                }
            }
        }

        if (changed)
        {
            RaisePlaybackQueueChanged();
        }
    }

    private async Task<double> ApplyResumePositionAsync(
        PlaybackQueueEntry item,
        TimeSpan? resumePosition,
        double duration,
        bool isSeekable,
        CancellationToken cancellationToken)
    {
        if (resumePosition is not { } position ||
            position < MinimumResumePosition)
        {
            return 0;
        }

        var seconds = Math.Max(0, position.TotalSeconds);
        if (duration > 0 && seconds >= Math.Max(0, duration - CompletedMediaMargin.TotalSeconds))
        {
            await ClearStoredPlaybackPositionAsync(item.MediaId, item.VersionPartId, cancellationToken);
            return 0;
        }

        if (!isSeekable || duration <= 0)
        {
            return 0;
        }

        try
        {
            if (item.Kind == MediaLibraryItemKind.Audio)
            {
                await _audioPlaybackService.SeekAbsoluteAsync(seconds, cancellationToken);
            }
            else
            {
                await _videoPlaybackService.SeekAbsoluteAsync(seconds, cancellationToken);
            }
            return seconds;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to resume '{item.FilePath}' at {seconds:0.###} seconds: {ex.Message}");
            return 0;
        }
    }

    private void TrackActivatedItem(
        PlaybackQueueEntry item,
        TimeSpan? requestedResumePosition,
        double appliedPosition,
        double duration,
        bool isSeekable)
    {
        PendingPlaybackResume? pendingResume = null;
        if (requestedResumePosition is { } requestedPosition &&
            requestedPosition >= MinimumResumePosition &&
            appliedPosition < MinimumResumePosition.TotalSeconds &&
            (duration <= 0 ||
             requestedPosition.TotalSeconds <
             Math.Max(0, duration - CompletedMediaMargin.TotalSeconds)))
        {
            pendingResume = new PendingPlaybackResume(
                item.MediaId,
                item.VersionPartId,
                item.FilePath,
                item.Kind,
                requestedPosition.TotalSeconds);
        }

        lock (_progressLock)
        {
            _activeProgress = new ActivePlaybackProgress(
                item.MediaId,
                item.VersionPartId,
                item.FilePath,
                item.Kind,
                Math.Max(
                    0,
                    pendingResume?.Position ?? appliedPosition),
                Math.Max(0, duration));
            _pendingResume = pendingResume;
            _lastPositionPersistedAt = DateTimeOffset.UtcNow;
        }

        QueuePendingResumeIfReady(item.Kind, duration, isSeekable);
    }

    private async Task RecordPlaybackStartedAsync(
        PlaybackQueueEntry item,
        double resumedPosition)
    {
        if (item.MediaId is not { } mediaId)
        {
            return;
        }

        try
        {
            using var scope = _scopeFactory.CreateScope();
            var library = scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>();
            TimeSpan? position = resumedPosition >= MinimumResumePosition.TotalSeconds
                ? TimeSpan.FromSeconds(resumedPosition)
                : null;
            if (item.VersionPartId is { } partId)
            {
                await library.RecordPartPlayedAsync(mediaId, partId, position);
            }
            else
            {
                await library.RecordPlayedAsync(mediaId);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to record playback for '{item.FilePath}': {ex.Message}");
        }
    }

    private void UpdateActivePlaybackProgress(
        MediaLibraryItemKind kind,
        double position,
        double duration,
        bool isSeekable,
        bool persistImmediately)
    {
        if (!double.IsFinite(position) || !double.IsFinite(duration))
        {
            return;
        }

        var shouldPersist = persistImmediately;
        lock (_progressLock)
        {
            if (_activeProgress is not { } active || active.Kind != kind)
            {
                return;
            }

            var hasPendingResume = _pendingResume is { } pending &&
                pending.Kind == kind &&
                IsSameMediaPath(pending.FilePath, active.FilePath);
            _activeProgress = active with
            {
                Position = hasPendingResume
                    ? active.Position
                    : Math.Max(0, position),
                Duration = Math.Max(0, duration)
            };
            shouldPersist |= DateTimeOffset.UtcNow - _lastPositionPersistedAt >=
                PlaybackPositionSaveInterval;
        }

        QueuePendingResumeIfReady(kind, duration, isSeekable);

        if (shouldPersist &&
            Interlocked.CompareExchange(ref _positionSaveQueued, 1, 0) == 0)
        {
            _ = PersistActivePlaybackPositionAsync();
        }
    }

    private void QueuePendingResumeIfReady(
        MediaLibraryItemKind kind,
        double duration,
        bool isSeekable)
    {
        if (!isSeekable || duration <= 0)
        {
            return;
        }

        PendingPlaybackResume? pendingResume;
        lock (_progressLock)
        {
            pendingResume = _pendingResume;
            if (pendingResume is null ||
                pendingResume.Kind != kind ||
                _activeProgress is not { } active ||
                active.Kind != kind ||
                !IsSameMediaPath(active.FilePath, pendingResume.FilePath))
            {
                return;
            }
        }

        if (Interlocked.CompareExchange(ref _pendingResumeApplyQueued, 1, 0) == 0)
        {
            _ = ApplyPendingResumeAsync(pendingResume, duration);
        }
    }

    private async Task ApplyPendingResumeAsync(
        PendingPlaybackResume pendingResume,
        double observedDuration)
    {
        var acquiredPlaybackGate = false;
        try
        {
            await _playbackGate.WaitAsync();
            acquiredPlaybackGate = true;

            double duration;
            lock (_progressLock)
            {
                if (_pendingResume != pendingResume ||
                    _activeProgress is not { } active ||
                    active.Kind != pendingResume.Kind ||
                    !IsSameMediaPath(active.FilePath, pendingResume.FilePath))
                {
                    return;
                }

                duration = active.Duration > 0
                    ? active.Duration
                    : Math.Max(0, observedDuration);
            }

            if (duration > 0 &&
                pendingResume.Position >=
                Math.Max(0, duration - CompletedMediaMargin.TotalSeconds))
            {
                lock (_progressLock)
                {
                    if (_pendingResume == pendingResume &&
                        _activeProgress is { } active)
                    {
                        _pendingResume = null;
                        _activeProgress = active with { Position = 0, Duration = duration };
                    }
                }
                await ClearStoredPlaybackPositionAsync(pendingResume.MediaId, pendingResume.VersionPartId);
                return;
            }

            if (pendingResume.Kind == MediaLibraryItemKind.Audio)
            {
                await _audioPlaybackService.SeekAbsoluteAsync(
                    pendingResume.Position,
                    CancellationToken.None);
            }
            else
            {
                await _videoPlaybackService.SeekAbsoluteAsync(
                    pendingResume.Position,
                    CancellationToken.None);
            }

            lock (_progressLock)
            {
                if (_pendingResume == pendingResume &&
                    _activeProgress is { } active)
                {
                    _pendingResume = null;
                    _activeProgress = active with
                    {
                        Position = pendingResume.Position,
                        Duration = duration
                    };
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine(
                $"Failed to apply deferred resume for '{pendingResume.FilePath}': {ex.Message}");
        }
        finally
        {
            if (acquiredPlaybackGate)
            {
                _playbackGate.Release();
            }
            Interlocked.Exchange(ref _pendingResumeApplyQueued, 0);
        }
    }

    private async Task PersistActivePlaybackPositionAsync()
    {
        try
        {
            ActivePlaybackProgress? snapshot;
            lock (_progressLock)
            {
                snapshot = _activeProgress;
            }
            await PersistPlaybackPositionAsync(snapshot);
        }
        finally
        {
            Interlocked.Exchange(ref _positionSaveQueued, 0);
        }
    }

    private async Task PersistAndClearActivePlaybackPositionAsync()
    {
        ActivePlaybackProgress? snapshot;
        lock (_progressLock)
        {
            snapshot = _activeProgress;
            _activeProgress = null;
            _pendingResume = null;
        }
        await PersistPlaybackPositionAsync(snapshot);
    }

    private async Task PersistPlaybackPositionAsync(ActivePlaybackProgress? snapshot)
    {
        if (snapshot?.MediaId is not { } mediaId)
        {
            return;
        }

        await _progressPersistenceGate.WaitAsync();
        try
        {
            var position = GetPersistedPosition(snapshot);
            using var scope = _scopeFactory.CreateScope();
            var library = scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>();
            if (snapshot.VersionPartId is { } partId)
            {
                await library.SetPartPlaybackPositionAsync(mediaId, partId, position);
            }
            UpdateQueuePlaybackPosition(mediaId, snapshot.VersionPartId, position);
            lock (_progressLock)
            {
                _lastPositionPersistedAt = DateTimeOffset.UtcNow;
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to save playback position for '{snapshot.FilePath}': {ex.Message}");
        }
        finally
        {
            _progressPersistenceGate.Release();
        }
    }

    private static TimeSpan? GetPersistedPosition(ActivePlaybackProgress snapshot)
    {
        if (snapshot.Position < MinimumResumePosition.TotalSeconds)
        {
            return null;
        }

        if (snapshot.Duration > 0 &&
            snapshot.Position >= Math.Max(
                0,
                snapshot.Duration - CompletedMediaMargin.TotalSeconds))
        {
            return null;
        }

        return TimeSpan.FromSeconds(Math.Max(0, snapshot.Position));
    }

    private async Task ClearStoredPlaybackPositionAsync(
        Guid? mediaId,
        Guid? versionPartId = null,
        CancellationToken cancellationToken = default)
    {
        if (mediaId is not { } id)
        {
            return;
        }

        var acquiredPersistenceGate = false;
        try
        {
            await _progressPersistenceGate.WaitAsync(cancellationToken);
            acquiredPersistenceGate = true;
            using var scope = _scopeFactory.CreateScope();
            var library = scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>();
            if (versionPartId is { } partId)
            {
                await library.SetPartPlaybackPositionAsync(id, partId, position: null, cancellationToken);
            }
            UpdateQueuePlaybackPosition(id, versionPartId, position: null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to clear playback position for '{id}': {ex.Message}");
        }
        finally
        {
            if (acquiredPersistenceGate)
            {
                _progressPersistenceGate.Release();
            }
        }
    }

    private void UpdateQueuePlaybackPosition(Guid mediaId, Guid? partId, TimeSpan? position)
    {
        if (partId is null) return;
        lock (_queueLock)
        {
            var versionId = _queue.FirstOrDefault(entry => entry.MediaId == mediaId && entry.VersionPartId == partId)?.VersionId;
            for (var index = 0; index < _queue.Count; index++)
            {
                var entry = _queue[index];
                if (entry.MediaId != mediaId) continue;
                if (entry.VersionPartId == partId)
                    _queue[index] = entry with { PlaybackPosition = position };
                else if (versionId is not null && entry.VersionId == versionId)
                    _queue[index] = entry with { PlaybackPosition = null };
            }
        }
    }
    private void AudioPlaybackService_StateChanged(
        object? sender,
        AudioPlaybackStateChangedEventArgs args)
    {
        lock (_queueLock) {
            if (_activeAudioPlaybackRequest is null) return;
            if (args.State.Status == AudioPlaybackStatus.Loading) _activeAudioPlaybackRequest = _activeAudioPlaybackRequest with { SessionId = args.State.SessionId };
            if (_activeAudioPlaybackRequest.SessionId != args.State.SessionId) return;
            _audioSnapshot = args.State;
        }
        UpdateActivePlaybackProgress(
            MediaLibraryItemKind.Audio,
            args.State.Position,
            args.State.Duration,
            args.State.IsSeekable,
            persistImmediately: args.State.Status == AudioPlaybackStatus.Paused);
        SnapshotChanged?.Invoke(this, new(Snapshot));
        if (_pendingAudioActivation is not null && args.State.Status is AudioPlaybackStatus.Playing or AudioPlaybackStatus.Paused)
            _ = CompletePendingAudioActivationAsync();
    }

    private void VideoPlaybackService_PlaybackStateChanged(
        object? sender,
        VideoPlaybackStateChangedEventArgs args)
    {
        lock (_queueLock)
        {
            if (_activeVideoSessionId == Guid.Empty && _activeVideoPath is not null &&
                args.State.Status == VideoPlaybackStatus.Loading && _activePlaybackGeneration == _activationGeneration)
                _activeVideoSessionId = args.State.SessionId;
            if (args.State.SessionId != _activeVideoSessionId || _activeVideoPath is null) return;
        }
        _videoSnapshot = args.State;
        SnapshotChanged?.Invoke(this, new(Snapshot));
        UpdateActivePlaybackProgress(
            MediaLibraryItemKind.Video,
            args.State.Position,
            args.State.Duration,
            args.State.IsSeekable,
            persistImmediately: args.State.IsPaused);
    }

    private void VideoPlaybackService_PlaybackClosed(object? sender, VideoPlaybackClosedEventArgs args)
    {
        ActivePlaybackProgress? closedProgress;
        lock (_queueLock)
        {
            if (args.SessionId != _activeVideoSessionId) return;
            _activeVideoSessionId = Guid.Empty;
            _activeVideoPath = null;
            _videoSnapshot = null;
            if (_currentIndex >= 0 && _currentIndex < _queue.Count && _queue[_currentIndex].Kind == MediaLibraryItemKind.Video)
                _currentIndex = -1;
        }
        lock (_progressLock)
        {
            closedProgress = _activeProgress;
            if (closedProgress?.Kind == MediaLibraryItemKind.Video)
            {
                if (_pendingResume is null)
                    closedProgress = closedProgress with { Position = args.State.Position, Duration = args.State.Duration };
                _activeProgress = null;
                _pendingResume = null;
            }
            else closedProgress = null;
        }
        var persistence = PersistPlaybackPositionAsync(closedProgress);
        lock (_progressLock) _videoClosePersistence = Task.WhenAll(_videoClosePersistence, persistence);
        RaisePlaybackQueueChanged();
        SnapshotChanged?.Invoke(this, new(Snapshot));
    }

    private PlaybackQueueEntry? SelectNavigationTargetNoLock(
        PlaybackNavigationDirection direction)
    {
        if (_queue.Count == 0)
        {
            return null;
        }

        var adjacent = VersionPlaybackQueue.Adjacent(_queue, _currentIndex, direction == PlaybackNavigationDirection.Next ? 1 : -1);
        var targetIndex = adjacent >= 0 ? adjacent : _isShuffleEnabled
            ? SelectShuffleTargetIndexNoLock(direction)
            : SelectLinearTargetIndexNoLock(direction);
        if (targetIndex < 0 || targetIndex >= _queue.Count)
        {
            return null;
        }

        _currentIndex = targetIndex;
        _shuffleVisitedIndices.Add(targetIndex);
        return _queue[targetIndex];
    }

    private int SelectLinearTargetIndexNoLock(PlaybackNavigationDirection direction)
    {
        if (_currentIndex < 0 || _currentIndex >= _queue.Count)
        {
            return direction == PlaybackNavigationDirection.Next ? 0 : -1;
        }
        if (direction == PlaybackNavigationDirection.Previous)
        {
            if (_currentIndex > 0)
            {
                return _currentIndex - 1;
            }
            return _repeatMode == AudioRepeatMode.All ? _queue.Count - 1 : -1;
        }
        if (_currentIndex + 1 < _queue.Count)
        {
            return _currentIndex + 1;
        }
        return _repeatMode == AudioRepeatMode.All ? 0 : -1;
    }

    private int SelectShuffleTargetIndexNoLock(PlaybackNavigationDirection direction)
    {
        if (direction == PlaybackNavigationDirection.Previous)
        {
            if (!TryPopHistoryIndex(_shufflePreviousHistory, out var previousIndex))
            {
                return VersionPlaybackQueue.UnitCount(_queue) == 1 && _repeatMode == AudioRepeatMode.All ? _queue.Count - 1 : -1;
            }
            PushHistoryIndex(_shuffleForwardHistory, _currentIndex);
            _shuffleVisitedIndices.Add(previousIndex);
            return previousIndex;
        }

        if (TryPopHistoryIndex(_shuffleForwardHistory, out var forwardIndex))
        {
            PushHistoryIndex(_shufflePreviousHistory, _currentIndex);
            _shuffleVisitedIndices.Add(forwardIndex);
            return forwardIndex;
        }

        var targetIndex = ChooseUnvisitedShuffleIndexNoLock();
        if (targetIndex < 0 && _repeatMode == AudioRepeatMode.All)
        {
            _shuffleVisitedIndices.Clear();
            targetIndex = ChooseUnvisitedShuffleIndexNoLock();
            if (targetIndex < 0 && _queue.Count > 0)
            {
                targetIndex = VersionPlaybackQueue.First(_queue, Math.Max(0, _currentIndex));
            }
        }
        if (targetIndex < 0)
        {
            return -1;
        }

        _shuffleForwardHistory.Clear();
        if (targetIndex != _currentIndex)
        {
            PushHistoryIndex(_shufflePreviousHistory, _currentIndex);
        }
        _shuffleVisitedIndices.Add(targetIndex);
        return targetIndex;
    }

    private int ChooseUnvisitedShuffleIndexNoLock()
    {
        var selectedIndex = -1;
        var candidateCount = 0;
        for (var index = 0; index < _queue.Count; index++)
        {
            if (!VersionPlaybackQueue.IsShuffleCandidate(_queue, _currentIndex, index, _shuffleVisitedIndices))
            {
                continue;
            }
            candidateCount++;
            if (Random.Shared.Next(candidateCount) == 0)
            {
                selectedIndex = index;
            }
        }
        return selectedIndex;
    }

    private bool CanNavigateNoLock(PlaybackNavigationDirection direction)
    {
        if (_queue.Count == 0)
        {
            return false;
        }
        if (VersionPlaybackQueue.Adjacent(_queue, _currentIndex, direction == PlaybackNavigationDirection.Next ? 1 : -1) >= 0) return true;
        if (!_isShuffleEnabled)
        {
            if (_currentIndex < 0 || _currentIndex >= _queue.Count)
            {
                return direction == PlaybackNavigationDirection.Next;
            }
            if (direction == PlaybackNavigationDirection.Previous)
            {
                return _currentIndex > 0 || _repeatMode == AudioRepeatMode.All;
            }
            return _currentIndex + 1 < _queue.Count || _repeatMode == AudioRepeatMode.All;
        }
        if (direction == PlaybackNavigationDirection.Previous)
        {
            return _shufflePreviousHistory.Count > 0 ||
                (VersionPlaybackQueue.UnitCount(_queue) == 1 && _repeatMode == AudioRepeatMode.All);
        }
        if (_shuffleForwardHistory.Count > 0)
        {
            return true;
        }
        for (var index = 0; index < _queue.Count; index++)
        {
            if (VersionPlaybackQueue.IsShuffleCandidate(_queue, _currentIndex, index, _shuffleVisitedIndices))
            {
                return true;
            }
        }
        return _repeatMode == AudioRepeatMode.All;
    }

    private void ResetShuffleStateNoLock()
    {
        _shuffleVisitedIndices.Clear();
        _shufflePreviousHistory.Clear();
        _shuffleForwardHistory.Clear();
        if (_currentIndex >= 0 && _currentIndex < _queue.Count)
        {
            _shuffleVisitedIndices.Add(_currentIndex);
        }
    }

    private static bool TryPopHistoryIndex(List<int> history, out int index)
    {
        if (history.Count == 0)
        {
            index = -1;
            return false;
        }
        var lastIndex = history.Count - 1;
        index = history[lastIndex];
        history.RemoveAt(lastIndex);
        return true;
    }

    private static void PushHistoryIndex(List<int> history, int index)
    {
        if (index < 0)
        {
            return;
        }
        if (history.Count == MaximumShuffleHistoryLength)
        {
            history.RemoveAt(0);
        }
        history.Add(index);
    }

    private void InvalidateActivePlaybackNoLock()
    {
        _completedPlaybackSessionId = Guid.Empty;
        _activeAudioPlaybackRequest = null;
        _pendingAudioActivation = null;
        _audioSnapshot = null;
        _videoSnapshot = null;
        _activeVideoPath = null;
        _activeVideoSessionId = Guid.Empty;
    }

    private void RaisePlaybackQueueChanged() {
        lock (_queueLock) _queueProjection = default;
        PlaybackQueueChanged?.Invoke(this, EventArgs.Empty);
        SnapshotChanged?.Invoke(this, new(Snapshot));
    }

    private async void AudioPlaybackService_PlaybackEnded(
        object? sender,
        AudioPlaybackEndedEventArgs args)
    {
        await Task.Yield();
        await ContinueAfterPlaybackEndedAsync(
            MediaLibraryItemKind.Audio,
            args.Request.FilePath,
            args.Request);
    }

    private async void VideoPlaybackService_PlaybackEnded(
        object? sender,
        VideoPlaybackEndedEventArgs args)
    {
        await Task.Yield();
        await ContinueAfterPlaybackEndedAsync(
            MediaLibraryItemKind.Video,
            args.FilePath,
            audioRequest: null, videoSessionId: args.SessionId);
    }

    private async Task ContinueAfterPlaybackEndedAsync(
        MediaLibraryItemKind kind,
        string filePath,
        AudioPlaybackRequest? audioRequest, Guid videoSessionId = default)
    {
        CancellationTokenSource activation;
        lock (_queueLock)
        {
            var sessionId = kind == MediaLibraryItemKind.Audio ? audioRequest?.SessionId ?? Guid.Empty : videoSessionId;
            if (_activePlaybackGeneration != _activationGeneration || sessionId == Guid.Empty ||
                _completedPlaybackSessionId == sessionId ||
                (kind == MediaLibraryItemKind.Audio ? !IsSameAudioPlayback(_activeAudioPlaybackRequest, audioRequest)
                    : _activeVideoSessionId != videoSessionId)) return;
            _completedPlaybackSessionId = sessionId;
            activation = BeginActivation(CancellationToken.None);
        }
        using var continuation = activation;
        var token = continuation.Token;
        var entered = false;
        try
        {
            await _playbackGate.WaitAsync(token);
            entered = true;
            var isCurrentPlayback = false;
            var repeatCurrent = false;
            PlaybackQueueEntry? completedItem = null;
            lock (_queueLock)
            {
                isCurrentPlayback = _currentIndex >= 0 &&
                    _currentIndex < _queue.Count &&
                    _queue[_currentIndex].Kind == kind &&
                    IsSameMediaPath(_queue[_currentIndex].FilePath, filePath) &&
                    (kind == MediaLibraryItemKind.Audio
                        ? IsSameAudioPlayback(_activeAudioPlaybackRequest, audioRequest)
                        : _activeVideoSessionId == videoSessionId && IsSameMediaPath(_activeVideoPath, filePath));
                repeatCurrent = isCurrentPlayback && _repeatMode == AudioRepeatMode.One;
                if (isCurrentPlayback)
                {
                    completedItem = _queue[_currentIndex];
                    if (_audioSnapshot is { } audio) _audioSnapshot = audio with { Status = AudioPlaybackStatus.Stopped };
                    if (_videoSnapshot is { } video) _videoSnapshot = video with { Status = VideoPlaybackStatus.Stopped, IsPaused = true };
                }
            }

            if (!isCurrentPlayback)
            {
                return;
            }

            lock (_progressLock)
            {
                _activeProgress = null;
                _pendingResume = null;
            }
            await ClearStoredPlaybackPositionAsync(completedItem?.MediaId, completedItem?.VersionPartId);
            token.ThrowIfCancellationRequested();
            SnapshotChanged?.Invoke(this, new(Snapshot));

            var sequenceTarget = -1;
            lock (_queueLock)
            {
                sequenceTarget = VersionPlaybackQueue.CompletionTarget(_queue, _currentIndex, repeatCurrent);
                if (sequenceTarget >= 0) _currentIndex = sequenceTarget;
            }
            if (sequenceTarget >= 0)
            {
                RaisePlaybackQueueChanged();
                await ReplayCurrentCoreAsync(PlayerActivationIntent.BackgroundContinuation, token);
            }
            else if (repeatCurrent)
            {
                await ReplayCurrentCoreAsync(
                    PlayerActivationIntent.BackgroundContinuation,
                    token);
            }
            else
            {
                await NavigateCoreAsync(
                    PlaybackNavigationDirection.Next,
                    PlayerActivationIntent.BackgroundContinuation,
                    token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to continue the playback queue: {ex}");
        }
        finally
        {
            if (entered) _playbackGate.Release();
        }
    }

    private static bool IsSameAudioPlayback(
        AudioPlaybackRequest? activeRequest,
        AudioPlaybackRequest? endedRequest)
    {
        if (activeRequest is null || endedRequest is null)
        {
            return false;
        }

        if (activeRequest.SessionId != Guid.Empty || endedRequest.SessionId != Guid.Empty)
        {
            return activeRequest.SessionId != Guid.Empty &&
                activeRequest.SessionId == endedRequest.SessionId;
        }

        return string.Equals(
            activeRequest.FilePath,
            endedRequest.FilePath,
            StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSameMediaPath(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
        {
            return false;
        }
        if (string.Equals(left, right, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        try
        {
            return string.Equals(
                Path.GetFullPath(left),
                Path.GetFullPath(right),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is
            ArgumentException or
            NotSupportedException or
            PathTooLongException)
        {
            return false;
        }
    }

    private static bool IsPathUnderRoot(string? candidatePath, string rootPath)
    {
        if (string.IsNullOrWhiteSpace(candidatePath))
        {
            return false;
        }

        try
        {
            var normalizedRoot = Path.GetFullPath(rootPath)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) +
                Path.DirectorySeparatorChar;
            return Path.GetFullPath(candidatePath).StartsWith(
                normalizedRoot,
                StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private void SetPlaybackOptions(bool? isShuffleEnabled, AudioRepeatMode? repeatMode)
    {
        bool shuffleSnapshot;
        AudioRepeatMode repeatSnapshot;
        lock (_queueLock)
        {
            var nextShuffle = isShuffleEnabled ?? _isShuffleEnabled;
            var nextRepeat = repeatMode ?? _repeatMode;
            if (nextShuffle == _isShuffleEnabled && nextRepeat == _repeatMode)
            {
                return;
            }
            var shuffleChanged = nextShuffle != _isShuffleEnabled;
            _isShuffleEnabled = nextShuffle;
            _repeatMode = nextRepeat;
            if (shuffleChanged)
            {
                ResetShuffleStateNoLock();
            }
            shuffleSnapshot = _isShuffleEnabled;
            repeatSnapshot = _repeatMode;
        }

        SavePlaybackOptions(shuffleSnapshot, repeatSnapshot);
        AudioPlaybackOptionsChanged?.Invoke(this, EventArgs.Empty);
        RaisePlaybackQueueChanged();
    }

    private (bool IsShuffleEnabled, AudioRepeatMode RepeatMode) LoadPlaybackOptions() => _preferences.Load();
    private void SavePlaybackOptions(bool shuffle, AudioRepeatMode repeatMode) => _preferences.Save(shuffle, repeatMode);

    private sealed record ActivePlaybackProgress(
        Guid? MediaId,
        Guid? VersionPartId,
        string FilePath,
        MediaLibraryItemKind Kind,
        double Position,
        double Duration);

    private sealed record PendingPlaybackResume(
        Guid? MediaId,
        Guid? VersionPartId,
        string FilePath,
        MediaLibraryItemKind Kind,
        double Position);

    private enum PlaybackNavigationDirection
    {
        Previous,
        Next
    }
}

public sealed class PlaybackQueueItem(
    Guid? mediaId,
    string title,
    string filePath,
    MediaLibraryItemKind kind,
    bool isCurrent,
    string? artist,
    string? album,
    string? thumbnailPath,
    TimeSpan? playbackPosition,
    string? preferredAttachmentPath)
{
    public Guid QueueEntryId { get; init; }
    public Guid? MediaId { get; } = mediaId;

    public string Title { get; } = string.IsNullOrWhiteSpace(title)
        ? Path.GetFileNameWithoutExtension(filePath)
        : title;

    public string FilePath { get; } = filePath;

    public MediaLibraryItemKind Kind { get; } = kind;

    public bool IsCurrent { get; } = isCurrent;

    public string? Artist { get; } = artist;

    public string? Album { get; } = album;

    public string? ThumbnailPath { get; } = thumbnailPath;

    public TimeSpan? PlaybackPosition { get; } = playbackPosition;

    public string? PreferredAttachmentPath { get; } = preferredAttachmentPath;
}

// Retained for PlayerWindow's internal mpv playlist bookkeeping. The public
// application queue is PlaybackQueueItem and may contain both media kinds.
public sealed class VideoQueueItem(string title, string filePath, bool isCurrent)
{
    public string Title { get; } = title;

    public string FilePath { get; } = filePath;

    public bool IsCurrent { get; } = isCurrent;
}
