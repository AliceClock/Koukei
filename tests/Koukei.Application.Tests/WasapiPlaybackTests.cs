using Koukei.Audio;
using Xunit;

namespace Koukei.Application.Tests;

[Collection("Audio devices")]
public sealed partial class WasapiPlaybackTests
{
    [Fact]
    [Trait("Category", "DeviceIntegration")]
    public async Task SharedAlbumKeepsNativeHandleAndChangesLogicalSessions()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("continuous");
        var a = Path.Combine(temp.Path, "01.wav");
        var b = Path.Combine(temp.Path, "02.wav");
        NativePlaybackTests.WriteWave(a, 48000, 2, 2);
        NativePlaybackTests.WriteWave(b, 48000, 2, 2);
        using var devices = new WindowsAudioOutputDeviceCatalog();
        var monitor = new AlbumFactory();
        await using var service = new MpvAudioPlaybackService(new Metadata(), devices, nativeFactory: monitor);
        var firstEnd = new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
        var lastEnd = new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
        service.PlaybackEnded += (_, args) =>
            (args.Request.FilePath == a ? firstEnd : lastEnd).TrySetResult(args.Request.SessionId);
        await service.PlayAsync(new(a), token);
        var first = (await service.GetPlaybackStateAsync(token)).SessionId;
        var entry = Guid.NewGuid();
        await service.PrepareNextAsync(first, new(entry, b), token);
        Assert.Equal(first, await firstEnd.Task.WaitAsync(TimeSpan.FromSeconds(6), token));
        Assert.True(await service.TryContinueAsync(entry, new(b), token));
        var second = (await service.GetPlaybackStateAsync(token)).SessionId;
        Assert.NotEqual(first, second);
        Assert.Equal(second, await lastEnd.Task.WaitAsync(TimeSpan.FromSeconds(6), token));
        Assert.Single(monitor.Handles);
        Assert.Equal(second, service.Output.SessionId);
    }

    [Fact]
    [Trait("Category", "DeviceIntegration")]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task FormatChangePreparesNextContinuousBatch()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("album-formats");
        var a = Path.Combine(temp.Path, "a.wav");
        var b = Path.Combine(temp.Path, "b.wav");
        NativePlaybackTests.WriteWave(a, 48000, 2, 2);
        NativePlaybackTests.WriteWave(b, 44100, 2, 1);
        var second = new PreparedAudio(Guid.NewGuid(), b);
        var third = new PreparedAudio(Guid.NewGuid(), b);
        using var devices = new WindowsAudioOutputDeviceCatalog();
        var monitor = new AlbumFactory();
        await using var service = new MpvAudioPlaybackService(new Metadata(), devices, nativeFactory: monitor);
        var ended = System.Threading.Channels.Channel.CreateUnbounded<Guid>();
        service.PlaybackEnded += (_, args) => ended.Writer.TryWrite(args.Request.SessionId);
        async Task<Guid> NextEnd() => await ended.Reader.ReadAsync(token).AsTask().WaitAsync(TimeSpan.FromSeconds(5), token);
        await service.PlayAsync(new(a) { Following = [second, third] }, token);
        var first = await service.GetPlaybackStateAsync(token);
        await service.PrepareNextAsync(first.SessionId, second, token);
        Assert.Equal(first.SessionId, await NextEnd());
        Assert.True(await service.TryContinueAsync(second.EntryId, new(b) { Following = [third] }, token));
        var current = await service.GetPlaybackStateAsync(token);
        Assert.Equal(1, current.Duration);
        Assert.Equal(current.SessionId, await NextEnd());
        Assert.True(await service.TryContinueAsync(third.EntryId, new(b), token));
        var final = await service.GetPlaybackStateAsync(token);
        Assert.NotEqual(current.SessionId, final.SessionId);
        Assert.Equal(final.SessionId, await NextEnd());
        Assert.Single(monitor.Handles);
    }

    [Fact]
    [Trait("Category", "DeviceIntegration")]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task TimelineSeeksWithinCurrentEntryAndStopsAfterQueueEdit()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("album-edit");
        var a = Path.Combine(temp.Path, "a.wav");
        var b = Path.Combine(temp.Path, "b.wav");
        NativePlaybackTests.WriteWave(a, 44100, 2, 3);
        NativePlaybackTests.WriteWave(b, 44100, 2, 2);
        var second = new PreparedAudio(Guid.NewGuid(), b);
        var c = Path.Combine(temp.Path, "c.wav");
        NativePlaybackTests.WriteWave(c, 44100, 2, 8);
        var third = new PreparedAudio(Guid.NewGuid(), c);
        using var devices = new WindowsAudioOutputDeviceCatalog();
        var monitor = new AlbumFactory();
        await using var service = new MpvAudioPlaybackService(new Metadata(), devices, nativeFactory: monitor);
        var ended = System.Threading.Channels.Channel.CreateUnbounded<Guid>();
        service.PlaybackEnded += (_, args) => ended.Writer.TryWrite(args.Request.SessionId);
        await service.PlayAsync(new(a, StartPaused: true) { Following = [second, third] }, token);
        var first = await service.GetPlaybackStateAsync(token);
        Assert.Equal(3, first.Duration);
        Assert.True(first.IsSeekable);
        await service.SeekAbsoluteAsync(2.5, token);
        await service.SetPausedAsync(false, token);
        async Task<Guid> NextEnd() => await ended.Reader.ReadAsync(token).AsTask().WaitAsync(TimeSpan.FromSeconds(4), token);
        Assert.Equal(first.SessionId, await NextEnd());
        Assert.False(await service.TryContinueAsync(third.EntryId, new(b), token));
        Assert.True(await service.TryContinueAsync(second.EntryId, new(b) { Following = [third] }, token));
        await service.SetPausedAsync(true, token);
        var current = await service.GetPlaybackStateAsync(token);
        Assert.Equal(2, current.Duration);
        Assert.NotEqual(first.SessionId, current.SessionId);
        await service.PrepareNextAsync(current.SessionId, null, token);
        await service.SeekAbsoluteAsync(1.25, token);
        await Task.Delay(250, token);
        var afterSeek = await service.GetPlaybackStateAsync(token);
        Assert.InRange(afterSeek.Position, 1.20, 1.30);
        Assert.Equal(AudioPlaybackStatus.Paused, afterSeek.Status);
        await service.SetPausedAsync(false, token);
        Assert.Equal(current.SessionId, await NextEnd());
        Assert.False(await service.TryContinueAsync(third.EntryId, new(c), token));
        Assert.Single(monitor.Handles);
    }

    [Fact]
    [Trait("Category", "DeviceIntegration")]
    public async Task MusicAfterVideoRetainsMutedVolumeAndSupportsEffects()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("switch-audio");
        var path = Path.Combine(temp.Path, "music.wav");
        NativePlaybackTests.WriteWave(path, 48000, 2, 10);
        using var devices = new WindowsAudioOutputDeviceCatalog();
        await using var music = new MpvAudioPlaybackService(new Metadata(), devices);
        await music.PlayAsync(new(path, StartPaused: true), token);
        await music.SetVolumeAsync(24, token);
        await music.SetMutedAsync(true, token);
        await music.SetSpeedAsync(1.25, token);
        await music.ApplyEffectsAsync(new(1, 5, 0, -1), token);
        await Task.Delay(100, token);
        await music.CloseAsync(token);
        await using (var video = new Koukei.Video.MpvVideoPlaybackService())
        {
            await video.PrepareLoadAsync(true, token);
            await video.PlayAsync(path, token);
            await video.GetTracksAsync(token).WaitAsync(TimeSpan.FromSeconds(5), token);
            await video.CloseAsync(token);
        }
        await music.PlayAsync(new(path, StartPaused: true), token);
        var state = await music.GetPlaybackStateAsync(token);
        Assert.Equal(24, state.Volume);
        Assert.True(state.IsMuted);
        Assert.Equal(1.25, state.Speed);
        Assert.True(music.Output.HasSoftwareProcessing);
        await music.ApplyEffectsAsync(new(), token);
    }

    [Theory]
    [InlineData(44100)]
    [InlineData(48000)]
    [InlineData(96000)]
    [InlineData(192000)]
    [Trait("Category", "DeviceIntegration")]
    public async Task SharedWasapiConfirmsDecodedAndSubmittedFormat(int rate)
    {
        var path = Path.Combine(Path.GetTempPath(), "koukei-wasapi-" + Guid.NewGuid() + ".wav");
        NativePlaybackTests.WriteWave(path, rate);
        try
        {
            using var devices = new WindowsAudioOutputDeviceCatalog();
            Assert.NotEmpty(devices.GetDevices());
            await using var service = new MpvAudioPlaybackService(new Metadata(), devices);
            await service.PlayAsync(new(path), TestContext.Current.CancellationToken);
            Assert.Equal(AudioOutputStatus.Ready, service.Output.Status);
            Assert.Equal(rate, service.Output.Source?.SampleRate);
            Assert.NotNull(service.Output.ApiOutput);
            Assert.Equal(AudioOutputMode.Shared, service.Output.EffectiveMode);
            await service.StopAsync(TestContext.Current.CancellationToken);
            Assert.Equal(AudioOutputStatus.Idle, service.Output.Status);
        }
        finally { File.Delete(path); }
    }
    [Theory]
    [InlineData(2)]
    [InlineData(6)]
    [Trait("Category", "DeviceIntegration")]
    public async Task WasapiRestoresControlsAcrossOutputRebuild(int channels)
    {
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(Path.GetTempPath(), "koukei-controls-" + Guid.NewGuid() + ".wav");
        NativePlaybackTests.WriteWave(path, 48000, channels, 10);
        try {
            using var devices = new WindowsAudioOutputDeviceCatalog();
            await using var service = new MpvAudioPlaybackService(new Metadata(), devices);
            await service.PlayAsync(new(path), token);
            await service.SetPausedAsync(true, token);
            await service.SeekAbsoluteAsync(2, token);
            await service.SetVolumeAsync(35, token);
            await service.SetMutedAsync(true, token);
            await service.SetSpeedAsync(1.5, token);
            await Task.Delay(100, token);
            var before = await service.GetPlaybackStateAsync(token);
            await service.SetOutputPreferencesAsync(new(devices.Resolve("auto").Id), token);
            var after = await service.GetPlaybackStateAsync(token);
            Assert.NotEqual(before.SessionId, after.SessionId);
            Assert.Equal(AudioPlaybackStatus.Paused, after.Status);
            Assert.InRange(after.Position, 1.8, 2.2);
            Assert.Equal(35, after.Volume);
            Assert.True(after.IsMuted);
            Assert.Equal(1.5, after.Speed);
            Assert.Equal(channels, service.Output.Source?.Channels);
            await service.StopAsync(token);
            Assert.Equal(AudioOutputStatus.Idle, service.Output.Status);
        } finally { File.Delete(path); }
    }
    [Theory]
    [InlineData(44100)]
    [InlineData(48000)]
    [InlineData(96000)]
    [InlineData(192000)]
    [Trait("Category", "DeviceIntegration")]
    public async Task ExclusiveWasapiEitherConfirmsRateOrKeepsExplicitFailure(int rate)
    {
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(Path.GetTempPath(), "koukei-exclusive-" + Guid.NewGuid() + ".wav");
        NativePlaybackTests.WriteWave(path, rate, 2, 2);
        try {
            using var devices = new WindowsAudioOutputDeviceCatalog();
            await using var service = new MpvAudioPlaybackService(new Metadata(), devices, new(Mode: AudioOutputMode.Exclusive));
            try {
                await service.PlayAsync(new(path), token);
                TestContext.Current.TestOutputHelper!.WriteLine($"Exclusive {rate}: {service.Output.Device?.Name} {service.Output.ApiOutput}");
                Assert.Equal(AudioOutputStatus.Ready, service.Output.Status);
                Assert.Equal(AudioOutputMode.Exclusive, service.Output.EffectiveMode);
                Assert.Equal(rate, service.Output.ApiOutput?.SampleRate);
            } catch (InvalidOperationException) when (!token.IsCancellationRequested &&
                service.Output.Failure?.Code is AudioOutputFailureCode.OpenFailed or
                    AudioOutputFailureCode.SampleRateMismatch or AudioOutputFailureCode.FormatUnavailable) {
                TestContext.Current.TestOutputHelper!.WriteLine($"Exclusive {rate}: {service.Output.Device?.Name} {service.Output.Failure}");
                Assert.Equal(AudioOutputStatus.Failed, service.Output.Status);
                Assert.NotNull(service.Output.Failure);
                Assert.Equal(AudioOutputMode.Exclusive, service.Output.EffectiveMode);
                Assert.Equal(AudioPlaybackStatus.Failed, (await service.GetPlaybackStateAsync(token)).Status);
                await service.RetryOutputAsync(new(UseSharedMode: true), token);
                Assert.Equal(AudioOutputMode.Shared, service.Output.EffectiveMode);
                Assert.Equal(AudioOutputMode.Exclusive, service.OutputPreferences.Mode);
            }
            await service.StopAsync(token);
            Assert.Equal(AudioOutputStatus.Idle, service.Output.Status);
        } finally { File.Delete(path); }
    }
    [Theory]
    [InlineData(44100)]
    [InlineData(48000)]
    [InlineData(96000)]
    [InlineData(192000)]
    [Trait("Category", "DeviceAcceptance")]
    public async Task ConfiguredExclusiveEndpointMustSubmitItsDeclaredSupportedRate(int rate)
    {
        var endpoint = Environment.GetEnvironmentVariable("KOUKEI_AUDIO_ACCEPTANCE_ENDPOINT");
        var supported = Environment.GetEnvironmentVariable("KOUKEI_AUDIO_ACCEPTANCE_RATES")?
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        Assert.SkipWhen(string.IsNullOrWhiteSpace(endpoint) || supported is null,
            "Set KOUKEI_AUDIO_ACCEPTANCE_ENDPOINT and KOUKEI_AUDIO_ACCEPTANCE_RATES for device acceptance.");
        Assert.SkipUnless(supported!.Contains(rate.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            $"The configured endpoint does not declare {rate} Hz support.");
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(Path.GetTempPath(), "koukei-acceptance-" + Guid.NewGuid() + ".wav");
        NativePlaybackTests.WriteWave(path, rate, 2, 2);
        try {
            using var devices = new WindowsAudioOutputDeviceCatalog();
            await using var service = new MpvAudioPlaybackService(new Metadata(), devices, new(endpoint!, AudioOutputMode.Exclusive));
            await service.PlayAsync(new(path), token);
            Assert.Equal(AudioOutputStatus.Ready, service.Output.Status);
            Assert.Equal(endpoint, service.Output.Device?.Id);
            Assert.Equal(AudioOutputMode.Exclusive, service.Output.EffectiveMode);
            Assert.Equal(rate, service.Output.Source?.SampleRate);
            Assert.Equal(rate, service.Output.ApiOutput?.SampleRate);
            Assert.False(string.IsNullOrWhiteSpace(service.Output.ApiOutput?.SampleFormat));
            Assert.Null(service.Output.Failure);
            await service.StopAsync(token);
        } finally { File.Delete(path); }
    }

    private sealed class AlbumFactory : IAudioNativeSessionFactory
    {
        public List<Guid> Handles { get; } = [];
        public Koukei.Mpv.IMpvPlaybackSession Create(Guid sessionId, IReadOnlyDictionary<string, string> options, IEnumerable<string> properties)
        {
            Handles.Add(sessionId);
            return new Koukei.Mpv.MpvPlaybackSession(sessionId, options, properties);
        }
    }

    private sealed class Metadata : IAudioMetadataService
    {
        public Task<AudioFileMetadata> GetMetadataAsync(string path, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AudioFileMetadata(path, "Silent PCM fixture", null, null, null, "wav", "pcm_s16le", 1, null, 16, null, null));
    }
}
