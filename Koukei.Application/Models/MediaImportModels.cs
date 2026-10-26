namespace Koukei.Application.Models;

public enum MediaImportDuplicateResolution
{
    None = 0,
    UseExisting = 1,
    CreateNew = 2,
    AttachAsVersion = 3,
    Skip = 4
}

public enum MediaImportCommitStatus
{
    Imported = 0,
    Existing = 1,
    Skipped = 2,
    Failed = 3
}

/// <summary>Playable and attachment paths resolved before a transient import is committed.</summary>
public sealed class MediaImportPreflightRequest
{
    public Guid? LibraryId { get; init; }
    public IReadOnlyList<string> Paths { get; init; } = [];
}

public sealed class MediaImportPathMatch
{
    public string Path { get; init; } = string.Empty;
    public Guid MediaFileId { get; init; }
    public Guid? MediaItemId { get; init; }
    public MediaFileRole Role { get; init; }
}

public sealed class MediaImportPreflight
{
    public IReadOnlyList<MediaImportPathMatch> Matches { get; init; } = [];
}

/// <summary>A fully probed local file plus the fields chosen in the import window.</summary>
public sealed record MediaImportCommitRequest
{
    public bool IsPrimaryCategoryFromMetadata { get; init; }
    public string? PrimaryCategory { get; init; }
    public string? ContentForm { get; init; }
    public string? RequiredPrimaryCategory { get; init; }
    public MediaImportTargetSnapshot? ExpectedTargets { get; init; }
    public Guid? LibraryId { get; init; }
    public long? ExpectedLibraryRevision { get; init; }
    public long? ExpectedItemRevision { get; init; }
    public required MediaLibraryItemKind DetectedKind { get; init; }
    public required MediaLibraryCategory Category { get; init; }
    public required string Title { get; init; }
    public string? Artist { get; init; }
    public string? Album { get; init; }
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
    public required MediaFileProbeResult File { get; init; }
}

public sealed class MediaImportIssue
{
    public string Code { get; init; } = string.Empty;
    public string Path { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;
}

public sealed class MediaImportCommitResult
{
    public bool HasChanges { get; init; }
    public MediaImportCommitStatus Status { get; init; }
    public Guid? MediaItemId { get; init; }
    public IReadOnlyList<MediaImportIssue> Warnings { get; init; } = [];
    public string? ErrorCode { get; init; }
    public string? ErrorMessage { get; init; }
}

public sealed class MediaImportTargetSnapshot
{
    public IReadOnlyList<MediaImportLibraryRevision> Libraries { get; init; } = [];
    public IReadOnlyList<MediaImportTargetRevision> Media { get; init; } = [];
    public IReadOnlyList<Guid> MissingExplicitMediaIds { get; init; } = [];
    public string InventoryFingerprint { get; init; } = string.Empty;
    public long? LibraryRevision { get; init; }
    public long? PlaylistRevision { get; init; }
}

/// <summary>TypeCode is an opaque snapshot discriminator; preserve the value returned by the read API.</summary>
public sealed record MediaImportTargetRevision(Guid Id, long Revision, int TypeCode, MediaLibraryCategory Category, Guid? ParentId,
    MediaCollectionKind? CollectionKind = null);

public sealed record MediaImportLibraryRevision(Guid Id, long Revision);
