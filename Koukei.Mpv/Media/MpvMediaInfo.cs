namespace Koukei.Mpv;

public enum MpvMediaStreamKind
{
    Unknown,
    Video,
    Audio,
    Subtitle
}

public sealed record MpvMediaInfo(
    string FilePath,
    long FileSize,
    TimeSpan? Duration,
    long? BitRate,
    string? ContainerFormat,
    string? ContainerDescription,
    IReadOnlyDictionary<string, string> Tags,
    IReadOnlyList<MpvMediaStreamInfo> Streams)
{
    public MpvMediaStreamInfo? PrimaryVideo => Streams.FirstOrDefault(
            static stream => stream.Kind == MpvMediaStreamKind.Video &&
                             !stream.IsAttachedPicture && stream.IsDefault)
        ?? Streams.FirstOrDefault(static stream => stream.Kind == MpvMediaStreamKind.Video && !stream.IsAttachedPicture);

    public MpvMediaStreamInfo? PrimaryAudio => Streams.FirstOrDefault(
            static stream => stream.Kind == MpvMediaStreamKind.Audio && stream.IsDefault)
        ?? Streams.FirstOrDefault(static stream => stream.Kind == MpvMediaStreamKind.Audio);

    public int VideoTrackCount => Streams.Count(static stream => stream.Kind == MpvMediaStreamKind.Video && !stream.IsAttachedPicture);
    public int AudioTrackCount => Streams.Count(static stream => stream.Kind == MpvMediaStreamKind.Audio);
    public int SubtitleTrackCount => Streams.Count(static stream => stream.Kind == MpvMediaStreamKind.Subtitle);
}

/// <param name="Index">The source file's FFmpeg stream index, never mpv's per-type track ID.</param>
/// <param name="AttachedPicture">A decoded cover encoded as PNG for display, not the original attachment bytes.</param>
public sealed record MpvMediaStreamInfo(
    int Index,
    int Id,
    MpvMediaStreamKind Kind,
    string? CodecName,
    string? CodecDescription,
    string? CodecProfile,
    TimeSpan? Duration,
    long? BitRate,
    int? Width,
    int? Height,
    double? FrameRate,
    string? PixelFormat,
    int? Rotation,
    int? ChannelCount,
    string? ChannelLayout,
    int? SampleRate,
    int? BitsPerSample,
    string? SampleFormat,
    bool IsDefault,
    bool IsAttachedPicture,
    IReadOnlyDictionary<string, string> Tags,
    byte[]? AttachedPicture,
    bool IsForced = false);
