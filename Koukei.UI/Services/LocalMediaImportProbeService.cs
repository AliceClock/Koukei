using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Koukei.Audio;
using Koukei.Ffmpeg;
using Koukei.Metadata.Local;
using Koukei.Application.Models;
using Koukei.Video;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.UI.Services;

/// <summary>
/// Reads local media facts for the transient import window.  It deliberately
/// has no persistence dependency: cancelling or closing the window leaves no
/// media rows behind.
/// </summary>
public sealed class LocalMediaImportProbeService(
    IServiceScopeFactory scopeFactory) : ILocalMediaImportProbe
{
    public async Task<LocalMediaImportProbeResult> ProbeAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var file = new FileInfo(path);
        if (!file.Exists)
        {
            throw new FileNotFoundException("所选文件已不存在。", path);
        }

        using var scope = scopeFactory.CreateScope();
        var videoInfo = await scope.ServiceProvider
            .GetRequiredService<IVideoMediaInfoService>()
            .GetMediaInfoAsync(file.FullName, cancellationToken)
            ?? throw new InvalidDataException("FFmpeg 无法读取媒体信息。");
        var kind = videoInfo.VideoTrackCount > 0
            ? MediaLibraryItemKind.Video
            : videoInfo.AudioTrackCount > 0
                ? MediaLibraryItemKind.Audio
                : throw new InvalidDataException("文件中没有可播放的音频或视频轨道。");
        var audio = kind == MediaLibraryItemKind.Audio
            ? await scope.ServiceProvider.GetRequiredService<IAudioMetadataService>()
                .GetMetadataAsync(file.FullName, cancellationToken)
            : null;

        var raw = await scope.ServiceProvider.GetRequiredService<IFfmpegMediaProbe>().ProbeAsync(file.FullName, cancellationToken);
        var tags = new Dictionary<string, string>(raw.Tags, StringComparer.OrdinalIgnoreCase);
        if (kind == MediaLibraryItemKind.Audio && raw.PrimaryAudio is { } primaryAudio)
            foreach (var tag in primaryAudio.Tags)
                if (!tags.TryGetValue(tag.Key, out var current) || string.IsNullOrWhiteSpace(current)) tags[tag.Key] = tag.Value;
        var local = await ImportLocalMetadataReader.ReadAsync(file.FullName, tags, cancellationToken);
        return new LocalMediaImportProbeResult
        {
            LocalMetadata = local,
            DetectedKind = kind,
            SuggestedTitle = audio?.Title ?? videoInfo.Title ?? Path.GetFileNameWithoutExtension(file.Name),
            SuggestedArtist = audio?.Artist,
            SuggestedAlbum = audio?.Album,
            File = new MediaFileProbeResult
            {
                Path = file.FullName,
                Extension = file.Extension,
                ContainerFormat = audio?.FormatName ?? videoInfo.ContainerFormat,
                FileSize = videoInfo.FileSize,
                FileCreatedAt = file.CreationTimeUtc,
                LastModified = file.LastWriteTimeUtc,
                Duration = audio?.Duration ?? videoInfo.Duration,
                Width = videoInfo.Video?.Width,
                Height = videoInfo.Video?.Height,
                Attachments = FindAttachments(file.FullName, kind),
                Streams = videoInfo.Tracks.Select(track => new MediaStreamProbeResult
                {
                    Kind = track.Kind switch
                    {
                        VideoMediaTrackKind.Video => MediaLibraryStreamKind.Video,
                        VideoMediaTrackKind.Audio => MediaLibraryStreamKind.Audio,
                        VideoMediaTrackKind.Subtitle => MediaLibraryStreamKind.Subtitle,
                        _ => MediaLibraryStreamKind.Unknown
                    },
                    StreamIndex = track.FfIndex,
                    Duration = track.Duration ?? videoInfo.Duration,
                    Codec = track.Kind == VideoMediaTrackKind.Audio ? audio?.CodecName ?? track.Codec : track.Codec,
                    CodecProfile = track.CodecProfile,
                    Language = track.Language,
                    BitRate = track.Kind == VideoMediaTrackKind.Audio ? audio?.BitRate ?? track.BitRate : track.BitRate,
                    IsDefault = track.IsDefault,
                    IsForced = track.IsForced,
                    Title = track.Title,
                    Width = track.Width,
                    Height = track.Height,
                    FrameRate = track.FrameRate,
                    PixelFormat = track.PixelFormat,
                    Rotation = track.Rotation,
                    Channels = track.Kind == VideoMediaTrackKind.Audio ? audio?.ChannelCount ?? track.Channels : track.Channels,
                    ChannelLayout = track.ChannelLayout,
                    SampleRate = track.Kind == VideoMediaTrackKind.Audio ? audio?.SampleRate ?? track.SampleRate : track.SampleRate,
                    BitDepth = track.Kind == VideoMediaTrackKind.Audio ? audio?.BitsPerSample ?? track.BitDepth : track.BitDepth
                }).ToArray()
            }
        };
    }

    private static IReadOnlyList<MediaAttachmentFileProbeResult> FindAttachments(
        string mediaPath,
        MediaLibraryItemKind kind)
    {
        var paths = kind == MediaLibraryItemKind.Video
            ? VideoSubtitleSidecar.FindMatches(mediaPath)
            : FindLyrics(mediaPath);
        return paths.Select(path =>
        {
            var attachment = new FileInfo(path);
            return new MediaAttachmentFileProbeResult
            {
                Path = attachment.FullName,
                Role = kind == MediaLibraryItemKind.Video ? MediaFileRole.Subtitle : MediaFileRole.Lyrics,
                FileSize = attachment.Length,
                FileCreatedAt = attachment.CreationTimeUtc,
                LastModified = attachment.LastWriteTimeUtc
            };
        }).ToArray();
    }

    private static IReadOnlyList<string> FindLyrics(string mediaPath)
    {
        var path = Path.ChangeExtension(mediaPath, ".lrc");
        return File.Exists(path) ? [Path.GetFullPath(path)] : [];
    }
}

