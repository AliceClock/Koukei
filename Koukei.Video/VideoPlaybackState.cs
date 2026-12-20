namespace Koukei.Video;

public enum VideoPlaybackStatus { Idle, Loading, Playing, Paused, Stopped, Failed }
public enum HardwareDecodingMode { Auto, Software }

public sealed record VideoPlaybackState(
    bool IsPaused,
    double Position,
    double Duration,
    double Volume,
    bool IsMuted,
    double Speed,
    bool IsSeekable,
    long PlaylistPosition,
    long PlaylistCount)
{
    internal Koukei.Mpv.NetworkStatus? Network { get; init; }
    public Guid SessionId { get; init; }
    public VideoPlaybackStatus Status { get; init; }
    public HardwareDecodingMode HardwareDecoding { get; init; } = HardwareDecodingMode.Auto;
    public string? ActiveHardwareDecoder { get; init; }
    public double AudioDelay { get; init; }
    public double SubtitleDelay { get; init; }
    public string? ErrorMessage { get; init; }
    public static VideoPlaybackState Empty { get; } = new(
        IsPaused: false,
        Position: 0,
        Duration: 0,
        Volume: 100,
        IsMuted: false,
        Speed: 1,
        IsSeekable: false,
        PlaylistPosition: -1,
        PlaylistCount: 0);
}
