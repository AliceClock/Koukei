using Koukei.Application.Models;

namespace Koukei.Application.Playback;

public sealed partial class PlaybackCoordinator
{
    private readonly PlaybackQueueState _queue = new();

    public bool IsShuffleEnabled
    {
        get
        {
            lock (_queueLock)
            {
                return _queue.IsShuffleEnabled;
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
                return _queue.RepeatMode;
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
        get { lock (_queueLock) return _queue.Navigation.Previous; }
    }

    public bool CanPlayNext
    {
        get { lock (_queueLock) return _queue.Navigation.Next; }
    }

    public IReadOnlyList<PlaybackQueueItem> PlaybackQueue
    {
        get { lock (_queueLock) return _queue.Rows; }
    }

    public Task PlayItemAsync(PlaybackQueueEntry item, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        return SelectAndPlayAsync(() => _queue.SelectOrAppend(item), cancellationToken);
    }

    public Task PlayPlaylistAsync(
        IReadOnlyList<PlaybackQueueEntry> items,
        int startIndex = 0,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0) return Task.CompletedTask;
        if (startIndex < 0 || startIndex >= items.Count)
            throw new ArgumentOutOfRangeException(nameof(startIndex));
        return SelectAndPlayAsync(() =>
        {
            _queue.Replace(items, startIndex);
            return _queue.Current;
        }, cancellationToken);
    }

    public Task EnqueueItemAsync(
        PlaybackQueueEntry item,
        CancellationToken cancellationToken = default) =>
        EnqueuePlaylistAsync([item], cancellationToken);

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

        lock (_queueLock) _queue.Enqueue(items);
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

        return PlayPlaylistAsync(
            context.Items,
            context.StartIndex,
            cancellationToken);
    }

    public Task PlayQueueItemAsync(Guid queueEntryId, CancellationToken cancellationToken = default) =>
        SelectAndPlayAsync(() => _queue.Select(queueEntryId), cancellationToken, queueEntryId);

    internal Task PlayInBackgroundAsync(Guid id) =>
        SelectAndPlayAsync(() => _queue.Select(id), default, id, PlayerActivationIntent.BackgroundContinuation);

    private async Task SelectAndPlayAsync(
        Func<PlaybackQueueEntry?> select,
        CancellationToken cancellationToken,
        Guid? requiredEntry = null,
        PlayerActivationIntent intent = PlayerActivationIntent.UserInitiated)
    {
        ActivationRequest request;
        lock (_queueLock)
        {
            // A realized row may outlive an edit. It must not interrupt a newer load.
            cancellationToken.ThrowIfCancellationRequested();
            if (requiredEntry is { } id && !_queue.Contains(id)) return;
            request = BeginActivation(cancellationToken);
        }

        using var activation = request;
        cancellationToken = activation.Token;
        await _playbackGate.WaitAsync(cancellationToken);
        try
        {
            PlaybackQueueEntry? item;
            lock (_queueLock)
            {
                cancellationToken.ThrowIfCancellationRequested();
                item = select();
                if (item is null) return;
                InvalidateActivePlaybackNoLock();
            }

            RaisePlaybackQueueChanged();
            await ActivateItemAsync(
                item,
                intent,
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

    public string[] LocalQueueFiles()
    {
        lock (_queueLock) return _queue.LocalFiles();
    }

    public Guid? Neighbor(Guid entry, int direction)
    {
        lock (_queueLock) return _queue.Neighbor(entry, direction);
    }

    public void TrimQueue(bool keepOnlyCurrent)
    {
        lock (_queueLock) if (!_queue.Trim(keepOnlyCurrent)) return;
        RaisePlaybackQueueChanged();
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
            if (!_queue.Move(queueEntryId, targetQueueEntryId, placement)) return Task.CompletedTask;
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
            if (_queue.Current?.QueueEntryId != queueEntryId)
            {
                if (!_queue.Remove(queueEntryId)) return;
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
            bool stopPlayback;
            lock (_queueLock)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var removedCurrent = _queue.Current?.QueueEntryId == queueEntryId;
                if (!_queue.Remove(queueEntryId)) return;
                stopPlayback = _queue.IsEmpty || (removedCurrent && replacement is null);
                if (removedCurrent)
                {
                    replacement = _queue.Current;
                    InvalidateActivePlaybackNoLock();
                }
            }

            RaisePlaybackQueueChanged();
            if (stopPlayback)
            {
                await StopEnginesAsync();
            }
            else if (replacement is not null)
            {
                await ActivateItemAsync(
                    replacement,
                    PlayerActivationIntent.BackgroundContinuation,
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
        cancellationToken.ThrowIfCancellationRequested();
        CancelActivation();
        await _playbackGate.WaitAsync(cancellationToken);
        try
        {
            lock (_queueLock)
            {
                _queue.Replace([], -1);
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

    private async Task NavigateAsync(
        PlaybackNavigationDirection direction,
        CancellationToken cancellationToken,
        PlayerActivationIntent activationIntent)
    {
        lock (_queueLock)
        {
            var navigation = _queue.Navigation;
            if (direction == PlaybackNavigationDirection.Next ? !navigation.Next : !navigation.Previous) return;
        }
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

    internal event EventHandler? LocalFilesUnavailable;

    internal void MarkUnavailable(string path)
    {
        lock (_queueLock) if (!_queue.MarkUnavailable(path)) return;
        RaisePlaybackQueueChanged();
        LocalFilesUnavailable?.Invoke(this, EventArgs.Empty);
    }

    private async Task<bool> NavigateCoreAsync(
        PlaybackNavigationDirection direction,
        PlayerActivationIntent activationIntent,
        CancellationToken cancellationToken)
    {
        // Check the planned successor without moving the cursor or consuming shuffle history.
        // Each missing path is retired once, including duplicates on disconnected drives.
        PlaybackQueueEntry? item;
        bool currentIndexChanged;
        var skipped = false;
        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                PlaybackQueueEntry? candidate;
                lock (_queueLock) candidate = _queue.PreviewNavigation(direction);
                if (candidate is null) return false;
                var available = !candidate.IsLocalFile || await Task.Run(() => File.Exists(candidate.FilePath), cancellationToken);
                lock (_queueLock)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (_queue.PreviewNavigation(direction)?.QueueEntryId != candidate.QueueEntryId) continue;
                    if (!available)
                    {
                        if (!_queue.MarkUnavailable(candidate.FilePath)) return false;
                        skipped = true;
                        continue;
                    }
                    var previousIndex = _queue.CurrentIndex;
                    item = _queue.Navigate(direction);
                    if (item is null) return false;
                    currentIndexChanged = previousIndex != _queue.CurrentIndex;
                    InvalidateActivePlaybackNoLock();
                    break;
                }
            }
        }
        finally
        {
            if (skipped)
            {
                RaisePlaybackQueueChanged();
                LocalFilesUnavailable?.Invoke(this, EventArgs.Empty);
            }
        }
        if (currentIndexChanged && !skipped)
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
        PlaybackQueueEntry? item;
        lock (_queueLock)
        {
            cancellationToken.ThrowIfCancellationRequested();
            item = _queue.Current;
            if (item is not null)
            {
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

    private void SetPlaybackOptions(bool? isShuffleEnabled, AudioRepeatMode? repeatMode)
    {
        bool shuffleSnapshot;
        AudioRepeatMode repeatSnapshot;
        lock (_queueLock)
        {
            var nextShuffle = isShuffleEnabled ?? _queue.IsShuffleEnabled;
            var nextRepeat = repeatMode ?? _queue.RepeatMode;
            if (nextShuffle == _queue.IsShuffleEnabled && nextRepeat == _queue.RepeatMode)
            {
                return;
            }
            _queue.SetOptions(nextShuffle, nextRepeat);
            shuffleSnapshot = nextShuffle;
            repeatSnapshot = nextRepeat;
        }

        _preferences.Save(shuffleSnapshot, repeatSnapshot);
        AudioPlaybackOptionsChanged?.Invoke(this, EventArgs.Empty);
        RaisePlaybackQueueChanged();
    }

    private void RaisePlaybackQueueChanged()
    {
        bool cancelTimer;
        lock (_queueLock)
            cancelTimer = SleepMinutes != 0 && (_queue.Current is null || _stopAfter is { } target && target != _queue.Current.QueueEntryId);
        if (cancelTimer) SetSleepTimer(0);
        RefreshPreparedAudio();
        PlaybackQueueChanged?.Invoke(this, EventArgs.Empty);
        SnapshotChanged?.Invoke(this, new(Snapshot));
    }
}
