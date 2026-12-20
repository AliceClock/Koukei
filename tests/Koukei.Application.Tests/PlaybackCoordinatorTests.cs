using System.Reflection;
using Koukei.Application.Playback;
using Koukei.Application.Models;
using Koukei.Audio;
using Koukei.Video;
namespace Koukei.Application.Tests;
public sealed class PlaybackCoordinatorTests
{
    private sealed record OptionFixture(PlayerOptions Current) : IPlayerOptions;
    internal sealed class Choices : IVideoPreferences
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
    public async Task EpisodesUseTrackIdentityWithoutReusingIndexesPathsOrOffsets()
    {
        using var temp = new TempDirectory("episodes");
        PlaybackQueueEntry Episode(string name) => Entry(temp.Path, name) with { Kind = MediaLibraryItemKind.Video };
        var service = DispatchProxy.Create<IVideoPlaybackService, Video>();
        var video = (Video)(object)service;
        var choices = new Choices();
        var player = new PlaybackCoordinator(new Audio(), service, new RecordingHistory(), new Presentation(video),
            new Preferences(), new OptionFixture(new() { AudioLanguage = "en", SubtitleMode = 1, SubtitleLanguage = "en",
                TrackSelection = new() { RememberSeries = true } }), choices);
        var first = Episode("Show.S01E01");
        var second = Episode("Show.S01E02");
        var token = TestContext.Current.CancellationToken;
        var japanese = new VideoTrackInfo(1, VideoTrackType.Audio, "Original", "jpn", null, false, 1);
        var english = new VideoTrackInfo(2, VideoTrackType.Audio, null, "en", null, false, 2);
        var chinese = new VideoTrackInfo(3, VideoTrackType.Subtitle, null, "und", null, false,
            ExternalPath: Path.Combine(temp.Path, "Show.S01E01.chs.srt"));
        var subtitles = new VideoTrackInfo(4, VideoTrackType.Subtitle, null, "eng", null, false, 4);
        video.Tracks = [japanese, english, chinese, subtitles];
        await player.PlayPlaylistAsync([first], 0, token);
        var session = video.State.SessionId;
        await player.ChooseTrackAsync(session, VideoTrackType.Audio, japanese, null, token);
        await player.ChooseTrackAsync(session, VideoTrackType.Subtitle, chinese, null, token);
        await player.SetVideoDelaysAsync(.4, -.3, first.QueueEntryId, session, token);
        video.Tracks = [english with { Id = 8, FfIndex = 1 }, japanese with { Id = 9, FfIndex = 2 }, subtitles,
            chinese with { Id = 10, ExternalPath = Path.Combine(temp.Path, "Show.S01E02.chs.srt") }];
        await player.PlayPlaylistAsync([second], 0, token);
        Assert.Equal(9, video.SelectedAudio);
        Assert.Equal(10, video.SelectedSubtitle);
        Assert.Equal(0, video.State.SubtitleDelay);
        await player.PlayPlaylistAsync([Episode("Other.S01E01")], 0, token);
        Assert.Equal(8, video.SelectedAudio);
        Assert.Equal(4, video.SelectedSubtitle);
        choices.Save(second.FilePath, new(AudioIndex: 1, SubtitlesOff: true));
        await player.PlayPlaylistAsync([second], 0, token);
        Assert.Equal(8, video.SelectedAudio);
        Assert.Null(video.SelectedSubtitle);
        await player.PlayPlaylistAsync([second with { RequestId = Guid.NewGuid(), PreferredSubtitleFfIndex = 4,
            PreferredAudioFfIndex = 1 }], 0, token);
        Assert.Equal(4, video.SelectedSubtitle);
        Assert.Equal(8, video.SelectedAudio);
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
        await player.PlayPlaylistAsync([a, b], 0, cancellationToken: TestContext.Current.CancellationToken);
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
        var testToken = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("audio-presentation-intent");
        var audio = new Audio();
        var presentation = new Presentation();
        var player = new PlaybackCoordinator(audio, DispatchProxy.Create<IVideoPlaybackService, Video>(),
            new RecordingHistory(), presentation, new Preferences());
        var a = Entry(temp.Path, "a");
        var b = Entry(temp.Path, "b");
        var c = Entry(temp.Path, "c");
        await player.PlayPlaylistAsync([a, b, c], 0, cancellationToken: testToken);
        Assert.Equal(1, presentation.AudioOpenCount);

        await EventCompletion.RunAsync(() => audio.End(audio.Request!));
        Assert.Equal(b.QueueEntryId, player.Snapshot.QueueEntryId);
        await player.PlayNextAsync(activationIntent: PlayerActivationIntent.BackgroundContinuation, cancellationToken: testToken);
        Assert.Equal(c.QueueEntryId, player.Snapshot.QueueEntryId);
        player.RepeatMode = AudioRepeatMode.All;
        await player.SuspendAsync(testToken);
        await player.ResumeAsync(testToken);
        Assert.Equal(1, presentation.AudioOpenCount);

        await player.PlayQueueItemAsync(a.QueueEntryId, cancellationToken: testToken);
        Assert.Equal(2, presentation.AudioOpenCount);
        await player.RemoveQueueItemAsync(a.QueueEntryId, cancellationToken: testToken);
        Assert.Equal(b.QueueEntryId, player.Snapshot.QueueEntryId);
        Assert.Equal(2, presentation.AudioOpenCount);
        await player.StopAllAsync(testToken);
    }

    [Fact]
    public async Task ClosingVideoCancelsLoadingBeforeWaitingForPresentation()
    {
        var testToken = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("video-close-loading");
        var recorder = new RecordingHistory();
        var video = DispatchProxy.Create<IVideoPlaybackService, Video>(); var backend = (Video)(object)video;
        var presentation = new Presentation(backend) { BlockNext = true };
        var player = new PlaybackCoordinator(new Audio(), video, recorder, presentation, new Preferences());
        var loading = player.PlayItemAsync(Entry(temp.Path, "video") with { Kind = MediaLibraryItemKind.Video }, cancellationToken: testToken);
        await presentation.Loading.Task.WaitAsync(TimeSpan.FromSeconds(5), testToken);
        player.CancelPendingVideoActivation(backend.State.SessionId);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => loading.WaitAsync(TimeSpan.FromSeconds(5), testToken));
        await player.StopAllAsync(testToken).WaitAsync(TimeSpan.FromSeconds(5), testToken);
    }

    [Fact]
    public async Task RemovingInactiveEntryKeepsEofActiveAndClickUsesIdentityAfterReorder()
    {
        var testToken = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("queue-stable-click");
        var recorder = new RecordingHistory();
        var audio = new Audio();
        var player = new PlaybackCoordinator(audio, DispatchProxy.Create<IVideoPlaybackService, Video>(), recorder, new Presentation(), new Preferences());
        var a = Entry(temp.Path, "a"); var b = Entry(temp.Path, "b"); var c = Entry(temp.Path, "c");
        await player.PlayPlaylistAsync([a, b, c], 0, cancellationToken: testToken);
        var first = audio.Request!;
        await player.RemoveQueueItemAsync(c.QueueEntryId, cancellationToken: testToken);
        await EventCompletion.RunAsync(() => audio.End(first));
        Assert.Equal(b.QueueEntryId, player.Snapshot.QueueEntryId);
        var selectedId = a.QueueEntryId;
        await player.MoveQueueItemAsync(a.QueueEntryId, b.QueueEntryId, QueuePlacement.After, testToken);
        await player.PlayQueueItemAsync(selectedId, cancellationToken: testToken);
        Assert.Equal(a.QueueEntryId, player.Snapshot.QueueEntryId);
        await player.StopAllAsync(testToken);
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
    public async Task SubtitlePositionsArePerFileAndIgnoreLateDragReleases()
    {
        using var temp = new TempDirectory("subtitle-positions");
        var token = TestContext.Current.CancellationToken;
        var choices = new Choices();
        var video = DispatchProxy.Create<IVideoPlaybackService, Video>();
        var player = new PlaybackCoordinator(new Audio(), video, new RecordingHistory(),
            new Presentation((Video)(object)video), new Preferences(), new OptionFixture(new()), choices);
        var first = Entry(temp.Path, "one") with { Kind = MediaLibraryItemKind.Video };
        var other = Entry(temp.Path, "two") with { Kind = MediaLibraryItemKind.Video };
        await player.PlayItemAsync(first, cancellationToken: token);
        var session = player.Snapshot.SessionId;
        player.RememberSubtitlePosition(session, false, 100, 22, keepVertical: true);
        Assert.Null(player.SubtitlePositions(session).PrimaryPosition);
        player.RememberSubtitlePosition(session, false, 68);
        player.RememberSubtitlePosition(session, true, 24, 63);
        await player.PlayItemAsync(other, cancellationToken: token);
        player.RememberSubtitlePosition(session, false, 44);
        Assert.Null(player.SubtitlePositions(player.Snapshot.SessionId).PrimaryPosition);
        Assert.Equal(0, player.SubtitlePositions(player.Snapshot.SessionId).SecondaryPosition);
        await player.PlayItemAsync(first, cancellationToken: token);
        var restored = player.SubtitlePositions(player.Snapshot.SessionId);
        Assert.Equal(22, restored.PrimaryHorizontal);
        Assert.Equal(63, restored.SecondaryHorizontal);
        Assert.Equal(68, restored.PrimaryPosition);
        Assert.Equal(24, restored.SecondaryPosition);
        await player.StopAllAsync(token);
    }

    [Fact]
    public async Task VideoSynchronizationSurvivesReplayButResetsForAnotherPartAndRejectsOldControls()
    {
        var testToken = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("video-sync-identity");
        var recorder = new RecordingHistory();
        var video = DispatchProxy.Create<IVideoPlaybackService, Video>(); var backend = (Video)(object)video;
        var player = new PlaybackCoordinator(new Audio(), video, recorder, new Presentation(backend), new Preferences());
        var first = Entry(temp.Path, "v") with { Kind = MediaLibraryItemKind.Video, VersionPartId = Guid.NewGuid() };
        await player.PlayItemAsync(first, cancellationToken: testToken); var old = player.Snapshot;
        await player.SetVideoDelaysAsync(.3, -.2, first.QueueEntryId, old.SessionId, testToken);
        await player.ReplayCurrentAsync(cancellationToken: testToken);
        Assert.Equal(.3, backend.State.AudioDelay); Assert.Equal(-.2, backend.State.SubtitleDelay);
        var second = first with { QueueEntryId = Guid.NewGuid(), VersionPartId = Guid.NewGuid() };
        await player.PlayItemAsync(second, cancellationToken: testToken);
        Assert.Equal(0, backend.State.AudioDelay); Assert.Equal(0, backend.State.SubtitleDelay);
        await player.SetVideoDelaysAsync(2, 2, first.QueueEntryId, old.SessionId, testToken);
        Assert.Equal(0, backend.State.AudioDelay); Assert.Equal(0, backend.State.SubtitleDelay);
        await player.StopAllAsync(testToken);
    }

    [Fact]
    public async Task VideoWakeRestoresPauseDecodingAndSynchronization()
    {
        var testToken = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("video-wake-controls");
        var recorder = new RecordingHistory();
        var video = DispatchProxy.Create<IVideoPlaybackService, Video>(); var backend = (Video)(object)video;
        var player = new PlaybackCoordinator(new Audio(), video, recorder, new Presentation(backend), new Preferences());
        await player.PlayItemAsync(Entry(temp.Path, "video") with { Kind = MediaLibraryItemKind.Video }, cancellationToken: testToken);
        backend.Emit(backend.State with { Position = 119, IsPaused = true, Status = VideoPlaybackStatus.Paused, HardwareDecoding = HardwareDecodingMode.Software,
            AudioDelay = .6, SubtitleDelay = -.8, Volume = 23, IsMuted = true, Speed = 1.25 });
        var session = backend.State.SessionId;
        await player.SuspendAsync(testToken); await player.ResumeAsync(testToken);
        Assert.NotEqual(session, backend.State.SessionId); Assert.True(backend.StartPaused);
        Assert.Equal(VideoPlaybackStatus.Paused, backend.State.Status); Assert.Equal(119, backend.State.Position);
        Assert.Equal(.6, backend.State.AudioDelay); Assert.Equal(-.8, backend.State.SubtitleDelay);
        Assert.Equal(HardwareDecodingMode.Software, backend.State.HardwareDecoding);
        Assert.Equal(23, backend.State.Volume); Assert.True(backend.State.IsMuted); Assert.Equal(1.25, backend.State.Speed);
        await player.StopAllAsync(testToken);
    }

    [Fact]
    public async Task SleepCancelsInFlightAudioLoadAndWakeRestartsOnlyOnce()
    {
        var testToken = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("audio-loading-sleep");
        var recorder = new RecordingHistory();
        var audio = new Audio { BlockNext = true };
        var player = new PlaybackCoordinator(audio, DispatchProxy.Create<IVideoPlaybackService, Video>(), recorder, new Presentation(), new Preferences());
        var loading = player.PlayItemAsync(Entry(temp.Path, "loading"), cancellationToken: testToken);
        await audio.Loading.Task.WaitAsync(TimeSpan.FromSeconds(5), testToken);
        await player.SuspendAsync(testToken).WaitAsync(TimeSpan.FromSeconds(5), testToken);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => loading);
        await player.ResumeAsync(testToken); var session = audio.Request!.SessionId;
        await player.ResumeAsync(testToken); Assert.Equal(session, audio.Request!.SessionId);
        Assert.Equal(AudioPlaybackStatus.Playing, audio.State.Status);
        await player.StopAllAsync(testToken);
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task WakeRestoresIntentAndExactPositionWithoutDuplicatingHistory(bool paused)
    {
        var testToken = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("playback-wake");
        var recorder = new RecordingHistory();
        var audio = new Audio();
        var player = new PlaybackCoordinator(audio, DispatchProxy.Create<IVideoPlaybackService, Video>(), recorder, new Presentation(), new Preferences());
        var item = Entry(temp.Path, "wake") with { MediaId = Guid.NewGuid() };
        await player.PlayItemAsync(item, cancellationToken: testToken);
        var old = audio.Request!;
        audio.EmitState(audio.State with { Status = paused ? AudioPlaybackStatus.Paused : AudioPlaybackStatus.Playing,
            Position = 119, Duration = 120, IsSeekable = true, Volume = 27, IsMuted = true, Speed = 1.5 });
        await player.SuspendAsync(testToken); await player.SuspendAsync(testToken);
        Assert.False(player.HasPendingVideoRecovery);
        await player.ResumeAsync(testToken); await player.ResumeAsync(testToken);
        Assert.NotEqual(old.SessionId, audio.Request!.SessionId);
        Assert.True(audio.Request.StartPaused);
        Assert.Equal(paused ? AudioPlaybackStatus.Paused : AudioPlaybackStatus.Playing, audio.State.Status);
        Assert.Equal(119, audio.State.Position); Assert.Equal(27, audio.State.Volume); Assert.True(audio.State.IsMuted); Assert.Equal(1.5, audio.State.Speed);
        Assert.Equal(1, recorder.Started);
        await EventCompletion.RunAsync(() => audio.End(old));
        Assert.Equal(item.QueueEntryId, player.Snapshot.QueueEntryId);
        await player.StopAllAsync(testToken);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task SelectionOrStopDiscardsSleepingRecovery(bool stop)
    {
        var testToken = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("playback-wake-superseded");
        var recorder = new RecordingHistory();
        var audio = new Audio();
        var player = new PlaybackCoordinator(audio, DispatchProxy.Create<IVideoPlaybackService, Video>(), recorder, new Presentation(), new Preferences());
        await player.PlayItemAsync(Entry(temp.Path, "old"), cancellationToken: testToken); await player.SuspendAsync(testToken);
        var next = Entry(temp.Path, "new");
        if (stop) await player.StopAllAsync(testToken); else await player.PlayItemAsync(next, cancellationToken: testToken);
        await player.ResumeAsync(testToken);
        Assert.Equal(stop ? null : (Guid?)next.QueueEntryId, player.Snapshot.QueueEntryId);
        await player.StopAllAsync(testToken);
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task UserSelectionOrStopCancelsAnAutomaticNextLoad(bool stop)
    {
        var testToken = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("playback-continuation-cancel");
        var recorder = new RecordingHistory();
        var audio = new Audio();
        var player = new PlaybackCoordinator(audio, DispatchProxy.Create<IVideoPlaybackService, Video>(), recorder, new Presentation(), new Preferences());
        var a = Entry(temp.Path, "a"); var b = Entry(temp.Path, "b"); var c = Entry(temp.Path, "c");
        await player.PlayPlaylistAsync([a, b], 0, cancellationToken: testToken);
        var first = audio.Request!;
        audio.BlockNext = true; audio.Loading = new(TaskCreationOptions.RunContinuationsAsynchronously);
        audio.End(first);
        await audio.Loading.Task.WaitAsync(TimeSpan.FromSeconds(5), testToken);
        if (stop)
        {
            await player.StopAllAsync(testToken).WaitAsync(TimeSpan.FromSeconds(5), testToken);
            Assert.Null(player.Snapshot.QueueEntryId);
        }
        else
        {
            await player.PlayItemAsync(c, cancellationToken: testToken).WaitAsync(TimeSpan.FromSeconds(5), testToken);
            Assert.Equal(c.QueueEntryId, player.Snapshot.QueueEntryId);
            await player.StopAllAsync(testToken);
        }
    }

    [Fact]
    public async Task FinalEofRetainsStoppedItemAndSystemPlayLoadsANewSession()
    {
        var testToken = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("playback-final-eof");
        var recorder = new RecordingHistory();
        var audio = new Audio();
        var player = new PlaybackCoordinator(audio, DispatchProxy.Create<IVideoPlaybackService, Video>(), recorder, new Presentation(), new Preferences());
        var a = Entry(temp.Path, "a"); await player.PlayItemAsync(a, cancellationToken: testToken);
        var first = audio.Request!;
        await EventCompletion.RunAsync(() => { audio.End(first); audio.End(first); });
        Assert.Equal(a.QueueEntryId, player.Snapshot.QueueEntryId);
        Assert.Equal(AudioPlaybackStatus.Stopped, player.Snapshot.Audio?.Status);
        await player.SetPausedAsync(false, first.SessionId, cancellationToken: testToken);
        Assert.NotEqual(first.SessionId, player.Snapshot.SessionId);
        Assert.Equal(AudioPlaybackStatus.Playing, player.Snapshot.Audio?.Status);
        await player.StopAllAsync(testToken);
    }

    [Fact]
    public async Task MovingOnePartMovesTheWholeSequenceAndPreservesCurrentIdentity()
    {
        var testToken = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("playback-sequence-move");
        var recorder = new RecordingHistory();
        var player = new PlaybackCoordinator(new Audio(), DispatchProxy.Create<IVideoPlaybackService, Video>(), recorder, new Presentation(), new Preferences());
        var sequence = Guid.NewGuid();
        var parts = new[] { Entry(temp.Path, "p0"), Entry(temp.Path, "p1"), Entry(temp.Path, "p2") }
            .Select(entry => entry with { VersionSequenceId = sequence }).ToArray();
        var other = Entry(temp.Path, "other");
        await player.PlayPlaylistAsync([.. parts, other], 1, cancellationToken: testToken);
        await player.MoveQueueItemAsync(parts[1].QueueEntryId, other.QueueEntryId, QueuePlacement.After, testToken);
        Assert.Equal(new[] { other.QueueEntryId, parts[0].QueueEntryId, parts[1].QueueEntryId, parts[2].QueueEntryId }, player.PlaybackQueue.Select(entry => entry.QueueEntryId));
        Assert.Equal(parts[1].QueueEntryId, player.Snapshot.QueueEntryId);
        await player.MoveQueueItemAsync(parts[2].QueueEntryId, parts[0].QueueEntryId, QueuePlacement.Before, testToken);
        Assert.Equal(other.QueueEntryId, player.PlaybackQueue[0].QueueEntryId);
        await player.StopAllAsync(testToken);
    }
    [Fact]
    public async Task RapidLoadsCancelOldActivationAndRepeatedPathsRetainQueueIdentity()
    {
        var testToken = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("playback-coordination");
        var recorder = new RecordingHistory();
        var audio = new Audio { BlockNext = true };
        var player = new PlaybackCoordinator(audio, DispatchProxy.Create<IVideoPlaybackService, Video>(), recorder, new Presentation(), new Preferences());
        var a = Entry(temp.Path, "a"); var b = Entry(temp.Path, "b");
        var pending = player.PlayItemAsync(a, cancellationToken: testToken);
        await audio.Loading.Task.WaitAsync(TimeSpan.FromSeconds(5), testToken);
        await player.PlayItemAsync(b, cancellationToken: testToken).WaitAsync(TimeSpan.FromSeconds(5), testToken);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        var sessionB = player.Snapshot.SessionId;
        await player.PlayItemAsync(a, cancellationToken: testToken);
        Assert.NotEqual(sessionB, player.Snapshot.SessionId);
        Assert.Equal(a.QueueEntryId, player.Snapshot.QueueEntryId);
        Assert.Equal(2, player.PlaybackQueue.Count);
        var current = player.Snapshot.SessionId;
        audio.EmitState(AudioPlaybackState.Empty with { SessionId = sessionB, Status = AudioPlaybackStatus.Playing, Position = 99 });
        Assert.Equal(current, player.Snapshot.Audio?.SessionId);
        await player.CloseAudioPlaybackAsync(cancellationToken: testToken);
        Assert.Null(player.Snapshot.Audio);
        Assert.Equal(Guid.Empty, player.Snapshot.SessionId);
        Assert.DoesNotContain(player.PlaybackQueue, item => item.IsCurrent);
        await player.StopAllAsync(testToken);
    }
    [Fact]
    public async Task StaleOrDuplicateEofCannotAdvanceAndFailureRetainsCurrentQueueItem()
    {
        var testToken = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("playback-eof");
        var recorder = new RecordingHistory();
        var audio = new Audio();
        var player = new PlaybackCoordinator(audio, DispatchProxy.Create<IVideoPlaybackService, Video>(), recorder, new Presentation(), new Preferences());
        var a = Entry(temp.Path, "a"); var b = Entry(temp.Path, "b");
        await player.PlayPlaylistAsync([a, b], 0, cancellationToken: testToken);
        var first = audio.Request!;
        await EventCompletion.RunAsync(() => audio.End(first with { SessionId = Guid.NewGuid() }));
        Assert.Equal(a.QueueEntryId, player.Snapshot.QueueEntryId);
        var advanced = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        player.SnapshotChanged += (_, e) => { if (e.Snapshot.QueueEntryId == b.QueueEntryId && e.Snapshot.Audio?.Status == AudioPlaybackStatus.Playing) advanced.TrySetResult(); };
        await EventCompletion.RunAsync(() => { audio.End(first); audio.End(first); });
        await advanced.Task.WaitAsync(TimeSpan.FromSeconds(5), testToken);
        Assert.Equal(b.QueueEntryId, player.Snapshot.QueueEntryId);
        audio.EmitState(audio.State with { Status = AudioPlaybackStatus.Failed, ErrorMessage = "Output failed" });
        Assert.Equal(b.QueueEntryId, player.Snapshot.QueueEntryId);
        Assert.Equal(AudioPlaybackStatus.Failed, player.Snapshot.Audio?.Status);
        await player.StopAllAsync(testToken);
    }
    [Fact]
    public async Task FirstOutputRecoveryRegistersHistoryAndTracksProgressOnce()
    {
        var testToken = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("playback-retry-progress");
        var recorder = new RecordingHistory();
        var audio = new Audio { FailNext = true };
        var player = new PlaybackCoordinator(audio, DispatchProxy.Create<IVideoPlaybackService, Video>(), recorder, new Presentation(), new Preferences());
        var entry = Entry(temp.Path, "a") with { MediaId = Guid.NewGuid(), VersionPartId = Guid.NewGuid() };
        await Assert.ThrowsAsync<InvalidOperationException>(() => player.PlayItemAsync(entry, cancellationToken: testToken));
        Assert.Equal(0, recorder.Started);
        await player.RetryOutputAsync(new(UseSharedMode: true), testToken);
        Assert.Equal(1, recorder.Started);
        audio.EmitState(audio.State with { Position = 42, Status = AudioPlaybackStatus.Paused });
        Assert.Equal(TimeSpan.FromSeconds(42), await recorder.PositionSaved.Task.WaitAsync(TimeSpan.FromSeconds(5), testToken));
        await player.SetOutputPreferencesAsync(new("wasapi/other"), testToken);
        Assert.Equal(1, recorder.Started);
        await player.CloseAudioPlaybackAsync(cancellationToken: testToken);
        Assert.Null(player.Snapshot.Audio);
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public async Task VideoResumeWaitsForDurationAndCloseSavesFinalPosition(bool initiallySeekable)
    {
        var testToken = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("video-resume-ready");
        var recorder = new RecordingHistory();
        var video = DispatchProxy.Create<IVideoPlaybackService, Video>(); var backend = (Video)(object)video;
        backend.State = backend.State with { SessionId = Guid.NewGuid(), IsSeekable = initiallySeekable };
        var player = new PlaybackCoordinator(new Audio(), video, recorder, new Presentation(), new Preferences());
        var entry = Entry(temp.Path, "v") with { Kind = MediaLibraryItemKind.Video, MediaId = Guid.NewGuid(), VersionPartId = Guid.NewGuid(), PlaybackPosition = TimeSpan.FromSeconds(45) };
        await player.PlayItemAsync(entry, cancellationToken: testToken);
        Assert.Equal(TimeSpan.FromSeconds(45), recorder.StartPosition);
        backend.Emit(backend.State with { IsSeekable = true });
        Assert.Equal(0, backend.SeekCalls);
        backend.Emit(backend.State with { Duration = 120 });
        await backend.SeekApplied.Task.WaitAsync(TimeSpan.FromSeconds(5), testToken);
        Assert.Equal(1, backend.SeekCalls); Assert.Equal(45, backend.State.Position);
        // Serializing output changes also waits for the deferred seek coordinator.
        await player.SetOutputPreferencesAsync(new(), testToken);
        recorder.SaveRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
        backend.Close(backend.State with { Position = 47 });
        Assert.Equal(TimeSpan.FromSeconds(47), await recorder.PositionSaved.Task.WaitAsync(TimeSpan.FromSeconds(5), testToken));
        var flush = player.FlushPlaybackProgressAsync();
        Assert.False(flush.IsCompleted);
        recorder.SaveRelease.SetResult();
        await flush.WaitAsync(TimeSpan.FromSeconds(5), testToken);
        Assert.Null(player.Snapshot.Video); Assert.Equal(Guid.Empty, player.Snapshot.SessionId);
        Assert.DoesNotContain(player.PlaybackQueue, item => item.IsCurrent);
    }

    [Theory]
    [InlineData(2.5)]
    [InlineData(119)]
    public async Task DelayedWakeUsesSnapshotEvenOutsideHistoryRange(double position)
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("delayed-video-wake");
        var video = DispatchProxy.Create<IVideoPlaybackService, Video>();
        var backend = (Video)(object)video;
        var view = new Presentation(backend);
        var player = new PlaybackCoordinator(new Audio(), video, new RecordingHistory(), view, new Preferences());
        await player.PlayItemAsync(Entry(temp.Path, "video") with { Kind = MediaLibraryItemKind.Video,
            PlaybackPosition = TimeSpan.FromSeconds(22) }, token);
        backend.Emit(backend.State with { Position = position, IsPaused = true, Status = VideoPlaybackStatus.Paused });
        await player.SuspendAsync(token);
        Assert.True(player.HasPendingVideoRecovery);
        await player.SuspendAsync(token);
        Assert.True(player.HasPendingVideoRecovery);
        view.DelayDuration = true;
        await player.ResumeAsync(token);
        Assert.False(player.HasPendingVideoRecovery);
        Assert.Equal(1, backend.SeekCalls);
        backend.Emit(backend.State with { IsSeekable = true, Duration = 120 });
        await player.SetOutputPreferencesAsync(new(), token);
        Assert.Equal(2, backend.SeekCalls);
        Assert.Equal(position, backend.State.Position);
        Assert.True(backend.State.IsPaused);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PendingVideoWakeIsDiscardedOnStopOrReplacement(bool stop)
    {
        var testToken = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("cancel-video-wake");
        var video = DispatchProxy.Create<IVideoPlaybackService, Video>();
        var backend = (Video)(object)video;
        var player = new PlaybackCoordinator(new Audio(), video, new RecordingHistory(),
            new Presentation(backend), new Preferences());
        await player.PlayItemAsync(Entry(temp.Path, "video") with { Kind = MediaLibraryItemKind.Video }, cancellationToken: testToken);
        await player.SuspendAsync(testToken);
        Assert.True(player.HasPendingVideoRecovery);
        var next = Entry(temp.Path, "replacement");
        if (stop) await player.StopAllAsync(testToken);
        else await player.PlayItemAsync(next, cancellationToken: testToken);
        Assert.False(player.HasPendingVideoRecovery);
        await player.ResumeAsync(testToken);
        Assert.Equal(stop ? null : (Guid?)next.QueueEntryId, player.Snapshot.QueueEntryId);
        await player.StopAllAsync(testToken);
    }

    [Fact]
    public async Task DeferredResumeDoesNotFollowARepeatedPathIntoTheNextSession()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("repeated-video");
        var video = DispatchProxy.Create<IVideoPlaybackService, Video>();
        var backend = (Video)(object)video;
        var presentation = new Presentation(backend) { DelayDuration = true };
        var player = new PlaybackCoordinator(new Audio(), video, new RecordingHistory(), presentation, new Preferences());
        var first = Entry(temp.Path, "repeat") with { Kind = MediaLibraryItemKind.Video,
            PlaybackPosition = TimeSpan.FromSeconds(22) };
        var next = first with { QueueEntryId = Guid.NewGuid(), PlaybackPosition = TimeSpan.FromSeconds(36) };
        await player.PlayPlaylistAsync([first, next], 0, token);
        var previous = backend.State;
        await player.PlayQueueItemAsync(next.QueueEntryId, token);
        var current = backend.State;
        Assert.NotEqual(previous.SessionId, current.SessionId);
        backend.Emit(previous with { IsSeekable = true, Duration = 120 });
        Assert.Equal(0, backend.SeekCalls);
        backend.Emit(current with { IsSeekable = true, Duration = 120 });
        await player.SetOutputPreferencesAsync(new(), token);
        Assert.Equal(1, backend.SeekCalls);
        Assert.Equal(33, backend.State.Position); // second local bookmark, minus default three-second lead-in
    }

    [Theory]
    [InlineData(39, 5, false, 34)]
    [InlineData(39, 0, false, 39)]
    [InlineData(39, 5, true, 39)]
    [InlineData(6, 10, false, 0)]
    [InlineData(6, 5, false, 1)]
    [InlineData(114, 10, false, 0)]
    public async Task LocalVideoRewindUsesOriginalBoundariesAndRespectsExternalStarts(int mark, int rewind, bool external, int expected)
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("video-rewind");
        var service = DispatchProxy.Create<IVideoPlaybackService, Video>();
        var video = (Video)(object)service;
        var player = new PlaybackCoordinator(new Audio(), service, new RecordingHistory(), new Presentation(video),
            new Preferences(), new OptionFixture(new() { VideoBehavior = new() { StartPaused = true, ResumeRewind = rewind } }));
        var item = Entry(temp.Path, "one") with { Kind = MediaLibraryItemKind.Video, PlaybackPosition = TimeSpan.FromSeconds(mark),
            RequestId = external ? Guid.NewGuid() : null };
        await player.PlayPlaylistAsync([item], 0, token);
        Assert.Equal(expected, video.State.Position);
        Assert.Equal(!external, video.State.IsPaused);
    }

    [Theory]
    [InlineData(39, 36, 39)]
    [InlineData(6, 3, 6)]
    [InlineData(39, 24, 24)]
    public async Task ClosingARewoundPausedFrameKeepsTheBookmarkUntilTheUserMoves(int mark, int position, int expected)
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("paused-bookmark");
        var service = DispatchProxy.Create<IVideoPlaybackService, Video>();
        var video = (Video)(object)service;
        var history = new RecordingHistory();
        var player = new PlaybackCoordinator(new Audio(), service, history, new Presentation(video),
            new Preferences(), new OptionFixture(new() { VideoBehavior = new() { StartPaused = true } }));
        var item = Entry(temp.Path, "paused") with { Kind = MediaLibraryItemKind.Video, PlaybackPosition = TimeSpan.FromSeconds(mark) };
        await player.PlayPlaylistAsync([item], 0, token);
        Assert.Equal(mark - 3, video.State.Position);
        Assert.Equal(TimeSpan.FromSeconds(mark), history.StartPosition);
        video.Close(video.State with { Position = position });
        await player.FlushPlaybackProgressAsync();
        Assert.Equal(TimeSpan.FromSeconds(expected), await history.PositionSaved.Task.WaitAsync(TimeSpan.FromSeconds(2), token));
    }

    [Theory]
    [InlineData(VideoEndAction.Home)]
    [InlineData(VideoEndAction.Close)]
    public async Task VideoEndPolicyRunsOnceAfterQueueAndDoesNotPauseNextEpisode(VideoEndAction action)
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("video-end");
        var service = DispatchProxy.Create<IVideoPlaybackService, Video>();
        var video = (Video)(object)service;
        var view = new Presentation(video);
        var player = new PlaybackCoordinator(new Audio(), service, new RecordingHistory(), view,
            new Preferences(), new OptionFixture(new() { VideoBehavior = new() { EndAction = action, StartPaused = true } }));
        var first = Entry(temp.Path, "first") with { Kind = MediaLibraryItemKind.Video };
        var last = Entry(temp.Path, "last") with { Kind = MediaLibraryItemKind.Video };
        var done = new TaskCompletionSource<(Guid, VideoEndAction)>(TaskCreationOptions.RunContinuationsAsynchronously);
        player.VideoQueueFinished += (session, end) => done.TrySetResult((session, end));
        await player.PlayPlaylistAsync([first, last], 0, token);
        await player.SetPausedAsync(false, video.State.SessionId, token);
        view.Loading = new(TaskCreationOptions.RunContinuationsAsynchronously);
        video.End(first.FilePath, video.State.SessionId);
        await view.Loading.Task.WaitAsync(TimeSpan.FromSeconds(3), token);
        await player.SetOutputPreferencesAsync(new(), token);
        Assert.False(done.Task.IsCompleted);
        Assert.False(video.State.IsPaused);
        var id = video.State.SessionId;
        video.End(last.FilePath, id);
        Assert.Equal((id, action), await done.Task.WaitAsync(TimeSpan.FromSeconds(3), token));
    }

    private sealed class RecordingHistory : IPlaybackHistory
    {
        public int Started;
        public TimeSpan? StartPosition;
        public TaskCompletionSource? SaveRelease;
        public TaskCompletionSource<TimeSpan?> PositionSaved { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task StartedAsync(PlaybackQueueEntry entry, TimeSpan? position)
        {
            StartPosition = position;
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
        public bool DelayDuration;
        public bool BlockNext;
        public TaskCompletionSource Loading = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task ShowPlaylistAsync(IReadOnlyList<(string Title,string FilePath)> items, int startIndex, PlayerActivationIntent intent, bool defer, CancellationToken token)
        {
            if (video is not null) {
                video.Emit(video.State with { SessionId = Guid.NewGuid(), Status = VideoPlaybackStatus.Loading, Position = 0 });
                Loading.TrySetResult();
                if (BlockNext) { BlockNext = false; await Task.Delay(Timeout.Infinite, token); }
                video.Emit(video.State with { Status = video.StartPaused ? VideoPlaybackStatus.Paused : VideoPlaybackStatus.Playing, IsPaused = video.StartPaused, Duration = DelayDuration ? 0 : 120, IsSeekable = !DelayDuration });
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
    internal sealed class Audio : IAudioPlaybackService, IAudioOutputService {
        public event EventHandler<AudioPlaybackStateChangedEventArgs>? StateChanged;
        public event EventHandler<AudioMediaChangedEventArgs>? MediaChanged { add { } remove { } }
        public event EventHandler<AudioPlaybackEndedEventArgs>? PlaybackEnded;
        public AudioPlaybackState State = AudioPlaybackState.Empty;
        public AudioPlaybackRequest? Request; public bool BlockNext; public bool FailNext;
        public event EventHandler<AudioOutputChangedEventArgs>? OutputChanged { add { } remove { } }
        public event EventHandler? OutputDevicesChanged { add { } remove { } }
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
