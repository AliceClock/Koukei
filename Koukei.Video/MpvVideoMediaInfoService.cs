using Koukei.Mpv;

namespace Koukei.Video;

public sealed class MpvVideoMediaInfoService(IMpvMediaProbe mediaProbe) : IVideoMediaInfoService
{
    private readonly IMpvMediaProbe _mediaProbe =
        mediaProbe ?? throw new ArgumentNullException(nameof(mediaProbe));

    public async Task<VideoMediaInfo> GetMediaInfoAsync(
        string filePath,
        CancellationToken cancellationToken = default)
    {
        var mediaInfo = await _mediaProbe
            .ProbeAsync(filePath, cancellationToken, includeAttachedPictures: false)
            .ConfigureAwait(false);
        var video = mediaInfo.PrimaryVideo;
        var audio = mediaInfo.PrimaryAudio;

        return new VideoMediaInfo(
            mediaInfo.FilePath,
            mediaInfo.FileSize,
            mediaInfo.Duration,
            mediaInfo.ContainerFormat,
            GetMediaTitle(mediaInfo),
            video is null ? null : MapVideoStream(video),
            audio is null ? null : MapAudioStream(audio),
            mediaInfo.VideoTrackCount,
            mediaInfo.AudioTrackCount,
            mediaInfo.SubtitleTrackCount,
            mediaInfo.Streams
                .Where(static stream => stream.Kind is MpvMediaStreamKind.Video or
                    MpvMediaStreamKind.Audio or MpvMediaStreamKind.Subtitle)
                .OrderBy(stream => stream.Index)
                .Select(MapTrack)
                .ToArray());
    }

    private static string? GetMediaTitle(MpvMediaInfo mediaInfo)
    {
        // Stream titles describe individual tracks (for example "VideoHandler" or
        // a language/codec label), not the title of the media item. They remain
        // available through VideoStreamMetadata and AudioStreamMetadata.
        return GetTag(mediaInfo.Tags, "title");
    }

    private static VideoStreamMetadata MapVideoStream(MpvMediaStreamInfo stream)
    {
        return new VideoStreamMetadata(
            stream.Id,
            GetTag(stream.Tags, "title"),
            GetTag(stream.Tags, "language", "lang"),
            stream.CodecName,
            stream.CodecDescription,
            stream.CodecProfile,
            stream.Width,
            stream.Height,
            stream.FrameRate,
            stream.BitRate,
            stream.Rotation,
            stream.PixelFormat);
    }

    private static AudioStreamMetadata MapAudioStream(MpvMediaStreamInfo stream)
    {
        return new AudioStreamMetadata(
            stream.Id,
            GetTag(stream.Tags, "title"),
            GetTag(stream.Tags, "language", "lang"),
            stream.CodecName,
            stream.CodecDescription,
            stream.ChannelCount,
            stream.ChannelLayout,
            stream.SampleRate,
            stream.BitRate);
    }

    private static VideoMediaTrackInfo MapTrack(MpvMediaStreamInfo stream)
    {
        var kind = stream.Kind switch
        {
            MpvMediaStreamKind.Video => VideoMediaTrackKind.Video,
            MpvMediaStreamKind.Audio => VideoMediaTrackKind.Audio,
            MpvMediaStreamKind.Subtitle => VideoMediaTrackKind.Subtitle,
            _ => throw new ArgumentOutOfRangeException(nameof(stream))
        };
        return new VideoMediaTrackInfo(
            stream.Index,
            kind,
            GetTag(stream.Tags, "title"),
            GetTag(stream.Tags, "language", "lang"),
            stream.CodecName,
            stream.CodecProfile,
            stream.Duration,
            stream.BitRate,
            stream.IsDefault,
            stream.IsForced,
            stream.Width,
            stream.Height,
            stream.FrameRate,
            stream.PixelFormat,
            stream.Rotation,
            stream.ChannelCount,
            stream.ChannelLayout,
            stream.SampleRate,
            stream.BitsPerSample);
    }

    private static string? GetTag(
        IReadOnlyDictionary<string, string> tags,
        params string[] names)
    {
        foreach (var name in names)
        {
            if (tags.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value))
            {
                return value.Trim();
            }
        }

        return null;
    }
}
