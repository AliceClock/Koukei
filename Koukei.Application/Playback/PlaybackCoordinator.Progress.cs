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

    public async Task FlushPlaybackProgressAsync()
    {
        Task closing;
        lock (_progressLock) closing = _videoClosePersistence;
        await closing;
        await _progressPersistenceGate.WaitAsync();
        _progressPersistenceGate.Release();
    }

    // Test the original bookmark against the start/end margins before rewinding.
    private double HistorySeekTarget(PlaybackQueueEntry item, double seconds) =>
        item.Kind == MediaLibraryItemKind.Video && item.RequestId is null && item.MediaId is null && item.Network?.Start == null
            ? Math.Max(0, seconds - Options.VideoBehavior.ResumeRewind) : seconds;

    private async Task<double> ApplyResumePositionAsync(
        PlaybackQueueEntry item,
        TimeSpan? resumePosition,
        double duration,
        bool isSeekable,
        CancellationToken cancellationToken)
    {
        var explicitStart = item.Network != null && (item.RequestId != null || item.Network.Start != null);
        if (resumePosition is not { } position || position <= TimeSpan.Zero ||
            !explicitStart && position < MinimumResumePosition)
        {
            return 0;
        }

        var seconds = Math.Max(0, position.TotalSeconds);
        if (duration > 0 && seconds >= (explicitStart ? duration : Math.Max(0, duration - CompletedMediaMargin.TotalSeconds)))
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
                seconds = HistorySeekTarget(item, seconds);
                if (seconds > 0) await _videoPlaybackService.SeekAbsoluteAsync(seconds, cancellationToken);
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

    private double TrackActivatedItem(
        PlaybackQueueEntry item,
        TimeSpan? requestedResumePosition,
        double appliedPosition,
        double duration,
        bool isSeekable,
        Guid videoSession = default,
        bool restoring = false,
        bool startPaused = false)
    {
        PendingPlaybackResume? pendingResume = null;
        // Opening a paused video repeatedly must not subtract the lead-in again
        // on every close. Keep the bookmark until playback or a different seek.
        (double Mark, double Target)? pausedResume = null;
        if (requestedResumePosition is { } requested && requested > TimeSpan.Zero &&
            (restoring || (requested >= MinimumResumePosition &&
                (duration <= 0 || requested.TotalSeconds < duration - CompletedMediaMargin.TotalSeconds))))
        {
            var mark = requested.TotalSeconds;
            var target = restoring ? mark : HistorySeekTarget(item, mark);
            if (appliedPosition == 0 && target > 0)
                pendingResume = new(item.QueueEntryId, videoSession, mark, restoring);
            if (startPaused && target < mark) pausedResume = (mark, target);
        }

        lock (_progressLock)
        {
            _activeProgress = new ActivePlaybackProgress(
                item,
                item.Kind,
                Math.Max(
                    0,
                    pendingResume?.Position ?? appliedPosition),
                Math.Max(0, duration),
                pausedResume, isSeekable);
            _pendingResume = pendingResume;
            _lastPositionPersistedAt = DateTimeOffset.UtcNow;
        }

        // Readiness may have changed between the first snapshot and publishing the pending item.
        if (pendingResume is not null && item.Kind == MediaLibraryItemKind.Video &&
            _videoSnapshot is { } latest && latest.SessionId == videoSession)
            QueuePendingResumeIfReady(item.Kind, latest.Duration, latest.IsSeekable);
        else
            QueuePendingResumeIfReady(item.Kind, duration, isSeekable);
        return pausedResume?.Mark ?? pendingResume?.Position ?? appliedPosition;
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
        bool persistImmediately,
        bool playing = false)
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

            var hasPendingResume = _pendingResume?.QueueEntryId == active.Item.QueueEntryId;
            _activeProgress = active with
            {
                Seekable = isSeekable,
                PausedResume = playing ? null : active.PausedResume,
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
            if (pendingResume is null || pendingResume.Queued ||
                _activeProgress is not { } active || active.Kind != kind ||
                active.Item.QueueEntryId != pendingResume.QueueEntryId) return;
            pendingResume.Queued = true;
        }

        _ = ApplyPendingResumeAsync(pendingResume, duration);
    }

    private async Task ApplyPendingResumeAsync(
        PendingPlaybackResume pendingResume,
        double observedDuration)
    {
        await _playbackGate.WaitAsync();
        try
        {
            ActivePlaybackProgress active;
            lock (_progressLock)
            {
                if (_pendingResume != pendingResume || _activeProgress is not { } current ||
                    current.Item.QueueEntryId != pendingResume.QueueEntryId) return;
                active = current;
            }

            var duration = active.Duration > 0 ? active.Duration : observedDuration;
            var position = Math.Min(pendingResume.Position, duration);
            if (!pendingResume.Restoring && position >= duration - CompletedMediaMargin.TotalSeconds)
                position = 0;
            else if (active.Kind == MediaLibraryItemKind.Audio)
                await _audioPlaybackService.SeekAbsoluteAsync(position, CancellationToken.None);
            else
            {
                if (_videoPlaybackService.SessionId != pendingResume.VideoSession) return;
                if (!pendingResume.Restoring) position = HistorySeekTarget(active.Item, position);
                if (position > 0) await _videoPlaybackService.SeekAbsoluteAsync(position, CancellationToken.None);
            }

            lock (_progressLock)
            {
                if (_pendingResume != pendingResume || _activeProgress is not { } current) return;
                _pendingResume = null;
                _activeProgress = current with { Position = position, Duration = duration };
            }
            if (position == 0) await PersistActivePlaybackPositionAsync();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to apply deferred resume for '{pendingResume.QueueEntryId}': {ex.Message}");
        }
        finally
        {
            lock (_progressLock) pendingResume.Queued = false;
            _playbackGate.Release();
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
        if (snapshot.Item.Network != null && (!snapshot.Seekable || snapshot.Duration <= 0 || snapshot.Item.Network.LiveHint)) return null;
        var position = snapshot.PausedResume is { } resume && Math.Abs(snapshot.Position - resume.Target) <= .1
            ? resume.Mark : snapshot.Position;
        if (position < MinimumResumePosition.TotalSeconds)
        {
            return null;
        }

        if (snapshot.Duration > 0 &&
            position >= Math.Max(
                0,
                snapshot.Duration - CompletedMediaMargin.TotalSeconds))
        {
            return null;
        }

        return TimeSpan.FromSeconds(position);
    }

    private sealed record ActivePlaybackProgress(
        PlaybackQueueEntry Item,
        MediaLibraryItemKind Kind,
        double Position,
        double Duration,
        (double Mark, double Target)? PausedResume,
        bool Seekable);

    private sealed class PendingPlaybackResume(Guid queueEntryId, Guid videoSession, double position, bool restoring)
    {
        public Guid QueueEntryId { get; } = queueEntryId;
        public Guid VideoSession { get; } = videoSession;
        public double Position { get; } = position;
        public bool Restoring { get; } = restoring;
        public bool Queued { get; set; }
    }
}
