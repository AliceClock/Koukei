namespace Koukei.Audio;

public enum AudioOutputMode { Shared, Exclusive }
public enum AudioOutputStatus { Idle, Initializing, Ready, Failed }
public enum AudioOutputFailureCode { DeviceUnavailable, OpenFailed, SampleRateMismatch, FormatUnavailable, TimedOut }
public sealed record AudioOutputPreferences(string DeviceId = "auto", AudioOutputMode Mode = AudioOutputMode.Shared);
public sealed record AudioOutputDevice(string Id, string Name, bool IsDefault, bool IsAvailable = true);
public sealed record AudioOutputFormat(int SampleRate, int Channels, string SampleFormat);
public sealed record AudioOutputFailure(AudioOutputFailureCode Code, string Detail);
public sealed record AudioOutputRetry(bool UseSharedMode = false, bool AllowSampleRateConversion = false);
public sealed record AudioOutputSnapshot(Guid SessionId, AudioOutputPreferences Requested,
    AudioOutputDevice? Device, AudioOutputMode EffectiveMode, AudioOutputStatus Status,
    AudioOutputFormat? Source = null, AudioOutputFormat? ApiOutput = null,
    int? SourceBitsPerSample = null, bool HasSoftwareProcessing = false,
    AudioOutputFailure? Failure = null);
public sealed class AudioOutputChangedEventArgs(AudioOutputSnapshot output) : EventArgs
{
    public AudioOutputSnapshot Output { get; } = output;
}
public interface IAudioOutputService
{
    event EventHandler<AudioOutputChangedEventArgs>? OutputChanged;
    event EventHandler? OutputDevicesChanged;
    AudioOutputSnapshot Output { get; }
    AudioOutputPreferences OutputPreferences { get; }
    Task<IReadOnlyList<AudioOutputDevice>> GetOutputDevicesAsync(CancellationToken cancellationToken = default);
    Task SetOutputPreferencesAsync(AudioOutputPreferences preferences, CancellationToken cancellationToken = default);
    Task RetryOutputAsync(AudioOutputRetry? retry = null, CancellationToken cancellationToken = default);
}
public interface IAudioOutputDeviceCatalog : IDisposable
{
    event EventHandler? Changed;
    IReadOnlyList<AudioOutputDevice> GetDevices();
    AudioOutputDevice Resolve(string deviceId);
}

public interface IAudioPlaybackLifecycle
{
    void SetOutputRecoverySuspended(bool suspended);
}
