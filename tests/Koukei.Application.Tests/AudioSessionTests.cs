using Koukei.Audio;
using Koukei.Mpv;
using LibMpv.Managed.Interop;

namespace Koukei.Application.Tests;

public sealed class AudioSessionTests
{
    [Theory]
    [InlineData("tagged.mp3", 16529, 576)]
    [InlineData("tagged.m4a", 16000, 1024)]
    public void EncodedTimelinesRespectDeclaredDelayAndDuration(string file, int frames, int priming)
    {
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", file);
        var audio = MpvSourceBitDepth.ReadFrames(path, token);
        Assert.NotNull(audio);
        Assert.Equal(frames, audio.Value.Count);
        Assert.Equal(priming, audio.Value.Priming);
        Assert.Equal(16000, audio.Value.Rate);
        var second = new PreparedAudio(Guid.NewGuid(), path);
        var timeline = AudioTimeline.Create(new(path) { Following = [second] }, token);
        Assert.NotNull(timeline);
        Assert.Equal(frames / 16000d, timeline.Duration);
        Assert.Equal(second, timeline.Next);
        timeline.Advance();
        Assert.Equal(frames / 16000d, timeline.Start);
        var command = AudioTimeline.LoadCommand(path, timeline, "append");
        Assert.Equal(file.EndsWith(".m4a", StringComparison.Ordinal), command.Contains("demuxer-lavf-o=ignore_editlist=1"));
        Assert.Equal(["loadfile", path, "replace"], AudioTimeline.LoadCommand(path, null, "replace"));
    }

    [Theory]
    [InlineData("tagged-16.flac", "flac", 16)]
    [InlineData("tagged-alac-24.m4a", "alac", 24)]
    [InlineData("pcm-24.aiff", "aiff", 24)]
    [InlineData("tagged-24.wv", "wv", 24)]
    [InlineData("padded-32.wv", "wv", 32)]
    public void LosslessHeadersDescribeOriginalPcm(string file, string format, int bits)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", file);
        var source = MpvSourceBitDepth.ReadFrames(path, TestContext.Current.CancellationToken);
        Assert.NotNull(source);
        Assert.Equal(new MpvSourceBitDepth.AudioFrames(format, 16000, 1, bits, 16000), source.Value);
    }

    [Theory]
    [InlineData("tagged-alac-24.m4a", "mdhd", 16)]
    [InlineData("tagged-alac-24.m4a", "stts", 16)]
    [InlineData("tagged-alac-24.m4a", "elst", 8)]
    [InlineData("tagged-24.wv", "wvpk", 12)]
    [InlineData("pcm-24.aiff", "COMM", 10)]
    [InlineData("pcm-24.aiff", "SSND", 4)]
    [InlineData("tagged.mp3", "Info", 8)]
    [InlineData("tagged.m4a", "elst", 8)]
    public void InvalidTimingMetadataDoesNotClaimGaplessSupport(string file, string tag, int offset)
    {
        var source = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", file));
        var index = source.AsSpan().IndexOf(System.Text.Encoding.ASCII.GetBytes(tag));
        Assert.True(index >= 0);
        source.AsSpan(index + offset, 4).Clear();
        using var temp = new TempDirectory("invalid-header");
        var path = Path.Combine(temp.Path, file);
        File.WriteAllBytes(path, source);
        Assert.Null(MpvSourceBitDepth.ReadFrames(path, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void TimelineUsesExactFlacFramesAndStopsAtFormatOrSourceChanges()
    {
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "tagged-16.flac");
        var second = new PreparedAudio(Guid.NewGuid(), path);
        var third = new PreparedAudio(Guid.NewGuid(), path);
        var different = new PreparedAudio(Guid.NewGuid(), Path.Combine(AppContext.BaseDirectory, "Fixtures", "tagged-24.flac"));
        var timeline = AudioTimeline.Create(new(path) { Following = [second, third, different, second] }, token);
        Assert.NotNull(timeline);
        Assert.Equal(1, timeline.Duration);
        Assert.Equal(second, timeline.Next);
        timeline.Advance();
        Assert.Equal(1, timeline.Start);
        Assert.Equal(third, timeline.Next);
        timeline.Advance();
        Assert.Equal(3, timeline.End);
        Assert.Null(timeline.Next);
        Assert.Null(AudioTimeline.Create(new(path) { Following = [different] }, token));
        Assert.Null(AudioTimeline.Create(new(path) { Following = [second with { Path = path + ".missing" }] }, token));
    }

    [Theory]
    [InlineData("tagged-16.flac", AudioTimeline.MaxTracks)]
    [InlineData("tagged.mp3", 64)]
    public void BoundedLookaheadPreservesRepeatedEntryOrder(string file, int limit)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", file);
        var queue = Enumerable.Range(0, limit).Select(_ => new PreparedAudio(Guid.NewGuid(), path)).ToArray();
        var timeline = AudioTimeline.Create(new(path) { Following = queue }, TestContext.Current.CancellationToken);
        Assert.NotNull(timeline);
        Assert.Equal(limit - 1, timeline.Remaining);
        foreach (var expected in queue[..^1])
        {
            Assert.Equal(expected, timeline.Next);
            timeline.Advance();
        }
        Assert.Null(timeline.Next);
        Assert.Equal(0, timeline.Remaining);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BufferedBatchCompletesEachLogicalEntryOnce(bool progressBeforeEof)
    {
        var token = TestContext.Current.CancellationToken;
        var folder = Path.Combine(AppContext.BaseDirectory, "Fixtures");
        var path = Path.Combine(folder, "tagged-16.flac");
        var last = new PreparedAudio(Guid.NewGuid(), path);
        var next = new PreparedAudio(Guid.NewGuid(), Path.Combine(folder, "tagged-alac-24.m4a"));
        var final = new PreparedAudio(Guid.NewGuid(), Path.Combine(folder, "tagged-24.wv"));
        var factory = new Factory();
        await using var player = new MpvAudioPlaybackService(new Metadata(), new Devices(), nativeFactory: factory);
        var ended = new List<Guid>();
        player.PlaybackEnded += (_, e) => ended.Add(e.Request.SessionId);
        await player.PlayAsync(new(path) { Following = [last, next, final] }, token);
        var native = Assert.Single(factory.Sessions);
        Assert.DoesNotContain("apad", Assert.Single(factory.Options)["af"]);
        await player.PrepareNextAsync(native.SessionId, last, token);
        await player.PrepareNextAsync(native.SessionId, last, token);
        var append = Assert.Single(native.Commands, c => c is ["loadfile", _, "append", ..]);
        Assert.Contains(next.Path, append[1]);
        if (progressBeforeEof)
        {
            native.Position = "1.001";
            native.Emit(new(native.SessionId, MpvEventId.PropertyChange, "time-pos"));
        }
        native.Emit(new(native.SessionId, MpvEventId.EndFile, EndReason: MpvEndFileReason.Eof));
        native.Emit(new(native.SessionId, MpvEventId.FileLoaded));
        Assert.Equal(native.SessionId, Assert.Single(ended));
        Assert.True(await player.TryContinueAsync(last.EntryId, new(path) { Following = [next, final] }, token));
        Assert.Equal(2, ended.Count);
        Assert.Distinct(ended);
        Assert.True(await player.TryContinueAsync(next.EntryId, new(next.Path) { Following = [final] }, token));
        Assert.Equal(1, (await player.GetPlaybackStateAsync(token)).Duration);
        Assert.Contains("format=format=s32,lavfi=[apad=", native.Commands.Last()[2]);
        Assert.Single(factory.Sessions);
    }

    [Fact]
    public async Task RemovingOnlyTheFutureBatchAlsoClearsNativePlaylist()
    {
        var token = TestContext.Current.CancellationToken;
        var folder = Path.Combine(AppContext.BaseDirectory, "Fixtures");
        var path = Path.Combine(folder, "tagged-16.flac");
        var second = new PreparedAudio(Guid.NewGuid(), path);
        var third = new PreparedAudio(Guid.NewGuid(), path);
        var removed = new PreparedAudio(Guid.NewGuid(), Path.Combine(folder, "tagged-24.flac"));
        var factory = new Factory();
        await using var player = new MpvAudioPlaybackService(new Metadata(), new Devices(), nativeFactory: factory);
        await player.PlayAsync(new(path) { Following = [second, third, removed] }, token);
        var native = Assert.Single(factory.Sessions);
        await player.PrepareNextAsync(native.SessionId, second, token);
        Assert.Equal("append", native.Commands.Last()[2]);
        native.Position = "1.010";
        native.Emit(new(native.SessionId, MpvEventId.PropertyChange, "time-pos"));
        Assert.True(await player.TryContinueAsync(second.EntryId, new(path) { Following = [third] }, token));
        await player.PrepareNextAsync(player.Output.SessionId, third, token);
        Assert.Equal(["playlist-clear"], native.Commands.Last());
    }

    [Fact]
    public async Task StopAfterCurrentRemovesEarlyPreloadAndRestoresDrain()
    {
        var token = TestContext.Current.CancellationToken;
        var folder = Path.Combine(AppContext.BaseDirectory, "Fixtures");
        var path = Path.Combine(folder, "tagged-16.flac");
        var second = new PreparedAudio(Guid.NewGuid(), path);
        var after = new PreparedAudio(Guid.NewGuid(), Path.Combine(folder, "tagged-24.flac"));
        var factory = new Factory();
        await using var player = new MpvAudioPlaybackService(new Metadata(), new Devices(), nativeFactory: factory);
        await player.PlayAsync(new(path) { Following = [second, after] }, token);
        var native = Assert.Single(factory.Sessions);
        await player.PrepareNextAsync(native.SessionId, second, token);
        Assert.Equal("append", native.Commands.Last()[2]);
        await player.PrepareNextAsync(native.SessionId, null, token);
        Assert.Equal(["playlist-clear"], native.Commands[^2]);
        Assert.Contains("atrim=end=1.000000000,apad=", native.Commands.Last()[2]);
        native.Emit(new(native.SessionId, MpvEventId.EndFile, EndReason: MpvEndFileReason.Eof));
        Assert.False(await player.TryContinueAsync(second.EntryId, new(path), token));
    }

    [Fact]
    public async Task TimelineTracksRepeatedPathsAndRetriesFromLocalPosition()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("timeline");
        var path = Path.Combine(temp.Path, "分段 ;%,=.wav");
        NativePlaybackTests.WriteWave(path, 44100, 2, 2);
        var second = new PreparedAudio(Guid.NewGuid(), path);
        var third = new PreparedAudio(Guid.NewGuid(), path);
        var factory = new Factory();
        await using var player = new MpvAudioPlaybackService(new Metadata(), new Devices(), nativeFactory: factory);
        var completed = new List<Guid>();
        player.PlaybackEnded += (_, e) => completed.Add(e.Request.SessionId);
        await player.PlayAsync(new(path) { Following = [second, third] }, token);
        var native = Assert.Single(factory.Sessions);
        var url = native.Commands.Single(c => c[0] == "loadfile")[1];
        Assert.Contains($"%{System.Text.Encoding.UTF8.GetByteCount(path)}%{path},0,", url);
        native.Position = "2.013";
        native.Emit(new(native.SessionId, MpvEventId.PropertyChange, "time-pos"));
        Assert.Equal(native.SessionId, Assert.Single(completed));
        Assert.False(await player.TryContinueAsync(third.EntryId, new(path), token));
        Assert.True(await player.TryContinueAsync(second.EntryId, new(path) { Following = [third] }, token));
        native.Emit(new(native.SessionId, MpvEventId.PropertyChange, "time-pos"));
        var state = await player.GetPlaybackStateAsync(token);
        Assert.Equal(.013, state.Position, 6);
        await player.PrepareNextAsync(state.SessionId, null, token);
        await player.ApplyEffectsAsync(new(Bass: 3), token);
        Assert.Contains("atrim=end=4.000000000,apad=", native.Commands.Last()[2]);
        await player.SeekAbsoluteAsync(.75, token);
        Assert.Equal("2.75", native.Commands.Last()[1]);
        await player.RetryOutputAsync(cancellationToken: token);
        var after = factory.Sessions.Last();
        Assert.Equal(path, after.Commands.Single(c => c[0] == "loadfile")[1]);
        Assert.Equal("0.75", after.Commands.Single(c => c[0] == "seek")[1]);
        Assert.Single(completed);
    }

    [Fact]
    public async Task ReturningFromVideoRetainsAudioControlsBeforeFirstSample()
    {
        using var temp = new TempDirectory("audio-restore");
        var path = Path.Combine(temp.Path, "a.wav");
        File.WriteAllBytes(path, [0]);
        var factory = new Factory();
        await using var player = new MpvAudioPlaybackService(new Metadata(), new Devices(), nativeFactory: factory);
        await player.PlayAsync(new(path));
        await player.SetVolumeAsync(24);
        await player.SetMutedAsync(true);
        await player.SetSpeedAsync(1.25);
        await player.CloseAsync();
        await player.PlayAsync(new(path));
        Assert.Equal("24", factory.Options[1]["volume"]);
        Assert.Equal("yes", factory.Options[1]["mute"]);
        Assert.Equal("1.25", factory.Options[1]["speed"]);
    }

    [Fact]
    public async Task MissingMediaDoesNotReportADeviceFailureOrReplayWhenOutputChanges()
    {
        using var temp = new TempDirectory("audio-missing-source");
        var path = Path.Combine(temp.Path, "missing.wav");
        var factory = new Factory();
        await using var player = new MpvAudioPlaybackService(new Metadata(), new Devices(), nativeFactory: factory);
        var token = TestContext.Current.CancellationToken;

        await Assert.ThrowsAsync<FileNotFoundException>(() => player.PlayAsync(new(path), token));
        Assert.Equal(AudioPlaybackStatus.Failed, (await player.GetPlaybackStateAsync(token)).Status);
        Assert.Equal(AudioOutputStatus.Idle, player.Output.Status);
        Assert.Null(player.Output.Failure);

        File.WriteAllBytes(path, [0]);
        await player.SetOutputPreferencesAsync(new(Mode: AudioOutputMode.Exclusive), token);
        Assert.Empty(factory.Sessions);
        await player.PlayAsync(new(path), token);
        Assert.Single(factory.Sessions);
    }

    [Fact]
    public async Task EofCannotBeResumedWithoutLoadingAgain()
    {
        using var temp = new TempDirectory("audio-ended-control");
        var path = Path.Combine(temp.Path, "a.wav"); File.WriteAllBytes(path, [0]);
        var factory = new Factory();
        await using var player = new MpvAudioPlaybackService(new Metadata(), new Devices(), nativeFactory: factory);
        await player.PlayAsync(new(path));
        var session = factory.Sessions.Single();
        session.Emit(new(session.SessionId, MpvEventId.EndFile, EndReason: MpvEndFileReason.Eof));
        await Assert.ThrowsAsync<InvalidOperationException>(() => player.SetPausedAsync(false));
        await Assert.ThrowsAsync<InvalidOperationException>(() => player.SeekAbsoluteAsync(20));
        Assert.Equal(AudioPlaybackStatus.Stopped, (await player.GetPlaybackStateAsync()).Status);
        await player.PlayAsync(new(path));
        Assert.Equal(2, factory.Sessions.Count);
        Assert.Equal(AudioPlaybackStatus.Playing, (await player.GetPlaybackStateAsync()).Status);
    }

    [Fact]
    public async Task RetryUsesLatestControlsChangedWhileOutputIsUnavailable()
    {
        using var temp = new TempDirectory("audio-retry-controls");
        var path = Path.Combine(temp.Path, "a.wav"); File.WriteAllBytes(path, [0]);
        var factory = new Factory(); var devices = new Devices { Available = false };
        await using var player = new MpvAudioPlaybackService(new Metadata(), devices, nativeFactory: factory);
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => player.PlayAsync(new(path)));
        await player.SetVolumeAsync(20); await player.SetMutedAsync(true); await player.SetSpeedAsync(1.5);
        devices.Available = true;
        await player.RetryOutputAsync();
        Assert.Equal("20", factory.Options.Single()["volume"]);
        Assert.Equal("yes", factory.Options.Single()["mute"]);
        Assert.Equal("1.5", factory.Options.Single()["speed"]);
    }

    [Fact]
    public async Task DeviceCatalogChangesArePublishedWithoutAnActiveSession()
    {
        var devices = new Devices();
        await using var player = new MpvAudioPlaybackService(new Metadata(), devices, nativeFactory: new Factory());
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        player.OutputDevicesChanged += (_, _) => changed.TrySetResult();
        devices.Notify();
        await changed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(AudioPlaybackStatus.None, (await player.GetPlaybackStateAsync()).Status);
    }
    [Fact]
    public async Task ExclusiveMismatchStopsWithoutFallbackAndTemporarySharedRetryPreservesPreferences()
    {
        using var temp = new TempDirectory("audio-output");
        var path = Path.Combine(temp.Path, "a.wav"); File.WriteAllBytes(path, [0]);
        var factory = new Factory { OutputRate = 48000 };
        var devices = new Devices();
        await using var player = new MpvAudioPlaybackService(new Metadata(), devices, new("auto", AudioOutputMode.Exclusive), factory);
        var ended = 0; player.PlaybackEnded += (_, _) => ended++;
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => player.PlayAsync(new(path)));
        Assert.Equal(AudioOutputFailureCode.SampleRateMismatch, player.Output.Failure?.Code);
        Assert.Equal(AudioPlaybackStatus.Failed, (await player.GetPlaybackStateAsync()).Status);
        Assert.Equal(0, ended);
        Assert.True(factory.Sessions[0].Disposed);
        await player.RetryOutputAsync(new(UseSharedMode: true));
        Assert.Equal(AudioOutputMode.Shared, player.Output.EffectiveMode);
        Assert.Equal(AudioOutputMode.Exclusive, player.OutputPreferences.Mode);
        Assert.Equal(0, ended);
        var rebuilt = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        player.StateChanged += (_, e) => { if (factory.Sessions.Count == 3 && e.State.Status == AudioPlaybackStatus.Playing) rebuilt.TrySetResult(); };
        devices.Current = "wasapi/changed"; devices.Notify();
        await rebuilt.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(AudioOutputMode.Shared, player.Output.EffectiveMode);
        Assert.Null(player.Output.Failure);
        Assert.Equal(AudioOutputMode.Exclusive, player.OutputPreferences.Mode);
    }

    [Fact]
    public async Task RepeatedPathsHaveDistinctSessionsAndLateEventsCannotFinishTheNewSession()
    {
        using var temp = new TempDirectory("audio-identities");
        var path = Path.Combine(temp.Path, "a.wav"); File.WriteAllBytes(path, [0]);
        var factory = new Factory();
        await using var player = new MpvAudioPlaybackService(new Metadata(), new Devices(), nativeFactory: factory);
        var ended = new List<Guid>(); player.PlaybackEnded += (_, e) => ended.Add(e.Request.SessionId);
        await player.PlayAsync(new(path)); var first = factory.Sessions[0];
        await player.PlayAsync(new(path)); var second = factory.Sessions[1];
        Assert.NotEqual(first.SessionId, second.SessionId); Assert.True(first.Disposed);
        first.Emit(new(first.SessionId, MpvEventId.EndFile, EndReason: MpvEndFileReason.Eof));
        Assert.Empty(ended);
        second.Emit(new(second.SessionId, MpvEventId.EndFile, EndReason: MpvEndFileReason.Eof));
        second.Emit(new(second.SessionId, MpvEventId.EndFile, EndReason: MpvEndFileReason.Eof));
        second.Emit(new(second.SessionId, MpvEventId.PropertyChange, "pause", "no"));
        Assert.Equal([second.SessionId], ended);
        Assert.Equal(AudioPlaybackStatus.Stopped, (await player.GetPlaybackStateAsync()).Status);
    }

    [Fact]
    public async Task CloseCancelsLoadingAndWaitsForSessionDisposal()
    {
        using var temp = new TempDirectory("audio-cancel");
        var path = Path.Combine(temp.Path, "a.wav"); File.WriteAllBytes(path, [0]);
        var factory = new Factory { Ready = false, HoldDisposal = true };
        await using var player = new MpvAudioPlaybackService(new Metadata(), new Devices(), nativeFactory: factory);
        var loading = player.PlayAsync(new(path));
        await factory.Created.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var closing = player.CloseAsync();
        var session = factory.Sessions[0];
        await session.DisposalStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try {
            Assert.False(closing.IsCompleted);
            Assert.False(session.Disposed);
        } finally { session.AllowDisposal.TrySetResult(); }
        await closing.WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => loading);
        Assert.True(factory.Sessions[0].Disposed);
        Assert.Equal(AudioPlaybackStatus.None, (await player.GetPlaybackStateAsync()).Status);
    }

    [Fact]
    public async Task FileLoadedKeepsExclusivePlaybackPausedUntilOutputFormatIsReady()
    {
        using var temp = new TempDirectory("audio-readiness");
        var path = Path.Combine(temp.Path, "a.wav"); File.WriteAllBytes(path, [0]);
        var factory = new Factory { FormatReady = false };
        await using var player = new MpvAudioPlaybackService(new Metadata(), new Devices(), new("auto", AudioOutputMode.Exclusive), factory);
        var loading = player.PlayAsync(new(path));
        await factory.Created.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var session = factory.Sessions[0];
        Assert.False(loading.IsCompleted);
        Assert.Equal(AudioOutputStatus.Initializing, player.Output.Status);
        Assert.DoesNotContain(session.Commands, command => command.SequenceEqual(new[] { "set", "pause", "no" }));
        session.FormatReady = true;
        session.Emit(new(session.SessionId, MpvEventId.AudioReconfig));
        await loading.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(AudioOutputStatus.Ready, player.Output.Status);
        Assert.Contains(session.Commands, command => command.SequenceEqual(new[] { "set", "pause", "no" }));
    }

    [Fact]
    public async Task OutputRebuildPreservesPositionControlsAndPausedIntent()
    {
        using var temp = new TempDirectory("audio-rebuild");
        var path = Path.Combine(temp.Path, "a.wav"); File.WriteAllBytes(path, [0]);
        var factory = new Factory();
        await using var player = new MpvAudioPlaybackService(new Metadata(), new Devices(), nativeFactory: factory);
        await player.PlayAsync(new(path));
        await player.SetPausedAsync(true); await player.SeekAbsoluteAsync(40);
        await player.SetVolumeAsync(73); await player.SetMutedAsync(true); await player.SetSpeedAsync(1.5);
        await player.SetOutputPreferencesAsync(new("wasapi/fixed", AudioOutputMode.Exclusive));
        var state = await player.GetPlaybackStateAsync();
        Assert.Equal(AudioPlaybackStatus.Paused, state.Status);
        Assert.Equal(40, state.Position); Assert.Equal(73, state.Volume); Assert.True(state.IsMuted); Assert.Equal(1.5, state.Speed);
        Assert.Equal("yes", factory.Options[1]["pause"]);
        Assert.Equal("wasapi/fixed", factory.Options[1]["audio-device"]);
        Assert.Contains(factory.Sessions[1].Commands, command => command.SequenceEqual(new[] { "seek", "40", "absolute+exact" }));
        Assert.True(factory.Sessions[0].Disposed);
    }

    [Fact]
    public async Task DefaultDeviceChangeRebuildsAndFixedDeviceRemovalStopsWithoutAdvancing()
    {
        using var temp = new TempDirectory("audio-devices");
        var path = Path.Combine(temp.Path, "a.wav"); File.WriteAllBytes(path, [0]);
        var devices = new Devices(); var factory = new Factory();
        Assert.Throws<InvalidOperationException>(() => devices.Resolve("wasapi/missing"));
        await using var player = new MpvAudioPlaybackService(new Metadata(), devices, nativeFactory: factory);
        var ended = 0; player.PlaybackEnded += (_, _) => ended++;
        await player.PlayAsync(new(path)); await player.SeekAbsoluteAsync(24);
        var rebuilt = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        player.OutputChanged += (_, e) => { if (e.Output.Device?.Id == "wasapi/new" && e.Output.Status == AudioOutputStatus.Ready) rebuilt.TrySetResult(); };
        devices.Current = "wasapi/new"; devices.Notify();
        await rebuilt.Task.WaitAsync(TimeSpan.FromSeconds(5));
        // Ready precedes restoring position; serializing a command waits for the rebuild to finish.
        await player.SetVolumeAsync(100);
        Assert.Equal(24, (await player.GetPlaybackStateAsync()).Position);
        Assert.True(factory.Sessions[0].Disposed);
        await player.SetOutputPreferencesAsync(new("wasapi/new"));
        var removed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        player.StateChanged += (_, e) => { if (e.State.Status == AudioPlaybackStatus.Failed) removed.TrySetResult(); };
        await player.SetPausedAsync(true);
        devices.Available = false; devices.Notify();
        await removed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(AudioOutputFailureCode.DeviceUnavailable, player.Output.Failure?.Code);
        Assert.Equal(0, ended); Assert.True(factory.Sessions[^1].Disposed);
        var repeated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        player.StateChanged += (_, e) => { if (e.State.Status == AudioPlaybackStatus.Failed) repeated.TrySetResult(); };
        devices.Notify();
        await repeated.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var restored = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        player.StateChanged += (_, e) => { if (e.State.Status == AudioPlaybackStatus.Paused) restored.TrySetResult(); };
        devices.Available = true; devices.Notify();
        await restored.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(AudioPlaybackStatus.Paused, (await player.GetPlaybackStateAsync()).Status);
        Assert.Equal(0, ended);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SharedFormatLossCanRetryWithoutAdvancingOrChangingPreferences(bool paused)
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("shared-format-loss");
        var path = Path.Combine(temp.Path, "a.wav");
        File.WriteAllBytes(path, [0]);
        var factory = new Factory();
        await using var player = new MpvAudioPlaybackService(new Metadata(), new Devices(), nativeFactory: factory);
        var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = 0;
        player.StateChanged += (_, e) => { if (e.State.Status == AudioPlaybackStatus.Failed) failed.TrySetResult(); };
        player.PlaybackEnded += (_, _) => ended++;
        await player.PlayAsync(new(path, StartPaused: paused), token);
        await player.SetVolumeAsync(24, token);
        await player.SetMutedAsync(true, token);
        var preferences = player.OutputPreferences;
        var first = factory.Sessions.Single();
        first.FormatReady = false;
        first.Emit(new(first.SessionId, MpvEventId.AudioReconfig));
        await failed.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
        Assert.Equal(AudioOutputFailureCode.FormatUnavailable, player.Output.Failure?.Code);
        Assert.True(first.Disposed);
        await player.RetryOutputAsync(cancellationToken: token);
        var recovered = await player.GetPlaybackStateAsync(token);
        Assert.NotEqual(first.SessionId, recovered.SessionId);
        Assert.Equal(paused ? AudioPlaybackStatus.Paused : AudioPlaybackStatus.Playing, recovered.Status);
        Assert.Equal(24, recovered.Volume);
        Assert.True(recovered.IsMuted);
        Assert.Equal("yes", factory.Options[1]["mute"]);
        Assert.Equal(AudioOutputStatus.Ready, player.Output.Status);
        Assert.Null(player.Output.Failure);
        Assert.Equal(preferences, player.OutputPreferences);
        Assert.Equal(0, ended);
    }

    [Fact]
    public async Task RuntimeFormatChangeStopsExclusiveAndConversionRetryIsTemporary()
    {
        using var temp = new TempDirectory("audio-format-change");
        var path = Path.Combine(temp.Path, "a.wav"); File.WriteAllBytes(path, [0]);
        var factory = new Factory(); var devices = new Devices();
        await using var player = new MpvAudioPlaybackService(new Metadata(), devices, new("auto", AudioOutputMode.Exclusive), factory);
        var failure = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        player.StateChanged += (_, e) => { if (e.State.Status == AudioPlaybackStatus.Failed) failure.TrySetResult(); };
        await player.PlayAsync(new(path));
        factory.Sessions[0].OutputRate = 48000;
        factory.Sessions[0].Emit(new(factory.Sessions[0].SessionId, MpvEventId.AudioReconfig));
        await failure.Task.WaitAsync(TimeSpan.FromSeconds(5));
        factory.OutputRate = 48000;
        await player.RetryOutputAsync(new(AllowSampleRateConversion: true));
        Assert.Equal(AudioOutputStatus.Ready, player.Output.Status);
        Assert.True(player.Output.HasSoftwareProcessing);
        Assert.Equal(AudioOutputMode.Exclusive, player.OutputPreferences.Mode);
        Assert.True(factory.Sessions[0].Disposed);
        var rebuilt = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        player.StateChanged += (_, e) => { if (factory.Sessions.Count == 3 && e.State.Status == AudioPlaybackStatus.Playing) rebuilt.TrySetResult(); };
        devices.Current = "wasapi/changed"; devices.Notify();
        await rebuilt.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(AudioOutputStatus.Ready, player.Output.Status);
        Assert.Equal(AudioOutputMode.Exclusive, player.Output.EffectiveMode);
        Assert.True(player.Output.HasSoftwareProcessing);
    }

    [Theory]
    [InlineData(MpvEndFileReason.Eof)]
    [InlineData(MpvEndFileReason.Error)]
    public async Task EndingBeforeUnpauseReplyCannotBecomePlaying(MpvEndFileReason reason)
    {
        using var temp = new TempDirectory("audio-start-end");
        var path = Path.Combine(temp.Path, "a.wav"); File.WriteAllBytes(path, [0]);
        var factory = new Factory { EndDuringStart = reason };
        await using var player = new MpvAudioPlaybackService(new Metadata(), new Devices(), nativeFactory: factory);
        var ended = new List<Guid>(); player.PlaybackEnded += (_, e) => ended.Add(e.Request.SessionId);
        if (reason == MpvEndFileReason.Error)
        {
            await Assert.ThrowsAnyAsync<InvalidOperationException>(() => player.PlayAsync(new(path)));
            Assert.Equal(AudioPlaybackStatus.Failed, (await player.GetPlaybackStateAsync()).Status);
            Assert.Empty(ended); Assert.True(factory.Sessions[0].Disposed);
        }
        else
        {
            await player.PlayAsync(new(path));
            Assert.Equal(AudioPlaybackStatus.Stopped, (await player.GetPlaybackStateAsync()).Status);
            factory.Sessions[0].Emit(new(factory.Sessions[0].SessionId, MpvEventId.EndFile, EndReason: reason));
            Assert.Equal([factory.Sessions[0].SessionId], ended);
        }
    }

    [Fact]
    public async Task UnchangedEndpointNotificationDoesNotCancelOrReplayLoading()
    {
        using var temp = new TempDirectory("audio-unrelated-device");
        var path = Path.Combine(temp.Path, "a.wav"); File.WriteAllBytes(path, [0]);
        var factory = new Factory { FormatReady = false }; var devices = new Devices();
        await using var player = new MpvAudioPlaybackService(new Metadata(), devices, nativeFactory: factory);
        var failed = 0; player.StateChanged += (_, e) => { if (e.State.Status == AudioPlaybackStatus.Failed) Interlocked.Increment(ref failed); };
        var loading = player.PlayAsync(new(path));
        await factory.Created.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var session = factory.Sessions[0];
        await session.LoadRequested.Task.WaitAsync(TimeSpan.FromSeconds(5));
        devices.Notify();
        session.FormatReady = true; session.Emit(new(session.SessionId, MpvEventId.AudioReconfig));
        await loading.WaitAsync(TimeSpan.FromSeconds(5));
        await player.SetVolumeAsync(50);
        Assert.Single(factory.Sessions); Assert.Equal(0, failed);
        Assert.Equal(AudioPlaybackStatus.Playing, (await player.GetPlaybackStateAsync()).Status);
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public async Task DecoderAndOutputRateNotificationsFormOneValidatedFormat(bool sourceFirst)
    {
        using var temp = new TempDirectory("audio-format-batch");
        var path = Path.Combine(temp.Path, "a.wav"); File.WriteAllBytes(path, [0]);
        var factory = new Factory();
        await using var player = new MpvAudioPlaybackService(new Metadata(), new Devices(), new("auto", AudioOutputMode.Exclusive), factory);
        await player.PlayAsync(new(path));
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var failures = 0;
        player.OutputChanged += (_, e) => {
            if (e.Output.Status == AudioOutputStatus.Failed) Interlocked.Increment(ref failures);
            if (e.Output.Source?.SampleRate == 48000 && e.Output.ApiOutput?.SampleRate == 48000) ready.TrySetResult();
        };
        var session = factory.Sessions[0];
        if (sourceFirst) session.SourceRate = 48000; else session.OutputRate = 48000;
        session.Emit(new(session.SessionId, MpvEventId.PropertyChange, sourceFirst ? "audio-params/samplerate" : "audio-out-params/samplerate", "48000"));
        session.SourceRate = session.OutputRate = 48000;
        session.Emit(new(session.SessionId, MpvEventId.PropertyChange, sourceFirst ? "audio-out-params/samplerate" : "audio-params/samplerate", "48000"));
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, failures); Assert.False(session.Disposed);
        Assert.Equal(AudioPlaybackStatus.Playing, (await player.GetPlaybackStateAsync()).Status);
    }

    private sealed class Metadata : IAudioMetadataService
    {
        public Task<AudioFileMetadata> GetMetadataAsync(string path, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AudioFileMetadata(path, "Fixture", null, null, null, "wav", "pcm_s16le", 2, 44100, 16, null, null));
    }
    private sealed class Devices : IAudioOutputDeviceCatalog
    {
        public event EventHandler? Changed;
        public string Current = "wasapi/fixed";
        public bool Available = true;
        public void Notify() => Changed?.Invoke(this, EventArgs.Empty);
        public IReadOnlyList<AudioOutputDevice> GetDevices() => Available ? [new(Current, "Fixture", true)] : [];
        public AudioOutputDevice Resolve(string deviceId) => Available && (deviceId == "auto" || deviceId == Current)
            ? new(Current, "Fixture", true) : throw new InvalidOperationException("Endpoint unavailable.");
        public void Dispose() { Changed = null; }
    }
    private sealed class Factory : IAudioNativeSessionFactory
    {
        public int OutputRate = 44100;
        public bool Ready = true;
        public bool FormatReady = true;
        public bool HoldDisposal;
        public MpvEndFileReason? EndDuringStart;
        public List<Session> Sessions { get; } = [];
        public List<IReadOnlyDictionary<string, string>> Options { get; } = [];
        public TaskCompletionSource Created { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public IMpvPlaybackSession Create(Guid id, IReadOnlyDictionary<string, string> options, IEnumerable<string> properties)
        {
            var session = new Session(id, OutputRate, Ready) { FormatReady = FormatReady, HoldDisposal = HoldDisposal, EndDuringStart = EndDuringStart }; Sessions.Add(session); Options.Add(options); Created.TrySetResult(); return session;
        }
    }
    private sealed class Session(Guid id, int outputRate, bool ready) : IMpvPlaybackSession
    {
        public Guid SessionId => id;
        public bool Disposed;
        public bool FormatReady = true;
        public bool HoldDisposal;
        public TaskCompletionSource DisposalStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource AllowDisposal { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string? Position;
        public int SourceRate = 44100;
        public int OutputRate = outputRate;
        public MpvEndFileReason? EndDuringStart;
        public TaskCompletionSource LoadRequested { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<string[]> Commands { get; } = [];
        public event EventHandler<MpvPlaybackEvent>? EventReceived;
        public string? Read(string property) => !FormatReady && (property.StartsWith("audio-") || property == "current-ao") ? null : property switch {
            "audio-params/samplerate" => SourceRate.ToString(), "audio-out-params/samplerate" => OutputRate.ToString(),
            "audio-params/channel-count" or "audio-out-params/channel-count" => "2",
            "audio-params/format" or "audio-out-params/format" => "s16", "current-ao" => "wasapi",
            "time-pos" => Position, "duration" => "120", "seekable" => "yes", _ => null };
        public Task CommandAsync(CancellationToken cancellationToken = default, params string[] arguments)
        {
            cancellationToken.ThrowIfCancellationRequested(); Commands.Add(arguments);
            if (arguments[0] == "loadfile") { if (ready) Emit(new(id, MpvEventId.FileLoaded)); LoadRequested.TrySetResult(); }
            if (arguments.SequenceEqual(new[] { "set", "pause", "no" }) && EndDuringStart is { } reason)
                Emit(new(id, MpvEventId.EndFile, EndReason: reason, Error: reason == MpvEndFileReason.Error ? MpvError.LoadingFailed : MpvError.Success));
            return Task.CompletedTask;
        }
        public void Emit(MpvPlaybackEvent value) => EventReceived?.Invoke(this, value);
        public async ValueTask DisposeAsync()
        {
            DisposalStarted.TrySetResult();
            if (HoldDisposal) await AllowDisposal.Task;
            Disposed = true;
        }
    }
}
