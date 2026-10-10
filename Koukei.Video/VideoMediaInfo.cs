namespace Koukei.Video;

public sealed record VideoMediaInfo(
    string FilePath,
    long FileSize,
    TimeSpan? Duration,
    string? ContainerFormat,
    string? Title,
    VideoStreamMetadata? Video,
    AudioStreamMetadata? Audio,
    int VideoTrackCount,
    int AudioTrackCount,
    int SubtitleTrackCount,
    IReadOnlyList<VideoMediaTrackInfo> Tracks);

public enum VideoMediaTrackKind
{
    Video,
    Audio,
    Subtitle
}

/// <summary>One ffprobe stream, kept in file-index order for persisted track selection.</summary>
public sealed record VideoMediaTrackInfo(
    int FfIndex,
    VideoMediaTrackKind Kind,
    string? Title,
    string? Language,
    string? Codec,
    string? CodecProfile,
    TimeSpan? Duration,
    long? BitRate,
    bool IsDefault,
    bool IsForced,
    int? Width,
    int? Height,
    double? FrameRate,
    string? PixelFormat,
    int? Rotation,
    int? Channels,
    string? ChannelLayout,
    int? SampleRate,
    int? BitDepth);

public sealed record VideoStreamMetadata(
    long Id,
    string? Title,
    string? Language,
    string? Codec,
    string? CodecDescription,
    string? CodecProfile,
    int? Width,
    int? Height,
    double? FrameRate,
    long? BitRate,
    int? Rotation,
    string? PixelFormat);

public sealed record AudioStreamMetadata(
    long Id,
    string? Title,
    string? Language,
    string? Codec,
    string? CodecDescription,
    int? ChannelCount,
    string? ChannelLayout,
    int? SampleRate,
    long? BitRate);
