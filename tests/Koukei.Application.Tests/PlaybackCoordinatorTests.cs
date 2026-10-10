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
    private sealed class Presentation : IPlaybackPresentation {
        public Task ClearQueueAsync() => Task.CompletedTask; public Task CloseCurrentAsync() => Task.CompletedTask;
        public Task RequestCurrentForegroundActivationAsync() => Task.CompletedTask;
        public Task ShowPlaylistAsync(IReadOnlyList<(string Title,string FilePath)> items, int startIndex, PlayerActivationIntent intent, bool defer, CancellationToken token) => Task.CompletedTask;
    }
    public class Video : DispatchProxy {
        public VideoPlaybackState State = VideoPlaybackState.Empty;
        public int SeekCalls;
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
            EmitState(State with { Status = AudioPlaybackStatus.Playing });
        }
        public void EmitState(AudioPlaybackState state) { State = state; StateChanged?.Invoke(this, new(state)); }
        public void End(AudioPlaybackRequest request) => PlaybackEnded?.Invoke(this, new(request));
        public Task<AudioPlaybackState> GetPlaybackStateAsync(CancellationToken cancellationToken = default) => Task.FromResult(State);
        public Task StopAsync(CancellationToken cancellationToken = default) { EmitState(State with { Status = AudioPlaybackStatus.Stopped }); return Task.CompletedTask; }
        public Task CloseAsync(CancellationToken cancellationToken = default) { EmitState(AudioPlaybackState.Empty); return Task.CompletedTask; }
        public Task SetPausedAsync(bool value, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SeekAbsoluteAsync(double value, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SetVolumeAsync(double value, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SetMutedAsync(bool value, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SetSpeedAsync(double value, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
