using Koukei.Application.Models;
using Koukei.Audio;
using Koukei.Video;
using System.Diagnostics;

namespace Koukei.Application.Playback;

public sealed partial class PlaybackCoordinator
{
    // Requests may cancel each other while waiting for the playback gate.
    // The engine's session ID, independently, identifies events from the active media.
    private sealed class ActivationRequest(PlaybackCoordinator owner, CancellationToken token) : IDisposable
    {
        private readonly CancellationTokenSource _source = CancellationTokenSource.CreateLinkedTokenSource(token);
        public CancellationToken Token => _source.Token;
        public bool WaitingForGate { get; set; } = true;
        public void Cancel() => _source.Cancel();

        public void Dispose()
        {
            lock (owner._queueLock)
            {
                if (owner._pendingActivation == this) owner._pendingActivation = null;
                _source.Dispose();
            }
        }
    }

    private ActivationRequest? _pendingActivation;
    private long _activationGeneration;
    private bool _closingSession;
    private Guid _completedPlaybackSessionId;

    private ActivationRequest BeginActivation(CancellationToken token)
    {
        lock (_queueLock)
        {
            token.ThrowIfCancellationRequested();
            _recovery = null;
            _activationGeneration++;
            var previous = _pendingActivation;
            var request = _pendingActivation = new ActivationRequest(this, token);
            previous?.Cancel();
            return request;
        }
    }

    private void CancelActivation()
    {
        lock (_queueLock)
        {
            _recovery = null;
            _activationGeneration++;
            _closingSession = true;
            _pendingActivation?.Cancel();
        }
    }

    public void CancelPendingVideoActivation(Guid sessionId)
    {
        lock (_queueLock)
        {
            if (_queue.Current?.Kind != MediaLibraryItemKind.Video) return;
            if (_activeVideoSessionId != Guid.Empty && _activeVideoSessionId != sessionId) return;
            CancelActivation();
        }
    }

    private async Task ActivateItemAsync(
        PlaybackQueueEntry item,
        PlayerActivationIntent activationIntent,
        CancellationToken cancellationToken,
        RecoverySnapshot? recovery = null)
    {
        lock (_queueLock)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _pendingActivation!.WaitingForGate = false;
            if (recovery == null) _lastStream = null;
            _closingSession = false;
        }
        await PersistAndClearActivePlaybackPositionAsync();
        if (recovery == null || _subtitleEntry != item.QueueEntryId) ClearStreamSubtitles();
        var synchronizationKey = (item.MediaId, item.VersionId, item.VersionPartId, item.FilePath, item.RequestId);
        if (_synchronizationKey != synchronizationKey)
        {
            await _videoPlaybackService.SetAudioDelayAsync(0, cancellationToken);
            await _videoPlaybackService.SetSubtitleDelayAsync(0, cancellationToken);
            _synchronizationKey = synchronizationKey;
        }
        var resumePosition = item.Network?.Start ?? (item.RequestId is not null || Options.Resume(item.Kind) ? item.PlaybackPosition : null);
        if (item.Kind == MediaLibraryItemKind.Audio)
        {
            await _presentation.CloseCurrentAsync();
            cancellationToken.ThrowIfCancellationRequested();
            // Only an explicit playback request should navigate. Queue notifications also
            // fire for background continuation, shuffle, recovery and metadata changes.
            if (activationIntent == PlayerActivationIntent.UserInitiated && recovery is null)
                _presentation.ShowAudio();
            _pendingAudioActivation = item;
            if (recovery?.Audio is { IsDoP: false } controls)
            {
                await _audioPlaybackService.SetVolumeAsync(controls.Volume, cancellationToken);
                await _audioPlaybackService.SetMutedAsync(controls.IsMuted, cancellationToken);
                await _audioPlaybackService.SetSpeedAsync(controls.Speed, cancellationToken);
            }
            else if (!_audioInitialized && _options is not null)
            {
                var initial = Options.Audio.ForStartup(Options);
                await _audioPlaybackService.SetVolumeAsync(initial.Volume, cancellationToken);
                await _audioPlaybackService.SetMutedAsync(initial.Muted, cancellationToken);
                await _audioPlaybackService.SetSpeedAsync(initial.Speed, cancellationToken);
            }
            _audioInitialized = true;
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
            RefreshPreparedAudio();
            return;
        }

        lock (_queueLock)
        {
            _activeAudioPlaybackRequest = null;
            _activeVideoPath = item.FilePath;
        }
        await _audioPlaybackService.CloseAsync(CancellationToken.None);
        cancellationToken.ThrowIfCancellationRequested();
        var savedVideo = _videoPreferences?.Read(item.FilePath) ?? new VideoPreferences();
        var localVideo = item.Network == null && item.RequestId is null ? savedVideo : new VideoPreferences();
        var skip = item.Network == null && item.RequestId == null ? localVideo.Skip ??
            (LocalMediaFiles.SeriesKey(item.FilePath) is { } seriesKey ? _videoPreferences?.Read(seriesKey).Skip : null) : null;
        var waitForIntro = recovery == null && skip is { Intro: > 0 };
        if (item.Network == null && recovery == null && Options.TrackSelection.RememberSeries)
        {
            var series = ReadSeries(item);
            var hasSubtitle = localVideo.SubtitlesOff || localVideo.SubtitleIndex != null || localVideo.SubtitlePath != null ||
                item.PreferredAttachmentPath != null || item.PreferredSubtitleFfIndex != null || item.DisableSubtitles;
            localVideo = localVideo with
            {
                SeriesAudio = series.SeriesAudio,
                SeriesSubtitle = hasSubtitle ? null : series.SeriesSubtitle,
                SeriesSecondary = hasSubtitle ? null : series.SeriesSecondary,
                SubtitlesOff = localVideo.SubtitlesOff || !hasSubtitle && series.SubtitlesOff
            };
        }
        if (_videoPlaybackService is IVideoColorOutput color)
            await color.SetColorOptionsAsync(Options.VideoColor, cancellationToken);
        if (_videoPlaybackService is MpvVideoPlaybackService native)
        {
            native.PendingNetwork = item.Network;
            await native.SetRenderingAsync(Options.Rendering, cancellationToken);
        }
        if (_videoPlaybackService is IVideoAdjustments video)
            await video.ConfigureAsync(recovery?.Display is { } savedDisplay
                ? Options.DisplayOptions().WithSubtitles(savedDisplay)
                : Options.DisplayOptions() with
                {
                    Position = savedVideo.PrimaryPosition ?? Options.SubtitlePosition,
                    PrimaryHorizontal = savedVideo.PrimaryHorizontal,
                    SecondaryHorizontal = savedVideo.SecondaryHorizontal
                }, cancellationToken);
        var startPaused = recovery is not null || (activationIntent == PlayerActivationIntent.UserInitiated &&
            item.RequestId is null && Options.VideoBehavior.StartPaused);
        await _videoPlaybackService.PrepareLoadAsync(startPaused || waitForIntro, cancellationToken);
        if (recovery is null && item.Network == null && item.RequestId is null && _videoPreferences is not null)
        {
            await _videoPlaybackService.SetAudioDelayAsync(localVideo.AudioDelay, cancellationToken);
            await _videoPlaybackService.SetSubtitleDelayAsync(localVideo.SubtitleDelay, cancellationToken);
        }
        if (recovery?.Video is { } videoControls)
        {
            await _videoPlaybackService.SetVolumeAsync(videoControls.Volume, cancellationToken);
            await _videoPlaybackService.SetMutedAsync(videoControls.IsMuted, cancellationToken);
            await _videoPlaybackService.SetSpeedAsync(videoControls.Speed, cancellationToken);
            await _videoPlaybackService.SetHardwareDecodingAsync(videoControls.HardwareDecoding, cancellationToken);
            await _videoPlaybackService.SetAudioDelayAsync(videoControls.AudioDelay, cancellationToken);
            await _videoPlaybackService.SetSubtitleDelayAsync(videoControls.SubtitleDelay, cancellationToken);
        }
        else if (!_videoInitialized && _options is not null)
        {
            var initial = Options.Video.ForStartup(Options);
            await _videoPlaybackService.SetVolumeAsync(initial.Volume, cancellationToken);
            await _videoPlaybackService.SetMutedAsync(initial.Muted, cancellationToken);
            await _videoPlaybackService.SetSpeedAsync(initial.Speed, cancellationToken);
        }
        _videoInitialized = true;
        try
        {
            await _presentation.ShowPlaylistAsync(
                [(item.Title, item.FilePath)],
                startIndex: 0,
                activationIntent: activationIntent,
                deferForegroundActivation: activationIntent == PlayerActivationIntent.UserInitiated,
                cancellationToken: cancellationToken);
            var selection = item with
            {
                PreferredAttachmentPath = item.PreferredAttachmentPath ?? localVideo.SubtitlePath,
                PreferredAudioFfIndex = item.PreferredAudioFfIndex ?? localVideo.AudioIndex,
                PreferredSubtitleFfIndex = item.PreferredSubtitleFfIndex ?? localVideo.SubtitleIndex,
                DisableSubtitles = item.DisableSubtitles || localVideo.SubtitlesOff
            };
            if (item.Network is { HasSubtitle: true } source && !item.DisableSubtitles)
            {
                try
                {
                    var file = _initialStreamSubtitle ??= await FetchSubtitleAsync(item.QueueEntryId, source, null, cancellationToken);
                    selection = selection with { PreferredAttachmentPath = file };
                }
                catch (Exception ex) when (ex is Koukei.Mpv.StreamException or IOException or UnauthorizedAccessException)
                { RaiseTrackSelectionFallback(item, TrackSelectionFallbackKind.Subtitle); }
            }
            var attached = await TryLoadLinkedSubtitleAsync(selection, cancellationToken);
            if (recovery is null || item.Network != null && (recovery.Tracks.Count == 0 ||
                attached && !recovery.Tracks.Any(t => t.Type == VideoTrackType.Subtitle)))
                await ApplyRequestedTrackSelectionAsync(selection, attached, localVideo, cancellationToken);
            else
                await RestoreVideoTracksAsync(item, recovery, cancellationToken);
            await RestoreSecondaryAsync(item, localVideo, recovery, cancellationToken);
            if (recovery?.Transform is { } transform && _videoPlaybackService is MpvVideoPlaybackService restored)
                await restored.SetTransformAsync(restored.SessionId, transform);

            // Track discovery can be the first operation to wait for FileLoaded.
            var videoState = await _videoPlaybackService.GetPlaybackStateAsync(cancellationToken);
            lock (_queueLock)
            {
                _activeVideoSessionId = videoState.SessionId;
                _videoSnapshot = videoState;
                _videoSkip = skip;
            }
            SnapshotChanged?.Invoke(this, new(Snapshot));
            double resumedVideoPosition;
            if (recovery is null)
            {
                resumedVideoPosition = await ApplyResumePositionAsync(item, resumePosition,
                    videoState.Duration, videoState.IsSeekable, cancellationToken);
                if (waitForIntro)
                {
                    if (resumePosition is null && videoState.IsSeekable && skip!.Fits(videoState.Duration))
                    {
                        await _videoPlaybackService.SeekAbsoluteAsync(skip.Intro, cancellationToken);
                        resumedVideoPosition = skip.Intro;
                    }
                    if (!startPaused) await _videoPlaybackService.SetPausedAsync(false, cancellationToken);
                }
            }
            else
            {
                // A suspend snapshot takes precedence over history, including near EOF.
                var seconds = recovery.Video?.Position ?? recovery.Item.PlaybackPosition?.TotalSeconds ?? 0;
                resumePosition = TimeSpan.FromSeconds(seconds);
                resumedVideoPosition = videoState.IsSeekable && videoState.Duration > 0
                    ? Math.Clamp(seconds, 0, videoState.Duration) : 0;
                if (resumedVideoPosition > 0)
                    await _videoPlaybackService.SeekAbsoluteAsync(resumedVideoPosition, cancellationToken);
                await _videoPlaybackService.SetPausedAsync(recovery.IsPaused, cancellationToken);
            }
            if (_videoPlaybackService.SessionId != videoState.SessionId) return;
            var initialPosition = TrackActivatedItem(item, resumePosition, resumedVideoPosition, videoState.Duration,
                videoState.IsSeekable, videoState.SessionId, recovery is not null, startPaused);
            if (recovery is null || !recovery.WasStarted) await RecordPlaybackStartedAsync(item, initialPosition);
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

    private async Task PlayAudioEntryAsync(PlaybackQueueEntry item, CancellationToken cancellationToken, bool startPaused = false)
    {
        var request = new AudioPlaybackRequest(
            item.FilePath,
            item.IsLocalFile && item.Cue == null ? null : item.Title,
            Guid.NewGuid(), startPaused) { Cue = item.Cue, Network = item.Network };
        lock (_queueLock)
        {
            if (item.Network == null && _audioPlaybackService is IAudioContinuity && Options.Gapless && _stopAfter is null)
            {
                // Bound lookahead even when a directory contains thousands of tracks.
                request = request with
                {
                    Gapless = true,
                    FixedExclusiveRate = Options.FixedExclusiveRate,
                    Following = _queue.SequentialAudio(Options.ResumeAudio).TakeWhile(entry => entry.Network == null).Take(AudioTimeline.MaxTracks)
                        .Select(entry => new PreparedAudio(entry.QueueEntryId, entry.FilePath) { Cue = entry.Cue }).ToArray()
                };
            }
            _activeAudioPlaybackRequest = request;
            _activeVideoPath = null;
        }

        if (item.Network == null && _continuingAudio && Options.Gapless && _audioPlaybackService is IAudioContinuity engine &&
            await engine.TryContinueAsync(item.QueueEntryId, request, cancellationToken)) return;
        await _audioPlaybackService.PlayAsync(request, cancellationToken);
    }

    private bool _continuingAudio;
    private VideoSkip? _videoSkip;

    internal VideoSkip? SkipFor(Guid session)
    {
        lock (_queueLock) return _activeVideoSessionId == session ? _videoSkip : null;
    }

    internal void SetSkip(Guid session, VideoSkip? rule, bool series)
    {
        var item = LocalVideo(session);
        if (item == null || _videoPreferences == null) return;
        var path = item.FilePath;
        if (series && LocalMediaFiles.SeriesKey(path) is { } key)
        {
            _videoPreferences.Save(key, _videoPreferences.Read(key) with { Skip = rule });
            if (_videoPreferences.Read(path).Skip != null)
                _videoPreferences.Save(path, _videoPreferences.Read(path) with { Skip = null });
        }
        else _videoPreferences.Save(path, _videoPreferences.Read(path) with { Skip = rule });
        lock (_queueLock)
            if (_activeVideoSessionId == session) _videoSkip = rule;
    }

    internal PlaybackQueueEntry? LocalVideo(Guid session)
    {
        lock (_queueLock)
            return session != Guid.Empty && session == _activeVideoSessionId &&
                _queue.Current is { RequestId: null, Network: null, Kind: MediaLibraryItemKind.Video } item ? item : null;
    }

    public void RefreshPreparedAudio()
    {
        if (_audioPlaybackService is not IAudioContinuity engine) return;
        bool exclusive = _audioOutput.Output.EffectiveMode == AudioOutputMode.Exclusive;
        Guid sessionId;
        PreparedAudio[] following = [];
        lock (_queueLock)
        {
            if (_activeAudioPlaybackRequest is not { } current || current.SessionId == Guid.Empty || current.Network != null) return;
            sessionId = current.SessionId;
            if (Options.Gapless && _stopAfter is null &&
                (!exclusive || current.FixedExclusiveRate == Options.FixedExclusiveRate))
                following = _queue.SequentialAudio(Options.ResumeAudio).TakeWhile(entry => entry.Network == null).Take(AudioTimeline.MaxTracks)
                    .Select(item => new PreparedAudio(item.QueueEntryId, item.FilePath) { Cue = item.Cue }).ToArray();
        }
        _ = PrepareAsync();

        async Task PrepareAsync()
        {
            try
            {
                if (engine is MpvAudioPlaybackService mpv)
                    await mpv.PrepareQueueAsync(sessionId, following).ConfigureAwait(false);
                else await engine.PrepareNextAsync(sessionId, following.FirstOrDefault()).ConfigureAwait(false);
            }
            catch (Exception ex) { Debug.WriteLine($"Preload skipped: {ex.Message}"); }
        }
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
}
