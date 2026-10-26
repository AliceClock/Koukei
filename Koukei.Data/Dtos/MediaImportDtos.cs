using Koukei.Data.Enums;

namespace Koukei.Data.Dtos;

public enum DirectMediaImportCommitStatus
{
    Imported = 0,
    Existing = 1,
    Skipped = 2,
    Failed = 3
}

public sealed record DirectMediaImportRequest
{
    public bool IsPrimaryCategoryFromMetadata { get; init; }
    public string? PrimaryCategory { get; init; }
    public string? ContentForm { get; init; }
    public string? RequiredPrimaryCategory { get; init; }
    public DirectMediaImportTargetSnapshot? ExpectedTargets { get; init; }
    public Guid? LibraryId { get; init; }
    public long? ExpectedLibraryRevision { get; init; }
    public long? ExpectedItemRevision { get; init; }
    public required MediaProbeRequest Probe { get; init; }
    public MetadataValue<IReadOnlyList<MetadataPersonValue>> People { get; init; }
    public MetadataValue<IReadOnlyList<MetadataPersonValue>> AlbumPeople { get; init; }
    public Guid? ExistingAlbumId { get; init; }
    public Guid? NewAlbumDraftId { get; init; }
    public string? NewAlbumName { get; init; }
    public string? NewAlbumArtist { get; init; }
    public int? NewAlbumYear { get; init; }
    public string? CollectionName { get; init; }
    public Guid? ExistingCollectionId { get; init; }
    public Guid? NewCollectionDraftId { get; init; }
    public string? SeasonName { get; init; }
    public Guid? ExistingSeasonId { get; init; }
    public int? ProductionYear { get; init; }
    public int? IndexNumber { get; init; }
    public int? ParentIndexNumber { get; init; }

    public string? EpisodeNumberText { get; init; }
    public string? EpisodeType { get; init; }
    public int? AirsBeforeSeasonNumber { get; init; }
    public int? AirsBeforeEpisodeNumber { get; init; }
    public int? AirsAfterSeasonNumber { get; init; }
    public int? AirsAfterEpisodeNumber { get; init; }
    public Guid? PlaylistId { get; init; }
    public long? ExpectedPlaylistRevision { get; init; }
    public MediaImportDuplicateResolution DuplicateResolution { get; init; } = MediaImportDuplicateResolution.CreateNew;
    public Guid? ExistingMediaItemId { get; init; }
    public string? VersionLabel { get; init; }
    public Guid? VersionDraftId { get; init; }
    public string? EditionName { get; init; }
    public int? PartIndex { get; init; }
    public Guid? RelatedOwnerItemId { get; init; }
    public long? ExpectedRelatedOwnerRevision { get; init; }
    public MediaRelatedVideoKind? RelatedVideoKind { get; init; }
}

public sealed class DirectMediaImportPathMatch
{
    public string Path { get; init; } = string.Empty;
    public Guid MediaFileId { get; init; }
    public Guid? MediaItemId { get; init; }
    public MediaFileRole Role { get; init; }
}

public sealed class DirectMediaImportCommitResult
{
    public bool HasChanges { get; set; }
    public DirectMediaImportCommitStatus Status { get; init; }
    public Guid? MediaItemId { get; init; }
    public IReadOnlyList<DirectMediaImportIssue> Warnings { get; init; } = [];
    public string? ErrorCode { get; init; }
    public string? ErrorMessage { get; init; }
}

public sealed class DirectMediaImportIssue
{
    public string Code { get; init; } = string.Empty;
    public string Path { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;
}

/// <summary>Read before confirmation; these values are never refreshed by a save.</summary>
public sealed class DirectMediaImportTargetSnapshot
{
    public IReadOnlyList<DirectMediaImportLibraryRevision> Libraries { get; init; } = [];
    public IReadOnlyList<DirectMediaImportTargetRevision> Media { get; init; } = [];
    public IReadOnlyList<Guid> MissingExplicitMediaIds { get; init; } = [];
    public string InventoryFingerprint { get; init; } = string.Empty;
    public long? LibraryRevision { get; init; }
    public long? PlaylistRevision { get; init; }
}

public sealed record DirectMediaImportTargetRevision(Guid Id, long Revision, int Kind, Guid? ParentId);

public sealed record DirectMediaImportLibraryRevision(Guid Id, long Revision);
