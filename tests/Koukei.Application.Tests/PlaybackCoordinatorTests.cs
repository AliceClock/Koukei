using System.Reflection;
using Koukei.Application.Playback;
using Koukei.Application.Models;
using Koukei.Audio;
using Koukei.Video;
namespace Koukei.Application.Tests;
public sealed class PlaybackCoordinatorTests
{
    private sealed record OptionFixture(PlayerOptions Current) : IPlayerOptions;
    private sealed class Choices : IVideoPreferences
    {
        private readonly Dictionary<string, VideoPreferences> _choices = [];
        public VideoPreferences Read(string file) => _choices.GetValueOrDefault(file) ?? new();
        public void Save(string file, VideoPreferences value) => _choices[file] = value;
    }

    [Fact]
    public async Task LocalResumeCanBeDisabledWithoutOverridingSonar()
    {
        using var temp = new TempDirectory("resume-options");
        var token = TestContext.Current.CancellationToken;
        var audio = new Audio();
        var player = new PlaybackCoordinator(audio, DispatchProxy.Create<IVideoPlaybackService, Video>(),
            new RecordingHistory(), new Presentation(), new Preferences(),
            new OptionFixture(new() { ResumeAudio = false, Audio = new(22, true, 2) }));
        var item = Entry(temp.Path, "a") with { PlaybackPosition = TimeSpan.FromSeconds(39) };
        await player.PlayPlaylistAsync([item], 0, token);
        Assert.Equal(0, audio.State.Position);
        Assert.Equal(22, audio.State.Volume);
        Assert.True(audio.State.IsMuted);
        Assert.Equal(1, audio.State.Speed);
        await player.PlayPlaylistAsync([item with { RequestId = Guid.NewGuid() }], 0, token);
        Assert.Equal(39, audio.State.Position);
    }

    [Fact]
    public async Task RequestedTracksBeatLanguagePreferencesAndMissingExternalIsNotSubstituted()
    {
        using var temp = new TempDirectory("tracks");
        var path = Path.Combine(temp.Path, "a.mkv");
        File.WriteAllBytes(path, [0]);
        var service = DispatchProxy.Create<IVideoPlaybackService, Video>();
        var video = (Video)(object)service;
        video.Tracks = [
            new(1, VideoTrackType.Audio, null, "en", null, false, 1),
            new(2, VideoTrackType.Audio, null, "ja", null, false, 2),
            new(3, VideoTrackType.Subtitle, null, "zho", null, false, 3),
            new(4, VideoTrackType.Subtitle, null, "en", null, false, ExternalPath: "different.srt")];
        var choices = new Choices();
        var token = TestContext.Current.CancellationToken;
        var player = new PlaybackCoordinator(new Audio(), service, new RecordingHistory(), new Presentation(video),
            new Preferences(), new OptionFixture(new() { SubtitleMode = 1, SubtitleLanguage = "zh", AudioLanguage = "ja" }), choices);
        var item = new PlaybackQueueEntry(null, "a", path, MediaLibraryItemKind.Video);
        await player.PlayPlaylistAsync([item], 0, token);
        Assert.Equal(2, video.SelectedAudio);
        Assert.Equal(3, video.SelectedSubtitle);
        await player.ChooseTrackAsync(video.State.SessionId, VideoTrackType.Subtitle, null, null, token);
        await player.SetVideoDelaysAsync(.1, -.3, item.QueueEntryId, video.State.SessionId, token);
        Assert.True(choices.Read(path).SubtitlesOff);
        await player.PlayPlaylistAsync([item], 0, token);
        Assert.Null(video.SelectedSubtitle);
        Assert.Equal(-.3, video.State.SubtitleDelay);
        TrackSelectionFallbackKind? fallback = null;
        player.TrackSelectionFallback += (_, e) => fallback = e.Kind;
        await player.PlayPlaylistAsync([item with { RequestId = Guid.NewGuid(), PreferredAudioFfIndex = 1,
            PreferredAttachmentPath = Path.Combine(temp.Path, "missing.srt") }], 0, token);
        Assert.Equal(1, video.SelectedAudio);
        Assert.Null(video.SelectedSubtitle);
        Assert.Equal(TrackSelectionFallbackKind.Subtitle, fallback);
    }

    [Fact]
    public async Task StopAfterItemOverridesRepeatAndNextWithoutClearingQueue()
    {
        using var temp = new TempDirectory("end-timer");
        var audio = new Audio();
        var player = new PlaybackCoordinator(audio, DispatchProxy.Create<IVideoPlaybackService, Video>(),
            new RecordingHistory(), new Presentation(), new Preferences());
        var a = Entry(temp.Path, "a");
        var b = Entry(temp.Path, "b");
        await player.PlayPlaylistAsync([a, b], 0);
        var request = audio.Request;
        player.RepeatMode = AudioRepeatMode.One;
        player.SetSleepTimer(-1);
        await EventCompletion.RunAsync(() => audio.End(request!));
        Assert.Equal(0, player.SleepMinutes);
        Assert.Same(request, audio.Request);
        Assert.Equal(a.QueueEntryId, player.Snapshot.QueueEntryId);
        Assert.Equal(2, player.PlaybackQueue.Count);
    }

    [Fact]
    public async Task OnlyExplicitAudioPlaybackOpensTheMusicPage()
    {
        using var temp = new TempDirectory("audio-presentation-intent");
        var audio = new Audio();
        var presentation = new Presentation();
        var player = new PlaybackCoordinator(audio, DispatchProxy.Create<IVideoPlaybackService, Video>(),
            new RecordingHistory(), presentation, new Preferences());
        var a = Entry(temp.Path, "a");
        var b = Entry(temp.Path, "b");
        var c = Entry(temp.Path, "c");
        await player.PlayPlaylistAsync([a, b, c], 0);
        Assert.Equal(1, presentation.AudioOpenCount);

        await EventCompletion.RunAsync(() => audio.End(audio.Request!));
        Assert.Equal(b.QueueEntryId, player.Snapshot.QueueEntryId);
        await player.PlayNextAsync(activationIntent: PlayerActivationIntent.BackgroundContinuation);
        Assert.Equal(c.QueueEntryId, player.Snapshot.QueueEntryId);
        player.RepeatMode = AudioRepeatMode.All;
        await player.SuspendAsync();
        await player.ResumeAsync();
        Assert.Equal(1, presentation.AudioOpenCount);

        await player.PlayQueueItemAsync(a.QueueEntryId);
        Assert.Equal(2, presentation.AudioOpenCount);
        await player.RemoveQueueItemAsync(a.QueueEntryId);
        Assert.Equal(b.QueueEntryId, player.Snapshot.QueueEntryId);
        Assert.Equal(2, presentation.AudioOpenCount);
        await player.StopAllAsync();
    }

    [Fact]
    public async Task ClosingVideoCancelsLoadingBeforeWaitingForPresentation()
    {
        using var temp = new TempDirectory("video-close-loading");
        var recorder = new RecordingHistory();
        var video = DispatchProxy.Create<IVideoPlaybackService, Video>(); var backend = (Video)(object)video;
        var presentation = new Presentation(backend) { BlockNext = true };
        var player = new PlaybackCoordinator(new Audio(), video, recorder, presentation, new Preferences());
        var loading = player.PlayItemAsync(Entry(temp.Path, "video") with { Kind = MediaLibraryItemKind.Video });
        await presentation.Loading.Task.WaitAsync(TimeSpan.FromSeconds(5));
        player.CancelPendingVideoActivation(backend.State.SessionId);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => loading.WaitAsync(TimeSpan.FromSeconds(5)));
        await player.StopAllAsync().WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task RemovingInactiveEntryKeepsEofActiveAndClickUsesIdentityAfterReorder()
    {
        using var temp = new TempDirectory("queue-stable-click");
        var recorder = new RecordingHistory();
        var audio = new Audio();
        var player = new PlaybackCoordinator(audio, DispatchProxy.Create<IVideoPlaybackService, Video>(), recorder, new Presentation(), new Preferences());
        var a = Entry(temp.Path, "a"); var b = Entry(temp.Path, "b"); var c = Entry(temp.Path, "c");
        await player.PlayPlaylistAsync([a, b, c], 0);
        var first = audio.Request!;
        await player.RemoveQueueItemAsync(c.QueueEntryId);
        await EventCompletion.RunAsync(() => audio.End(first));
        Assert.Equal(b.QueueEntryId, player.Snapshot.QueueEntryId);
        var selectedId = a.QueueEntryId;
        await player.MoveQueueItemAsync(a.QueueEntryId, b.QueueEntryId, QueuePlacement.After);
        await player.PlayQueueItemAsync(selectedId);
        Assert.Equal(a.QueueEntryId, player.Snapshot.QueueEntryId);
        await player.StopAllAsync();
    }

    [Theory]
    [InlineData("removed")]
    [InlineData("empty")]
    [InlineData("invalid-index")]
    [InlineData("cancelled")]
    public async Task IgnoredSelectionKeepsTheCurrentSessionAndAutomaticContinuation(string request)
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("ignored-selection");
        var history = new RecordingHistory();
        var audio = new Audio();
        var player = new PlaybackCoordinator(audio, DispatchProxy.Create<IVideoPlaybackService, Video>(),
            history, new Presentation(), new Preferences());
        var a = Entry(temp.Path, "a");
        var b = Entry(temp.Path, "b");
        var removed = Entry(temp.Path, "removed");
        await player.PlayPlaylistAsync([a, b, removed], cancellationToken: token);
        var first = audio.Request!;
        await player.RemoveQueueItemAsync(removed.QueueEntryId, token);

        switch (request)
        {
            case "removed":
                await player.PlayQueueItemAsync(removed.QueueEntryId, token);
                break;
            case "empty":
                await player.PlayPlaylistAsync([], cancellationToken: token);
                break;
            case "invalid-index":
                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => player.PlayPlaylistAsync([b], 1, token));
                break;
            case "cancelled":
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    player.PlayQueueItemAsync(b.QueueEntryId, new CancellationToken(canceled: true)));
                break;
        }

        Assert.Equal(first.SessionId, player.Snapshot.SessionId);
        await EventCompletion.RunAsync(() => audio.End(first));
        Assert.Equal(b.QueueEntryId, player.Snapshot.QueueEntryId);
        Assert.Equal(2, history.Started);
        await player.StopAllAsync(token);
    }

    [Fact]
    public async Task InvalidSelectionDoesNotDiscardSuspendedPlayback()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("ignored-during-suspend");
        var audio = new Audio();
        var player = new PlaybackCoordinator(audio, DispatchProxy.Create<IVideoPlaybackService, Video>(),
            new RecordingHistory(), new Presentation(), new Preferences());
        var entry = Entry(temp.Path, "a");
        await player.PlayItemAsync(entry, token);
        await player.SuspendAsync(token);
        await player.PlayQueueItemAsync(Guid.NewGuid(), token);
        await player.ResumeAsync(token);
        Assert.Equal(AudioPlaybackStatus.Playing, player.Snapshot.Audio?.Status);
        await player.StopAllAsync(token);
    }

    [Fact]
    public async Task CancellingASelectionWaitingForControlsKeepsEofActive()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("cancel-waiting");
        var audio = new Audio { SpeedChange = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        var player = new PlaybackCoordinator(audio, DispatchProxy.Create<IVideoPlaybackService, Video>(),
            new RecordingHistory(), new Presentation(), new Preferences());
        var a = Entry(temp.Path, "a");
        var b = Entry(temp.Path, "b");
        var c = Entry(temp.Path, "c");
        await player.PlayPlaylistAsync([a, b, c], cancellationToken: token);

        var control = player.SetSpeedAsync(1.25, cancellationToken: token);
        Assert.False(control.IsCompleted);
        using var request = CancellationTokenSource.CreateLinkedTokenSource(token);
        var selection = player.PlayQueueItemAsync(c.QueueEntryId, request.Token);
        request.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => selection);
        audio.SpeedChange.SetResult();
        await control;

        await EventCompletion.RunAsync(() => audio.End(audio.Request!));
        Assert.Equal(b.QueueEntryId, player.Snapshot.CurrentItem?.QueueEntryId);
        await player.StopAllAsync(token);
    }

    [Fact]
    public async Task ProgressReusesQueueRowsAndSavedPositionReplacesOnlyTheAffectedRow()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("queue-projection");
        var audio = new Audio();
        var player = new PlaybackCoordinator(audio, DispatchProxy.Create<IVideoPlaybackService, Video>(),
            new RecordingHistory(), new Presentation(), new Preferences());
        var source = Entry(temp.Path, "a");
        var items = Enumerable.Range(0, 10_000)
            .Select(i => source with { Title = $"Song {i}", QueueEntryId = Guid.NewGuid() }).ToArray();
        await player.PlayPlaylistAsync(items, items.Length - 1, token);
        var initial = player.Snapshot;
        Assert.Same(initial.Queue[^1], initial.CurrentItem);
        Assert.False(initial.CanPlayNext);
        player.IsShuffleEnabled = true;
        Assert.True(player.Snapshot.CanPlayNext);
        foreach (var position in new[] { 7, 18, 29 })
        {
            audio.EmitState(audio.State with { Position = position });
            Assert.True(initial.Queue == player.Snapshot.Queue);
        }

        audio.EmitState(audio.State with { Status = AudioPlaybackStatus.Paused });
        await player.FlushPlaybackProgressAsync();
        var paused = player.Snapshot;
        Assert.Same(initial.Queue[0], paused.Queue[0]);
        Assert.Same(paused.Queue[^1], paused.CurrentItem);
        Assert.Equal(TimeSpan.FromSeconds(29), paused.CurrentItem!.PlaybackPosition);
        Assert.Null(initial.CurrentItem!.PlaybackPosition);
        await player.PlayQueueItemAsync(items[1].QueueEntryId, token);
        var selected = player.Snapshot;
        Assert.Same(paused.Queue[0], selected.Queue[0]);
        Assert.True(paused.Queue[^1].IsCurrent);
        Assert.False(selected.Queue[^1].IsCurrent);
        Assert.Same(selected.Queue[1], selected.CurrentItem);
        await player.ClearQueueAsync(token);
        Assert.Null(player.Snapshot.CurrentItem);
        Assert.Empty(player.Snapshot.Queue);
        Assert.False(player.Snapshot.CanPlayNext);
    }

    [Fact]
    public async Task EditingQueuePreservesSnapshotIdentityAndRefreshesReusedMetadata()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("queue-updates");
        var player = new PlaybackCoordinator(new Audio(), DispatchProxy.Create<IVideoPlaybackService, Video>(),
            new RecordingHistory(), new Presentation(), new Preferences());
        var a = Entry(temp.Path, "a");
        var b = Entry(temp.Path, "b");
        await player.PlayItemAsync(a, token);
        var initial = player.Snapshot;
        Assert.False(initial.CanPlayNext);
        await player.EnqueueItemAsync(b, token);
        Assert.True(player.Snapshot.CanPlayNext);
        await player.MoveQueueItemAsync(b.QueueEntryId, a.QueueEntryId, QueuePlacement.Before, token);
        var moved = player.Snapshot;
        Assert.False(moved.CanPlayNext);
        Assert.Same(moved.Queue[1], moved.CurrentItem);
        await player.PlayItemAsync(a with { QueueEntryId = Guid.NewGuid(), Artist = "Artist", ThumbnailPath = "cover.png" }, token);
        var changed = player.Snapshot;
        Assert.Equal(a.QueueEntryId, changed.CurrentItem?.QueueEntryId);
        Assert.Equal("Artist", changed.CurrentItem?.Artist);
        Assert.Equal("cover.png", changed.CurrentItem?.ThumbnailPath);
        Assert.Null(moved.CurrentItem?.Artist);
        await player.RemoveQueueItemAsync(b.QueueEntryId, token);
        Assert.Same(Assert.Single(player.Snapshot.Queue), player.Snapshot.CurrentItem);
        await player.StopAllAsync(token);
        Assert.Null(player.Snapshot.CurrentItem);
        Assert.True(Assert.Single(initial.Queue).IsCurrent);
    }

    [Fact]
    public async Task StaleVideoEventsAndIgnoredSelectionsPreserveCurrentSessionUntilRealEof()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("video-eof");
        var video = DispatchProxy.Create<IVideoPlaybackService, Video>();
        var backend = (Video)(object)video;
        var player = new PlaybackCoordinator(new Audio(), video, new RecordingHistory(),
            new Presentation(backend), new Preferences());
        var first = Entry(temp.Path, "first") with { Kind = MediaLibraryItemKind.Video };
        var second = Entry(temp.Path, "second");
        await player.PlayPlaylistAsync([first, second], cancellationToken: token);
        var session = player.Snapshot.SessionId;
        await player.PlayQueueItemAsync(Guid.NewGuid(), token);
        await EventCompletion.RunAsync(() => backend.End(first.FilePath, Guid.NewGuid()));
        Assert.Equal(session, player.Snapshot.SessionId);
        await EventCompletion.RunAsync(() => backend.End(first.FilePath, session));
        Assert.Equal(second.QueueEntryId, player.Snapshot.CurrentItem?.QueueEntryId);
        Assert.Equal(AudioPlaybackStatus.Playing, player.Snapshot.Audio?.Status);
        await player.StopAllAsync(token);
    }

    [Fact]
    public async Task VideoSynchronizationSurvivesReplayButResetsForAnotherPartAndRejectsOldControls()
    {
        using var temp = new TempDirectory("video-sync-identity");
        var recorder = new RecordingHistory();
        var video = DispatchProxy.Create<IVideoPlaybackService, Video>(); var backend = (Video)(object)video;
        var player = new PlaybackCoordinator(new Audio(), video, recorder, new Presentation(backend), new Preferences());
        var first = Entry(temp.Path, "v") with { Kind = MediaLibraryItemKind.Video, VersionPartId = Guid.NewGuid() };
        await player.PlayItemAsync(first); var old = player.Snapshot;
        await player.SetVideoDelaysAsync(.3, -.2, first.QueueEntryId, old.SessionId);
        await player.ReplayCurrentAsync();
        Assert.Equal(.3, backend.State.AudioDelay); Assert.Equal(-.2, backend.State.SubtitleDelay);
        var second = first with { QueueEntryId = Guid.NewGuid(), VersionPartId = Guid.NewGuid() };
        await player.PlayItemAsync(second);
        Assert.Equal(0, backend.State.AudioDelay); Assert.Equal(0, backend.State.SubtitleDelay);
        await player.SetVideoDelaysAsync(2, 2, first.QueueEntryId, old.SessionId);
        Assert.Equal(0, backend.State.AudioDelay); Assert.Equal(0, backend.State.SubtitleDelay);
        await player.StopAllAsync();
    }

    [Fact]
    public async Task VideoWakeRestoresPauseDecodingAndSynchronization()
    {
        using var temp = new TempDirectory("video-wake-controls");
        var recorder = new RecordingHistory();
        var video = DispatchProxy.Create<IVideoPlaybackService, Video>(); var backend = (Video)(object)video;
        var player = new PlaybackCoordinator(new Audio(), video, recorder, new Presentation(backend), new Preferences());
        await player.PlayItemAsync(Entry(temp.Path, "video") with { Kind = MediaLibraryItemKind.Video });
        backend.Emit(backend.State with { Position = 119, IsPaused = true, Status = VideoPlaybackStatus.Paused, HardwareDecoding = HardwareDecodingMode.Software,
            AudioDelay = .6, SubtitleDelay = -.8, Volume = 23, IsMuted = true, Speed = 1.25 });
        var session = backend.State.SessionId;
        await player.SuspendAsync(); await player.ResumeAsync();
        Assert.NotEqual(session, backend.State.SessionId); Assert.True(backend.StartPaused);
        Assert.Equal(VideoPlaybackStatus.Paused, backend.State.Status); Assert.Equal(119, backend.State.Position);
        Assert.Equal(.6, backend.State.AudioDelay); Assert.Equal(-.8, backend.State.SubtitleDelay);
        Assert.Equal(HardwareDecodingMode.Software, backend.State.HardwareDecoding);
        Assert.Equal(23, backend.State.Volume); Assert.True(backend.State.IsMuted); Assert.Equal(1.25, backend.State.Speed);
        await player.StopAllAsync();
    }

    [Fact]
    public async Task SleepCancelsInFlightAudioLoadAndWakeRestartsOnlyOnce()
    {
        using var temp = new TempDirectory("audio-loading-sleep");
        var recorder = new RecordingHistory();
        var audio = new Audio { BlockNext = true };
        var player = new PlaybackCoordinator(audio, DispatchProxy.Create<IVideoPlaybackService, Video>(), recorder, new Presentation(), new Preferences());
        var loading = player.PlayItemAsync(Entry(temp.Path, "loading"));
        await audio.Loading.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await player.SuspendAsync().WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => loading);
        await player.ResumeAsync(); var session = audio.Request!.SessionId;
        await player.ResumeAsync(); Assert.Equal(session, audio.Request!.SessionId);
        Assert.Equal(AudioPlaybackStatus.Playing, audio.State.Status);
        await player.StopAllAsync();
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task WakeRestoresIntentAndExactPositionWithoutDuplicatingHistory(bool paused)
    {
        using var temp = new TempDirectory("playback-wake");
        var recorder = new RecordingHistory();
        var audio = new Audio();
        var player = new PlaybackCoordinator(audio, DispatchProxy.Create<IVideoPlaybackService, Video>(), recorder, new Presentation(), new Preferences());
        var item = Entry(temp.Path, "wake") with { MediaId = Guid.NewGuid() };
        await player.PlayItemAsync(item);
        var old = audio.Request!;
        audio.EmitState(audio.State with { Status = paused ? AudioPlaybackStatus.Paused : AudioPlaybackStatus.Playing,
            Position = 119, Duration = 120, IsSeekable = true, Volume = 27, IsMuted = true, Speed = 1.5 });
        await player.SuspendAsync(); await player.SuspendAsync();
        await player.ResumeAsync(); await player.ResumeAsync();
        Assert.NotEqual(old.SessionId, audio.Request!.SessionId);
        Assert.True(audio.Request.StartPaused);
        Assert.Equal(paused ? AudioPlaybackStatus.Paused : AudioPlaybackStatus.Playing, audio.State.Status);
        Assert.Equal(119, audio.State.Position); Assert.Equal(27, audio.State.Volume); Assert.True(audio.State.IsMuted); Assert.Equal(1.5, audio.State.Speed);
        Assert.Equal(1, recorder.Started);
        await EventCompletion.RunAsync(() => audio.End(old));
        Assert.Equal(item.QueueEntryId, player.Snapshot.QueueEntryId);
        await player.StopAllAsync();
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task SelectionOrStopDiscardsSleepingRecovery(bool stop)
    {
        using var temp = new TempDirectory("playback-wake-superseded");
        var recorder = new RecordingHistory();
        var audio = new Audio();
        var player = new PlaybackCoordinator(audio, DispatchProxy.Create<IVideoPlaybackService, Video>(), recorder, new Presentation(), new Preferences());
        await player.PlayItemAsync(Entry(temp.Path, "old")); await player.SuspendAsync();
        var next = Entry(temp.Path, "new");
        if (stop) await player.StopAllAsync(); else await player.PlayItemAsync(next);
        await player.ResumeAsync();
        Assert.Equal(stop ? null : (Guid?)next.QueueEntryId, player.Snapshot.QueueEntryId);
        await player.StopAllAsync();
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task UserSelectionOrStopCancelsAnAutomaticNextLoad(bool stop)
    {
        using var temp = new TempDirectory("playback-continuation-cancel");
        var recorder = new RecordingHistory();
        var audio = new Audio();
        var player = new PlaybackCoordinator(audio, DispatchProxy.Create<IVideoPlaybackService, Video>(), recorder, new Presentation(), new Preferences());
        var a = Entry(temp.Path, "a"); var b = Entry(temp.Path, "b"); var c = Entry(temp.Path, "c");
        await player.PlayPlaylistAsync([a, b], 0);
        var first = audio.Request!;
        audio.BlockNext = true; audio.Loading = new(TaskCreationOptions.RunContinuationsAsynchronously);
        audio.End(first);
        await audio.Loading.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (stop)
        {
            await player.StopAllAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Null(player.Snapshot.QueueEntryId);
        }
        else
        {
            await player.PlayItemAsync(c).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(c.QueueEntryId, player.Snapshot.QueueEntryId);
            await player.StopAllAsync();
        }
    }

    [Fact]
    public async Task FinalEofRetainsStoppedItemAndSystemPlayLoadsANewSession()
    {
        using var temp = new TempDirectory("playback-final-eof");
        var recorder = new RecordingHistory();
        var audio = new Audio();
        var player = new PlaybackCoordinator(audio, DispatchProxy.Create<IVideoPlaybackService, Video>(), recorder, new Presentation(), new Preferences());
        var a = Entry(temp.Path, "a"); await player.PlayItemAsync(a);
        var first = audio.Request!;
        await EventCompletion.RunAsync(() => { audio.End(first); audio.End(first); });
        Assert.Equal(a.QueueEntryId, player.Snapshot.QueueEntryId);
        Assert.Equal(AudioPlaybackStatus.Stopped, player.Snapshot.Audio?.Status);
        await player.SetPausedAsync(false, first.SessionId);
        Assert.NotEqual(first.SessionId, player.Snapshot.SessionId);
        Assert.Equal(AudioPlaybackStatus.Playing, player.Snapshot.Audio?.Status);
        await player.StopAllAsync();
    }

    [Fact]
    public async Task MovingOnePartMovesTheWholeSequenceAndPreservesCurrentIdentity()
    {
        using var temp = new TempDirectory("playback-sequence-move");
        var recorder = new RecordingHistory();
        var player = new PlaybackCoordinator(new Audio(), DispatchProxy.Create<IVideoPlaybackService, Video>(), recorder, new Presentation(), new Preferences());
        var sequence = Guid.NewGuid();
        var parts = new[] { Entry(temp.Path, "p0"), Entry(temp.Path, "p1"), Entry(temp.Path, "p2") }
            .Select(entry => entry with { VersionSequenceId = sequence }).ToArray();
        var other = Entry(temp.Path, "other");
        await player.PlayPlaylistAsync([.. parts, other], 1);
        await player.MoveQueueItemAsync(parts[1].QueueEntryId, other.QueueEntryId, QueuePlacement.After);
        Assert.Equal(new[] { other.QueueEntryId, parts[0].QueueEntryId, parts[1].QueueEntryId, parts[2].QueueEntryId }, player.PlaybackQueue.Select(entry => entry.QueueEntryId));
        Assert.Equal(parts[1].QueueEntryId, player.Snapshot.QueueEntryId);
        await player.MoveQueueItemAsync(parts[2].QueueEntryId, parts[0].QueueEntryId, QueuePlacement.Before);
        Assert.Equal(other.QueueEntryId, player.PlaybackQueue[0].QueueEntryId);
        await player.StopAllAsync();
    }
    [Fact]
    public async Task RapidLoadsCancelOldActivationAndRepeatedPathsRetainQueueIdentity()
    {
        using var temp = new TempDirectory("playback-coordination");
        var recorder = new RecordingHistory();
        var audio = new Audio { BlockNext = true };
        var player = new PlaybackCoordinator(audio, DispatchProxy.Create<IVideoPlaybackService, Video>(), recorder, new Presentation(), new Preferences());
        var a = Entry(temp.Path, "a"); var b = Entry(temp.Path, "b");
        var pending = player.PlayItemAsync(a);
        await audio.Loading.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await player.PlayItemAsync(b).WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        var sessionB = player.Snapshot.SessionId;
        await player.PlayItemAsync(a);
        Assert.NotEqual(sessionB, player.Snapshot.SessionId);
        Assert.Equal(a.QueueEntryId, player.Snapshot.QueueEntryId);
        Assert.Equal(2, player.PlaybackQueue.Count);
        var current = player.Snapshot.SessionId;
        audio.EmitState(AudioPlaybackState.Empty with { SessionId = sessionB, Status = AudioPlaybackStatus.Playing, Position = 99 });
        Assert.Equal(current, player.Snapshot.Audio?.SessionId);
        await player.CloseAudioPlaybackAsync();
        Assert.Null(player.Snapshot.Audio);
        Assert.Equal(Guid.Empty, player.Snapshot.SessionId);
        Assert.DoesNotContain(player.PlaybackQueue, item => item.IsCurrent);
        await player.StopAllAsync();
    }
    [Fact]
    public async Task StaleOrDuplicateEofCannotAdvanceAndFailureRetainsCurrentQueueItem()
    {
        using var temp = new TempDirectory("playback-eof");
        var recorder = new RecordingHistory();
        var audio = new Audio();
        var player = new PlaybackCoordinator(audio, DispatchProxy.Create<IVideoPlaybackService, Video>(), recorder, new Presentation(), new Preferences());
        var a = Entry(temp.Path, "a"); var b = Entry(temp.Path, "b");
        await player.PlayPlaylistAsync([a, b], 0);
        var first = audio.Request!;
        await EventCompletion.RunAsync(() => audio.End(first with { SessionId = Guid.NewGuid() }));
        Assert.Equal(a.QueueEntryId, player.Snapshot.QueueEntryId);
        var advanced = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        player.SnapshotChanged += (_, e) => { if (e.Snapshot.QueueEntryId == b.QueueEntryId && e.Snapshot.Audio?.Status == AudioPlaybackStatus.Playing) advanced.TrySetResult(); };
        await EventCompletion.RunAsync(() => { audio.End(first); audio.End(first); });
        await advanced.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(b.QueueEntryId, player.Snapshot.QueueEntryId);
        audio.EmitState(audio.State with { Status = AudioPlaybackStatus.Failed, ErrorMessage = "Output failed" });
        Assert.Equal(b.QueueEntryId, player.Snapshot.QueueEntryId);
        Assert.Equal(AudioPlaybackStatus.Failed, player.Snapshot.Audio?.Status);
        await player.StopAllAsync();
    }
    [Fact]
    public async Task FirstOutputRecoveryRegistersHistoryAndTracksProgressOnce()
    {
        using var temp = new TempDirectory("playback-retry-progress");
        var recorder = new RecordingHistory();
        var audio = new Audio { FailNext = true };
        var player = new PlaybackCoordinator(audio, DispatchProxy.Create<IVideoPlaybackService, Video>(), recorder, new Presentation(), new Preferences());
        var entry = Entry(temp.Path, "a") with { MediaId = Guid.NewGuid(), VersionPartId = Guid.NewGuid() };
        await Assert.ThrowsAsync<InvalidOperationException>(() => player.PlayItemAsync(entry));
        Assert.Equal(0, recorder.Started);
        await player.RetryOutputAsync(new(UseSharedMode: true));
        Assert.Equal(1, recorder.Started);
        audio.EmitState(audio.State with { Position = 42, Status = AudioPlaybackStatus.Paused });
        Assert.Equal(TimeSpan.FromSeconds(42), await recorder.PositionSaved.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        await player.SetOutputPreferencesAsync(new("wasapi/other"));
        Assert.Equal(1, recorder.Started);
        await player.CloseAudioPlaybackAsync();
        Assert.Null(player.Snapshot.Audio);
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public async Task VideoResumeWaitsForDurationAndCloseSavesFinalPosition(bool initiallySeekable)
    {
        using var temp = new TempDirectory("video-resume-ready");
        var recorder = new RecordingHistory();
        var video = DispatchProxy.Create<IVideoPlaybackService, Video>(); var backend = (Video)(object)video;
        backend.State = backend.State with { SessionId = Guid.NewGuid(), IsSeekable = initiallySeekable };
        var player = new PlaybackCoordinator(new Audio(), video, recorder, new Presentation(), new Preferences());
        var entry = Entry(temp.Path, "v") with { Kind = MediaLibraryItemKind.Video, MediaId = Guid.NewGuid(), VersionPartId = Guid.NewGuid(), PlaybackPosition = TimeSpan.FromSeconds(45) };
        await player.PlayItemAsync(entry);
        backend.Emit(backend.State with { IsSeekable = true });
        Assert.Equal(0, backend.SeekCalls);
        backend.Emit(backend.State with { Duration = 120 });
        await backend.SeekApplied.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, backend.SeekCalls); Assert.Equal(45, backend.State.Position);
        // Serializing output changes also waits for the deferred seek coordinator.
        await player.SetOutputPreferencesAsync(new());
        recorder.SaveRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
        backend.Close(backend.State with { Position = 47 });
        Assert.Equal(TimeSpan.FromSeconds(47), await recorder.PositionSaved.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        var flush = player.FlushPlaybackProgressAsync();
        Assert.False(flush.IsCompleted);
        recorder.SaveRelease.SetResult();
        await flush.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Null(player.Snapshot.Video); Assert.Equal(Guid.Empty, player.Snapshot.SessionId);
        Assert.DoesNotContain(player.PlaybackQueue, item => item.IsCurrent);
    }

    private sealed class RecordingHistory : IPlaybackHistory
    {
        public int Started;
        public TaskCompletionSource? SaveRelease;
        public TaskCompletionSource<TimeSpan?> PositionSaved { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task StartedAsync(PlaybackQueueEntry entry, TimeSpan? position)
        {
            Interlocked.Increment(ref Started);
            return Task.CompletedTask;
        }

        public Task PositionChangedAsync(PlaybackQueueEntry entry, TimeSpan? position, bool completed)
        {
            PositionSaved.TrySetResult(position);
            return SaveRelease?.Task ?? Task.CompletedTask;
        }
    }

    private static PlaybackQueueEntry Entry(string root, string name) {
        var path = Path.Combine(root, name + ".wav"); File.WriteAllBytes(path, [0]);
        return new(null, name, path, MediaLibraryItemKind.Audio);
    }
    internal sealed class Preferences : IPlaybackPreferences { public (bool, AudioRepeatMode) Load() => (false, AudioRepeatMode.Off); public void Save(bool shuffle, AudioRepeatMode repeat) { } }
    internal sealed class Presentation(Video? video = null) : IPlaybackPresentation {
        public int AudioOpenCount { get; private set; }
        public void ShowAudio() => AudioOpenCount++;
        public Task ClearQueueAsync() => Task.CompletedTask; public Task CloseCurrentAsync() => Task.CompletedTask;
        public Task RequestCurrentForegroundActivationAsync() => Task.CompletedTask;
        public bool BlockNext;
        public TaskCompletionSource Loading = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task ShowPlaylistAsync(IReadOnlyList<(string Title,string FilePath)> items, int startIndex, PlayerActivationIntent intent, bool defer, CancellationToken token)
        {
            if (video is not null) {
                video.Emit(video.State with { SessionId = Guid.NewGuid(), Status = VideoPlaybackStatus.Loading, Position = 0 });
                Loading.TrySetResult();
                if (BlockNext) { BlockNext = false; await Task.Delay(Timeout.Infinite, token); }
                video.Emit(video.State with { Status = video.StartPaused ? VideoPlaybackStatus.Paused : VideoPlaybackStatus.Playing, IsPaused = video.StartPaused, Duration = 120, IsSeekable = true });
            }
        }
    }
    public class Video : DispatchProxy {
        public IReadOnlyList<VideoTrackInfo> Tracks = [];
        public long? SelectedAudio;
        public long? SelectedSubtitle;
        public VideoPlaybackState State = VideoPlaybackState.Empty;
        public int SeekCalls;
        public bool StartPaused;
        public TaskCompletionSource SeekApplied { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private EventHandler<VideoPlaybackStateChangedEventArgs>? _changed;
        private EventHandler<VideoPlaybackClosedEventArgs>? _closed;
        private EventHandler<VideoPlaybackEndedEventArgs>? _ended;
        public void Emit(VideoPlaybackState state) { State = state; _changed?.Invoke(this, new(state)); }
        public void Close(VideoPlaybackState state) => _closed?.Invoke(this, new(state));
        public void End(string path, Guid sessionId) => _ended?.Invoke(this, new(path, sessionId));
        protected override object? Invoke(MethodInfo? method, object?[]? args) {
            if (method!.Name == "add_PlaybackStateChanged") _changed += (EventHandler<VideoPlaybackStateChangedEventArgs>)args![0]!;
            if (method.Name == "add_PlaybackClosed") _closed += (EventHandler<VideoPlaybackClosedEventArgs>)args![0]!;
            if (method.Name == "add_PlaybackEnded") _ended += (EventHandler<VideoPlaybackEndedEventArgs>)args![0]!;
            if (method.Name == "SeekAbsoluteAsync") {
                SeekCalls++;
                if (State.IsSeekable && State.Duration > 0) State = State with { Position = (double)args![0]! };
                SeekApplied.TrySetResult();
            }
            if (method.Name == "PrepareLoadAsync") StartPaused = (bool)args![0]!;
            if (method.Name == "SetAudioDelayAsync") Emit(State with { AudioDelay = (double)args![0]! });
            if (method.Name == "SetSubtitleDelayAsync") Emit(State with { SubtitleDelay = (double)args![0]! });
            if (method.Name == "SetHardwareDecodingAsync") Emit(State with { HardwareDecoding = (HardwareDecodingMode)args![0]! });
            if (method.Name == "SetVolumeAsync") Emit(State with { Volume = (double)args![0]! });
            if (method.Name == "SetMutedAsync") Emit(State with { IsMuted = (bool)args![0]! });
            if (method.Name == "SetSpeedAsync") Emit(State with { Speed = (double)args![0]! });
            if (method.Name == "SetPausedAsync") Emit(State with { IsPaused = (bool)args![0]!, Status = (bool)args[0]! ? VideoPlaybackStatus.Paused : VideoPlaybackStatus.Playing });
            if (method.Name == "SelectAudioTrackAsync") SelectedAudio = (long?)args![0];
            if (method.Name == "SelectSubtitleTrackAsync") SelectedSubtitle = (long?)args![0];
            if (method.ReturnType == typeof(Task<IReadOnlyList<VideoTrackInfo>>)) return Task.FromResult(Tracks);
            if (method.Name == "get_OutputGeneration") return 1L;
            if (method.ReturnType == typeof(Task)) return Task.CompletedTask;
            if (method.ReturnType == typeof(Task<VideoPlaybackState>)) return Task.FromResult(State);
            if (method.Name == "get_SessionId") return State.SessionId;
            return null;
        }
    }
    private sealed class Audio : IAudioPlaybackService, IAudioOutputService {
        public event EventHandler<AudioPlaybackStateChangedEventArgs>? StateChanged;
        public event EventHandler<AudioMediaChangedEventArgs>? MediaChanged;
        public event EventHandler<AudioPlaybackEndedEventArgs>? PlaybackEnded;
        public AudioPlaybackState State = AudioPlaybackState.Empty;
        public AudioPlaybackRequest? Request; public bool BlockNext; public bool FailNext;
        public event EventHandler<AudioOutputChangedEventArgs>? OutputChanged;
        public event EventHandler? OutputDevicesChanged;
        public AudioOutputPreferences OutputPreferences => new();
        public AudioOutputSnapshot Output => new(State.SessionId, new(), null, AudioOutputMode.Shared, AudioOutputStatus.Ready);
        public Task<IReadOnlyList<AudioOutputDevice>> GetOutputDevicesAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<AudioOutputDevice>>([]);
        public Task RetryOutputAsync(AudioOutputRetry? retry = null, CancellationToken cancellationToken = default) {
            EmitState(State with { SessionId = Guid.NewGuid(), Status = AudioPlaybackStatus.Loading });
            EmitState(State with { Status = AudioPlaybackStatus.Playing, Duration = 120, IsSeekable = true });
            return Task.CompletedTask;
        }
        public Task SetOutputPreferencesAsync(AudioOutputPreferences preferences, CancellationToken cancellationToken = default) => RetryOutputAsync(cancellationToken: cancellationToken);
        public TaskCompletionSource Loading = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task PlayAsync(AudioPlaybackRequest request, CancellationToken cancellationToken = default) {
            Request = request with { SessionId = Guid.NewGuid() };
            EmitState(State with { SessionId = Request.SessionId, Status = AudioPlaybackStatus.Loading });
            Loading.TrySetResult();
            if (FailNext) { FailNext = false; EmitState(State with { Status = AudioPlaybackStatus.Failed }); throw new InvalidOperationException("Initial output failed."); }
            if (BlockNext) { BlockNext = false; await Task.Delay(Timeout.Infinite, cancellationToken); }
            EmitState(State with { Status = request.StartPaused ? AudioPlaybackStatus.Paused : AudioPlaybackStatus.Playing, Duration = 120, IsSeekable = true });
        }
        public void EmitState(AudioPlaybackState state) { State = state; StateChanged?.Invoke(this, new(state)); }
        public void End(AudioPlaybackRequest request) => PlaybackEnded?.Invoke(this, new(request));
        public Task<AudioPlaybackState> GetPlaybackStateAsync(CancellationToken cancellationToken = default) => Task.FromResult(State);
        public Task StopAsync(CancellationToken cancellationToken = default) { EmitState(State with { Status = AudioPlaybackStatus.Stopped }); return Task.CompletedTask; }
        public Task CloseAsync(CancellationToken cancellationToken = default) { EmitState(AudioPlaybackState.Empty); return Task.CompletedTask; }
        public Task SetPausedAsync(bool value, CancellationToken cancellationToken = default) { EmitState(State with { Status = value ? AudioPlaybackStatus.Paused : AudioPlaybackStatus.Playing }); return Task.CompletedTask; }
        public Task SeekAbsoluteAsync(double value, CancellationToken cancellationToken = default) { EmitState(State with { Position = value }); return Task.CompletedTask; }
        public Task SetVolumeAsync(double value, CancellationToken cancellationToken = default) { EmitState(State with { Volume = value }); return Task.CompletedTask; }
        public Task SetMutedAsync(bool value, CancellationToken cancellationToken = default) { EmitState(State with { IsMuted = value }); return Task.CompletedTask; }
        public TaskCompletionSource? SpeedChange;
        public Task SetSpeedAsync(double value, CancellationToken cancellationToken = default)
        {
            EmitState(State with { Speed = value });
            return SpeedChange?.Task ?? Task.CompletedTask;
        }
    }
}
