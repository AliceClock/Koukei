using System.Reflection;
using Koukei.Application.Playback;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.Audio;
using Koukei.Video;
using Microsoft.Extensions.DependencyInjection;
namespace Koukei.Application.Tests;
public sealed class PlaybackCoordinatorTests
{
    [Fact]
    public async Task ClosingVideoCancelsLoadingBeforeWaitingForPresentation()
    {
        using var temp = new TempDirectory("video-close-loading");
        await using var services = MediaPreviewLibraryTests.CreateServices(temp.Path);
        var video = DispatchProxy.Create<IVideoPlaybackService, Video>(); var backend = (Video)(object)video;
        var presentation = new Presentation(backend) { BlockNext = true };
        var player = new PlaybackCoordinator(new Audio(), video, services.GetRequiredService<IServiceScopeFactory>(), presentation, new Preferences());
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
        await using var services = MediaPreviewLibraryTests.CreateServices(temp.Path);
        var audio = new Audio();
        var player = new PlaybackCoordinator(audio, DispatchProxy.Create<IVideoPlaybackService, Video>(), services.GetRequiredService<IServiceScopeFactory>(), new Presentation(), new Preferences());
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

    [Fact]
    public async Task VideoSynchronizationSurvivesReplayButResetsForAnotherPartAndRejectsOldControls()
    {
        using var temp = new TempDirectory("video-sync-identity");
        using var services = new ServiceCollection()
            .AddSingleton(DispatchProxy.Create<IMediaLibraryBus, RecordingBus>())
            .AddSingleton(DispatchProxy.Create<IMediaFileBus, RecordingBus>()).BuildServiceProvider();
        var video = DispatchProxy.Create<IVideoPlaybackService, Video>(); var backend = (Video)(object)video;
        var player = new PlaybackCoordinator(new Audio(), video, services.GetRequiredService<IServiceScopeFactory>(), new Presentation(backend), new Preferences());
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
        await using var services = MediaPreviewLibraryTests.CreateServices(temp.Path);
        var video = DispatchProxy.Create<IVideoPlaybackService, Video>(); var backend = (Video)(object)video;
        var player = new PlaybackCoordinator(new Audio(), video, services.GetRequiredService<IServiceScopeFactory>(), new Presentation(backend), new Preferences());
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
        await using var services = MediaPreviewLibraryTests.CreateServices(temp.Path);
        var audio = new Audio { BlockNext = true };
        var player = new PlaybackCoordinator(audio, DispatchProxy.Create<IVideoPlaybackService, Video>(), services.GetRequiredService<IServiceScopeFactory>(), new Presentation(), new Preferences());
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
        var library = DispatchProxy.Create<IMediaLibraryBus, RecordingBus>();
        var recorder = (RecordingBus)(object)library;
        using var services = new ServiceCollection().AddSingleton(library)
            .AddSingleton(DispatchProxy.Create<IMediaFileBus, RecordingBus>()).BuildServiceProvider();
        var audio = new Audio();
        var player = new PlaybackCoordinator(audio, DispatchProxy.Create<IVideoPlaybackService, Video>(), services.GetRequiredService<IServiceScopeFactory>(), new Presentation(), new Preferences());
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
        await using var services = MediaPreviewLibraryTests.CreateServices(temp.Path);
        var audio = new Audio();
        var player = new PlaybackCoordinator(audio, DispatchProxy.Create<IVideoPlaybackService, Video>(), services.GetRequiredService<IServiceScopeFactory>(), new Presentation(), new Preferences());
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
        await using var services = MediaPreviewLibraryTests.CreateServices(temp.Path);
        var audio = new Audio();
        var player = new PlaybackCoordinator(audio, DispatchProxy.Create<IVideoPlaybackService, Video>(), services.GetRequiredService<IServiceScopeFactory>(), new Presentation(), new Preferences());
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
        await using var services = MediaPreviewLibraryTests.CreateServices(temp.Path);
        var audio = new Audio();
        var player = new PlaybackCoordinator(audio, DispatchProxy.Create<IVideoPlaybackService, Video>(), services.GetRequiredService<IServiceScopeFactory>(), new Presentation(), new Preferences());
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
        await using var services = MediaPreviewLibraryTests.CreateServices(temp.Path);
        var player = new PlaybackCoordinator(new Audio(), DispatchProxy.Create<IVideoPlaybackService, Video>(), services.GetRequiredService<IServiceScopeFactory>(), new Presentation(), new Preferences());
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
        await using var services = MediaPreviewLibraryTests.CreateServices(temp.Path);
        var audio = new Audio { BlockNext = true };
        var player = new PlaybackCoordinator(audio, DispatchProxy.Create<IVideoPlaybackService, Video>(), services.GetRequiredService<IServiceScopeFactory>(), new Presentation(), new Preferences());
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
        await using var services = MediaPreviewLibraryTests.CreateServices(temp.Path);
        var audio = new Audio();
        var player = new PlaybackCoordinator(audio, DispatchProxy.Create<IVideoPlaybackService, Video>(), services.GetRequiredService<IServiceScopeFactory>(), new Presentation(), new Preferences());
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
        var library = DispatchProxy.Create<IMediaLibraryBus, RecordingBus>();
        var recorder = (RecordingBus)(object)library;
        using var services = new ServiceCollection().AddSingleton(library)
            .AddSingleton(DispatchProxy.Create<IMediaFileBus, RecordingBus>()).BuildServiceProvider();
        var audio = new Audio { FailNext = true };
        var player = new PlaybackCoordinator(audio, DispatchProxy.Create<IVideoPlaybackService, Video>(), services.GetRequiredService<IServiceScopeFactory>(), new Presentation(), new Preferences());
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
        var library = DispatchProxy.Create<IMediaLibraryBus, RecordingBus>(); var recorder = (RecordingBus)(object)library;
        using var services = new ServiceCollection().AddSingleton(library)
            .AddSingleton(DispatchProxy.Create<IMediaFileBus, RecordingBus>()).BuildServiceProvider();
        var video = DispatchProxy.Create<IVideoPlaybackService, Video>(); var backend = (Video)(object)video;
        backend.State = backend.State with { SessionId = Guid.NewGuid(), IsSeekable = initiallySeekable };
        var player = new PlaybackCoordinator(new Audio(), video, services.GetRequiredService<IServiceScopeFactory>(), new Presentation(), new Preferences());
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

    public class RecordingBus : DispatchProxy
    {
        public int Started;
        public TaskCompletionSource? SaveRelease;
        public TaskCompletionSource<TimeSpan?> PositionSaved { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name is "RecordPlayedAsync" or "RecordPartPlayedAsync") Interlocked.Increment(ref Started);
            if (method.Name == "SetPartPlaybackPositionAsync")
            {
                PositionSaved.TrySetResult((TimeSpan?)args![2]);
                return SaveRelease?.Task ?? Task.CompletedTask;
            }
            if (method.ReturnType == typeof(Task)) return Task.CompletedTask;
            if (method.ReturnType.IsGenericType && method.ReturnType.GetGenericTypeDefinition() == typeof(Task<>))
            {
                var type = method.ReturnType.GetGenericArguments()[0];
                object? value = type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IReadOnlyList<>)
                    ? Array.CreateInstance(type.GetGenericArguments()[0], 0) : type.IsValueType ? Activator.CreateInstance(type) : null;
                return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(type).Invoke(null, [value]);
            }
            return null;
        }
    }

    private static PlaybackQueueEntry Entry(string root, string name) {
        var path = Path.Combine(root, name + ".wav"); File.WriteAllBytes(path, [0]);
        return new(null, name, path, MediaLibraryItemKind.Audio);
    }
    private sealed class Preferences : IPlaybackPreferences { public (bool, AudioRepeatMode) Load() => (false, AudioRepeatMode.Off); public void Save(bool shuffle, AudioRepeatMode repeat) { } }
    private sealed class Presentation(Video? video = null) : IPlaybackPresentation {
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
        public VideoPlaybackState State = VideoPlaybackState.Empty;
        public int SeekCalls;
        public bool StartPaused;
        public TaskCompletionSource SeekApplied { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private EventHandler<VideoPlaybackStateChangedEventArgs>? _changed;
        private EventHandler<VideoPlaybackClosedEventArgs>? _closed;
        public void Emit(VideoPlaybackState state) { State = state; _changed?.Invoke(this, new(state)); }
        public void Close(VideoPlaybackState state) => _closed?.Invoke(this, new(state));
        protected override object? Invoke(MethodInfo? method, object?[]? args) {
            if (method!.Name == "add_PlaybackStateChanged") _changed += (EventHandler<VideoPlaybackStateChangedEventArgs>)args![0]!;
            if (method.Name == "add_PlaybackClosed") _closed += (EventHandler<VideoPlaybackClosedEventArgs>)args![0]!;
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
            if (method.ReturnType == typeof(Task<IReadOnlyList<VideoTrackInfo>>)) return Task.FromResult<IReadOnlyList<VideoTrackInfo>>([]);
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
        public Task SetSpeedAsync(double value, CancellationToken cancellationToken = default) { EmitState(State with { Speed = value }); return Task.CompletedTask; }
    }
}
