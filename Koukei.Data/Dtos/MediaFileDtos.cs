using Koukei.Data.Enums;

namespace Koukei.Data.Dtos;

public sealed class MediaFileQuery
{
    public Guid? MediaLibraryId { get; init; }

    public Guid? LibraryRootId { get; init; }

    public Guid? MediaItemId { get; init; }

    public MediaFileRole? Role { get; init; }

    public MediaFileAvailability? Availability { get; init; }

    public MediaFileProbeStatus? ProbeStatus { get; init; }

    public bool OnlyUnassigned { get; init; }

    public bool NeedsAttention { get; init; }

    /// <summary>
    /// What the management window's file view treats as needing attention: everything
    /// <see cref="NeedsAttention"/> covers, plus files that are missing on disk.
    /// </summary>
    public bool NeedsManagement { get; init; }

    /// <summary>Matches the file name or the path below its storage location.</summary>
    public string? SearchText { get; init; }

    public string? Cursor { get; init; }

    public int Take { get; init; } = 60;
}

public sealed class UpsertMediaFileRequest
{
    // An explicit ID updates an existing inventory entry; creation allocates its own ID.
    public Guid? Id { get; init; }

    public Guid? MediaLibraryId { get; init; }

    public Guid? LibraryRootId { get; init; }

    public string Path { get; init; } = string.Empty;

    public string? FileIdentity { get; init; }

    public long? FileSize { get; init; }

    public DateTimeOffset? FileCreatedAt { get; init; }

    public DateTimeOffset? FileModifiedAt { get; init; }

    public string? Container { get; init; }

    public string? MimeType { get; init; }

    public string? Hash { get; init; }

    public Guid? LastSeenScanId { get; init; }

    public MediaFileAvailability Availability { get; init; } = MediaFileAvailability.Available;

    public MediaFileProbeStatus ProbeStatus { get; init; } = MediaFileProbeStatus.Unknown;

    public DateTimeOffset? LastProbeAt { get; init; }

    public string? ProbeError { get; init; }

    public string? EmbeddedMetadataJson { get; init; }
}

public sealed class MediaFileAttachOptions
{
    public Guid? OwnerFileId { get; init; }
    public Guid? VersionId { get; init; }

    public MediaFileRole Role { get; init; } = MediaFileRole.Playable;

    public string? VersionLabel { get; init; }

    public string? EditionName { get; init; }

    public int? PartIndex { get; init; }

    public MediaFileAssociationSource Source { get; init; } = MediaFileAssociationSource.User;

    public MediaOrganizationConfidence Confidence { get; init; } = MediaOrganizationConfidence.Exact;
}

public sealed class PromoteFileMetadataRequest
{
    public required Guid MediaItemId { get; init; }

    public required long ExpectedRevision { get; init; }

    public MetadataSourceKind SourceKind { get; init; } = MetadataSourceKind.EmbeddedTag;

    public string? Name { get; init; }

    public string? SortName { get; init; }

    public string? OriginalTitle { get; init; }

    public string? Overview { get; init; }

    public string? Artist { get; init; }

    public string? Album { get; init; }

    public int? ProductionYear { get; init; }

    public int? IndexNumber { get; init; }

    public int? ParentIndexNumber { get; init; }

    public bool FillMissingOnly { get; init; } = true;
}
