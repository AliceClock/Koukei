using Koukei.Application.Models;
using Koukei.Audio;
using Koukei.Video;
using System.Diagnostics;

namespace Koukei.Application.Playback;

public sealed partial class PlaybackCoordinator
{
    private void AudioPlaybackService_StateChanged(
        object? sender,
        AudioPlaybackStateChangedEventArgs args)
    {
        bool metadataChanged;
        lock (_queueLock)
        {
            if (_activeAudioPlaybackRequest is null) return;
            if (args.State.Status == AudioPlaybackStatus.Loading)
                _activeAudioPlaybackRequest = _activeAudioPlaybackRequest with { SessionId = args.State.SessionId };
            if (_activeAudioPlaybackRequest.SessionId != args.State.SessionId) return;
            _audioSnapshot = args.State;
            metadataChanged = _queue.ApplyNetworkTags(args.State.Network);
            RememberStream();
        }
        if (metadataChanged) PlaybackQueueChanged?.Invoke(this, EventArgs.Empty);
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
        bool metadataChanged;
        lock (_queueLock)
        {
            if (_activeVideoSessionId == Guid.Empty && _activeVideoPath is not null &&
                args.State.Status == VideoPlaybackStatus.Loading && !_closingSession)
                _activeVideoSessionId = args.State.SessionId;
            if (args.State.SessionId != _activeVideoSessionId || _activeVideoPath is null) return;
            _videoSnapshot = args.State;
            metadataChanged = _queue.ApplyNetworkTags(args.State.Network);
            RememberStream();
        }
        if (metadataChanged) PlaybackQueueChanged?.Invoke(this, EventArgs.Empty);
        SnapshotChanged?.Invoke(this, new(Snapshot));
        UpdateActivePlaybackProgress(
            MediaLibraryItemKind.Video,
            args.State.Position,
            args.State.Duration,
            args.State.IsSeekable,
            persistImmediately: args.State.IsPaused,
            playing: args.State.Status == VideoPlaybackStatus.Playing);
    }

    private void VideoPlaybackService_PlaybackClosed(object? sender, VideoPlaybackClosedEventArgs args)
    {
        ActivePlaybackProgress? closedProgress;
        lock (_queueLock)
        {
            if (_activeVideoPath is null || args.SessionId != _activeVideoSessionId) return;
            _activeVideoSessionId = Guid.Empty;
            _activeVideoPath = null;
            _videoSnapshot = null;
            if (_queue.Current?.Kind == MediaLibraryItemKind.Video) _queue.Deselect();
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
    }

    private async void AudioPlaybackService_PlaybackEnded(
        object? sender,
        AudioPlaybackEndedEventArgs args)
    {
        await Task.Yield();
        await ContinueAfterPlaybackEndedAsync(
            MediaLibraryItemKind.Audio,
            args.Request.FilePath,
            args.Request.SessionId);
    }

    internal event Action<Guid, VideoEndAction>? VideoQueueFinished;

    private async void VideoPlaybackService_PlaybackEnded(
        object? sender,
        VideoPlaybackEndedEventArgs args)
    {
        await Task.Yield();
        await ContinueAfterPlaybackEndedAsync(
            MediaLibraryItemKind.Video,
            args.FilePath,
            args.SessionId);
    }

    private async Task ContinueAfterPlaybackEndedAsync(
        MediaLibraryItemKind kind,
        string filePath,
        Guid sessionId)
    {
        await _playbackGate.WaitAsync();
        try
        {
            await ContinueCurrentSessionAsync(kind, filePath, sessionId);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to continue the playback queue: {ex}");
        }
        finally
        {
            _playbackGate.Release();
        }
    }

    private async Task ContinueCurrentSessionAsync(
        MediaLibraryItemKind kind, string filePath, Guid sessionId)
    {
        // Check the session *after* queued commands settle. A cancelled selection
        // leaves it valid, while successful selection invalidates the prior IDs.
        ActivationRequest activation;
        PlaybackQueueEntry completedItem;
        bool repeatCurrent;
        lock (_queueLock)
        {
            // An explicit selection may arrive while EOF is itself waiting for the gate.
            if (_pendingActivation is { WaitingForGate: true, Token.IsCancellationRequested: false }) return;
            var current = _queue.Current;
            if (_closingSession || sessionId == Guid.Empty || _completedPlaybackSessionId == sessionId ||
                current is null || current.Kind != kind || !IsSameMediaPath(current.FilePath, filePath) ||
                (kind == MediaLibraryItemKind.Audio ? _activeAudioPlaybackRequest?.SessionId != sessionId
                    : _activeVideoSessionId != sessionId || !IsSameMediaPath(_activeVideoPath, filePath)))
                return;

            _completedPlaybackSessionId = sessionId;
            completedItem = current;
            _queue.MarkPlayed(current.QueueEntryId);
            repeatCurrent = _queue.RepeatMode == AudioRepeatMode.One;
            if (_audioSnapshot is { } audio) _audioSnapshot = audio with { Status = AudioPlaybackStatus.Stopped };
            if (_videoSnapshot is { } video) _videoSnapshot = video with { Status = VideoPlaybackStatus.Stopped, IsPaused = true };
            activation = BeginActivation(CancellationToken.None);
        }

        using var continuation = activation;
        var token = continuation.Token;
        lock (_progressLock)
        {
            _activeProgress = null;
            _pendingResume = null;
        }

        await WritePlaybackProgressAsync(completedItem, null, completed: true);
        token.ThrowIfCancellationRequested();
        SnapshotChanged?.Invoke(this, new(Snapshot));

        if (ConsumeSleepTimer(completedItem.QueueEntryId)) return;

        bool advanced;
        lock (_queueLock)
        {
            token.ThrowIfCancellationRequested();
            advanced = _queue.AdvanceSequence(repeatCurrent);
        }
        if (advanced) RaisePlaybackQueueChanged();
        _continuingAudio = kind == MediaLibraryItemKind.Audio;
        try
        {
            if (advanced || repeatCurrent)
            {
                await ReplayCurrentCoreAsync(PlayerActivationIntent.BackgroundContinuation, token);
                return;
            }
            var moved = await NavigateCoreAsync(PlaybackNavigationDirection.Next, PlayerActivationIntent.BackgroundContinuation, token);
            if (!moved && kind == MediaLibraryItemKind.Video && !token.IsCancellationRequested &&
                Options.VideoBehavior.EndAction is not VideoEndAction.KeepFrame)
                VideoQueueFinished?.Invoke(sessionId, Options.VideoBehavior.EndAction);
        }
        finally { _continuingAudio = false; }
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
}
