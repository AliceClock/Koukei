using Koukei.Audio;
using Xunit;

namespace Koukei.Application.Tests;

[Collection("Audio devices")]
public sealed class WasapiPlaybackTests
{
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
                Assert.Equal(AudioOutputStatus.Ready, service.Output.Status);
                Assert.Equal(AudioOutputMode.Exclusive, service.Output.EffectiveMode);
                Assert.Equal(rate, service.Output.ApiOutput?.SampleRate);
            } catch (InvalidOperationException) when (!token.IsCancellationRequested &&
                service.Output.Failure?.Code is AudioOutputFailureCode.OpenFailed or
                    AudioOutputFailureCode.SampleRateMismatch or AudioOutputFailureCode.FormatUnavailable) {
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

    private sealed class Metadata : IAudioMetadataService
    {
        public Task<AudioFileMetadata> GetMetadataAsync(string path, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AudioFileMetadata(path, "Silent PCM fixture", null, null, null, "wav", "pcm_s16le", 1, null, 16, null, null));
    }
}
