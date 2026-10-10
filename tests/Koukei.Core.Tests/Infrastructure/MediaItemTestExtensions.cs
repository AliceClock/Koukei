using Koukei.Data;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Audio;
using Koukei.Data.Enums;

using DataAudio = Koukei.Data.Entities.Audio.Audio;

namespace Koukei.Core.Tests.Infrastructure;

internal static class MediaItemTestExtensions
{
    public static T WithMediaFile<T>(
        this T item,
        string path,
        MediaLibraryRoot? root = null,
        MediaItemAvailability availability = MediaItemAvailability.Unmanaged,
        IReadOnlyList<(string Path, MediaFileRole Role)>? attachments = null,
        string? fileIdentity = null,
        long? fileSize = null,
        DateTimeOffset? lastModified = null,
        string? container = null,
        DateTimeOffset? missingSince = null)
        where T : MediaItem
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (item.Versions.Any(version => version.Parts.Count > 0))
        {
            throw new InvalidOperationException("The test media item already has a playable file.");
        }

        var fullPath = Path.GetFullPath(path);
        var libraryId = root is null
            ? null
            : root.MediaLibraryId != Guid.Empty
                ? root.MediaLibraryId
                : root.MediaLibrary?.Id;
        var file = new MediaFile
        {
            

            Discovery = root is null ? null : new FileDiscoveryState { LibraryId = libraryId, RootId = root.Id },
            
            Path = fullPath,
            
            FileName = Path.GetFileName(fullPath),
            Extension = Path.GetExtension(fullPath),
            Container = container,
            FileSize = fileSize,
            FileModifiedAt = lastModified,
            FileIdentity = fileIdentity,
            SourceType = SourceType.FileSystem,
            Availability = (MediaFileAvailability)availability,
            MissingSince = missingSince ?? (availability == MediaItemAvailability.Missing
                ? DateTimeOffset.UtcNow
                : null)
        };

        
        item.SetDefaultFileId(file.Id);
        item.Versions.SelectMany(version => version.Parts).Single(part => part.FileId == file.Id).File = file;
        if (root is not null)
        {
            if (libraryId is { } id) item.LibraryMemberships.Add(new() { LibraryId = id });
        }

        foreach (var attachmentProbe in attachments ?? [])
        {
            var attachmentPath = Path.GetFullPath(attachmentProbe.Path);
            var extension = Path.GetExtension(attachmentPath);
            var attachment = new MediaFile
            {
                

                Discovery = root is null ? null : new FileDiscoveryState { LibraryId = libraryId, RootId = root.Id },
                
                Path = attachmentPath,
                
                FileName = Path.GetFileName(attachmentPath),
                Extension = extension,
                SourceType = SourceType.FileSystem,
                Availability = (MediaFileAvailability)availability
            };
            file.AttachmentLinks.Add(new FileAttachment { OwnerFile = file, OwnerFileId = file.Id, AttachmentFile = attachment, AttachmentFileId = attachment.Id, Role = attachmentProbe.Role });

        }

        return item;
    }

    public static T WithLibraryRoot<T>(this T item, MediaLibraryRoot root)
        where T : MediaItem => item.WithMediaFile(Path.Combine(root.Path, $"{item.Id:N}.media"), root);

    public static MediaFile PrimaryFile(this MediaItem item) =>
        item.Versions.SelectMany(version => version.Parts).Select(part => part.File).OrderByDescending(file => file.Id == item.GetDefaultFileId()).First();

    public static T WithStream<T>(this T item, MediaStreamInfo stream)
        where T : MediaItem
    {
        var file = item.PrimaryFile();
        stream.MediaFile = file;
        stream.MediaFileId = file.Id;
        file.MediaStreams.Add(stream);
        return item;
    }

    public static MediaProbeRequest ToProbeRequest(this MediaItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var file = item.PrimaryFile();
        var video = file.MediaStreams.OfType<VideoStreamInfo>().FirstOrDefault();
        return new MediaProbeRequest
        {
            MediaItemId = item.Id,
            Media = new MediaItemProbeMetadata
            {
                Kind = item.Kind,
                Name = item.Name,
                DateCreated = item.DateCreated,
                Artist = Koukei.Data.Services.MediaCreditProjection.Artist(item),
                Album = (item as DataAudio)?.AlbumTitle
            },
            ArtworkFiles = item.Images
                .Where(image => image.MediaFile is not null)
                .Select(image => new MediaArtworkFileProbeResult
                {
                    Path = image.MediaFile!.Path,
                    IsDerived = true,
                    ImageType = image.ImageType,
                    ImageIndex = image.ImageIndex
                })
                .ToArray(),
            File = new MediaFileProbeResult
            {
                Path = file.Path,
                Attachments = file.AttachmentLinks.Select(link =>
                    new MediaAttachmentFileProbeResult
                    {
                        Path = link.AttachmentFile.Path,
                        Role = link.Role,
                        FileSize = link.AttachmentFile.FileSize,
                        FileCreatedAt = link.AttachmentFile.FileCreatedAt,
                        FileModifiedAt = link.AttachmentFile.FileModifiedAt,
                        Hash = link.AttachmentFile.Hash
                    }).ToArray(),
                Extension = file.Extension,
                Container = file.Container,
                MimeType = file.MimeType,
                FileSize = file.FileSize,
                FileCreatedAt = file.FileCreatedAt,
                FileModifiedAt = file.FileModifiedAt,
                Hash = file.Hash,
                Duration = file.MediaStreams.FirstOrDefault(stream => stream.Duration is > 0)?.Duration is { } seconds
                    ? TimeSpan.FromSeconds(seconds)
                    : null,
                Width = video?.Width,
                Height = video?.Height,
                Availability = file.Availability,
                Streams = file.MediaStreams.Select(ToProbeStream).ToArray()
            }
        };
    }

    private static MediaStreamProbeResult ToProbeStream(MediaStreamInfo stream)
    {
        var video = stream as VideoStreamInfo;
        var audio = stream as AudioStreamInfo;
        return new MediaStreamProbeResult
        {
            Type = stream switch
            {
                VideoStreamInfo => MediaStreamType.Video,
                AudioStreamInfo => MediaStreamType.Audio,
                _ => MediaStreamType.Unknown
            },
            StreamIndex = stream.StreamIndex,
            Duration = stream.Duration is > 0 ? TimeSpan.FromSeconds(stream.Duration.Value) : null,
            Codec = stream.Codec,
            CodecProfile = video?.CodecProfile,
            Language = stream.Language,
            BitRate = stream.BitRate,
            IsDefault = stream.IsDefault,
            IsForced = stream.IsForced,
            Title = stream.Title,
            Width = video?.Width,
            Height = video?.Height,
            FrameRate = video?.FrameRate,
            PixelFormat = video?.PixelFormat,
            Rotation = video?.Rotation,
            Channels = audio?.Channels,
            ChannelLayout = audio?.ChannelLayout,
            SampleRate = audio?.SampleRate,
            BitDepth = audio?.BitDepth
        };
    }
}
