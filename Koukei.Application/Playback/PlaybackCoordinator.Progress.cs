using Koukei.Application.Models;
using System.Diagnostics;

namespace Koukei.Application.Playback;

public sealed partial class PlaybackCoordinator
{
    private static readonly TimeSpan PlaybackPositionSaveInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MinimumResumePosition = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan CompletedMediaMargin = TimeSpan.FromSeconds(10);
    private readonly object _progressLock = new();
    private readonly SemaphoreSlim _progressPersistenceGate = new(1, 1);
    private Task _videoClosePersistence = Task.CompletedTask;
    private ActivePlaybackProgress? _activeProgress;
    private PendingPlaybackResume? _pendingResume;
    private DateTimeOffset _lastPositionPersistedAt = DateTimeOffset.MinValue;
    private int _positionSaveQueued;
    private int _pendingResumeApplyQueued;

    public async Task FlushPlaybackProgressAsync()
    {
        Task closing;
        lock (_progressLock) closing = _videoClosePersistence;
        await closing;
        await _progressPersistenceGate.WaitAsync();
        _progressPersistenceGate.Release();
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
                item.FilePath,
                item.Kind,
                requestedPosition.TotalSeconds);
        }

        lock (_progressLock)
        {
            _activeProgress = new ActivePlaybackProgress(
                item,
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

    private async Task RecordPlaybackStartedAsync(PlaybackQueueEntry item, double resumedPosition)
    {
        try
        {
            await _history.StartedAsync(item, resumedPosition >= MinimumResumePosition.TotalSeconds
                ? TimeSpan.FromSeconds(resumedPosition) : null);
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
                await PersistActivePlaybackPositionAsync();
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

    private Task PersistPlaybackPositionAsync(ActivePlaybackProgress? snapshot) => snapshot is null
        ? Task.CompletedTask
        : WritePlaybackProgressAsync(snapshot.Item, GetPersistedPosition(snapshot), completed: false);

    private async Task WritePlaybackProgressAsync(PlaybackQueueEntry item, TimeSpan? position, bool completed)
    {
        await _progressPersistenceGate.WaitAsync();
        try
        {
            await _history.PositionChangedAsync(item, position, completed);
            lock (_queueLock) _queue.SetPosition(item.QueueEntryId, position);
            lock (_progressLock) _lastPositionPersistedAt = DateTimeOffset.UtcNow;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to save playback for '{item.FilePath}': {ex.Message}");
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

    private sealed record ActivePlaybackProgress(
        PlaybackQueueEntry Item,
        string FilePath,
        MediaLibraryItemKind Kind,
        double Position,
        double Duration);

    private sealed record PendingPlaybackResume(
        string FilePath,
        MediaLibraryItemKind Kind,
        double Position);
}
