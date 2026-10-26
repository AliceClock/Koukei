using Koukei.Data.Enums;

namespace Koukei.Data.Dtos;

public sealed class MediaLibraryPlaybackItem
{
    public string? PrimaryCategory { get; init; }
    public string? ContentForm { get; init; }
    public MediaType MediaClass { get; internal set; }

    public Guid? VersionId { get; init; }
    public Guid? VersionPartId { get; init; }

    public Guid MediaItemId { get; init; }

    public Guid MediaFileId { get; init; }

    public string Name { get; init; } = string.Empty;

    public string Path { get; init; } = string.Empty;

    public IReadOnlyList<MediaFileAttachment> Attachments { get; init; } = [];

    public DateTimeOffset DateCreated { get; init; }

    public double? DurationSeconds { get; init; }

    public MediaItemKind Kind { get; init; }

    public Guid? LibraryId { get; init; }

    public Guid? RootId { get; init; }

    public MediaItemAvailability Availability { get; init; }

    public string? Artist { get; init; }

    public string? Album { get; init; }

    public string? ThumbnailPath { get; init; }
}

public sealed class MediaFileAttachment
{
    public Guid AttachmentLinkId { get; init; }
    public Guid Id { get; init; }

    public Guid OwnerFileId { get; init; }

    public MediaFileRole Role { get; init; }

    public string Path { get; init; } = string.Empty;

    public long? FileSize { get; init; }

    public DateTimeOffset? FileModifiedAt { get; init; }

    public MediaFileAvailability Availability { get; init; }
}
