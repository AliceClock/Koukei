using Koukei.Application.Models;

namespace Koukei.Tests.Shared;

internal static class MediaImportRequestFactory
{
    public static MediaImportRequest Create(
        string name,
        string path,
        MediaLibraryItemKind kind,
        MediaLibraryCategory category,
        string? extension = null,
        IReadOnlyList<MediaAttachmentFileProbeResult>? attachments = null,
        string? containerFormat = null,
        long? fileSize = null,
        DateTimeOffset? dateCreated = null,
        DateTimeOffset? lastModified = null,
        TimeSpan? duration = null,
        int? width = null,
        int? height = null,
        string? thumbnailPath = null,
        string? artist = null,
        string? album = null,
        IReadOnlyList<Koukei.Application.Models.MediaStreamProbeResult>? streams = null) => new()
    {
        NewAlbumDraftId = category == MediaLibraryCategory.Music ? Guid.NewGuid() : null,
        NewAlbumName = category == MediaLibraryCategory.Music ? album ?? "Test album" : null,
        Media = new MediaItemDraft
        {
            Name = name,
            DateCreated = dateCreated ?? DateTimeOffset.UtcNow,
            Kind = kind,
            Category = category,
            Artist = artist,
            Album = album
        },
        ArtworkFiles = string.IsNullOrWhiteSpace(thumbnailPath)
            ? []
            :
            [
                new MediaArtworkFileProbeResult
                {
                    Path = thumbnailPath,
                    IsDerived = true,
                    Kind = MediaArtworkKind.Thumbnail
                }
            ],
        File = new MediaFileProbeResult
        {
            Path = path,
            Attachments = attachments ?? [],
            Extension = extension ?? Path.GetExtension(path),
            ContainerFormat = containerFormat,
            FileSize = fileSize,
            LastModified = lastModified,
            Duration = duration,
            Width = width,
            Height = height,
            Streams = streams ?? []
        }
    };
}
