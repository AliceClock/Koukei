using Koukei.Data.Enums;

namespace Koukei.Data.Dtos;

public readonly record struct MetadataValue<T>(bool IsSpecified, T? Value)
{
    public static MetadataValue<T> From(T? value) => new(true, value);
}

public sealed record MetadataExternalIdValue(
    string ProviderKey,
    string ExternalId,
    string? CanonicalUri = null,
    bool IsPrimary = false,
    DateTimeOffset? DateVerified = null,
    string? ResourceType = null);

public sealed record MetadataFieldLockValue(
    MetadataField Field,
    DateTimeOffset DateLocked);

public sealed record MetadataFieldSourceValue(
    MetadataField Field,
    MetadataSourceKind SourceKind,
    string? ProviderKey = null,
    string? ExternalId = null,
    string? PayloadHash = null,
    DateTimeOffset? DateApplied = null);

public sealed record MetadataPersonValue(
    string Name,
    RoleKind Role,
    int SortOrder = 0,
    string? SortName = null,
    string? RoleName = null,
    Guid? PersonId = null,
    IReadOnlyDictionary<string, string>? ProviderIds = null,
    string? CreditedAs = null, Guid? LocalDatabaseId = null);

public sealed record MetadataRatingValue(string Source, float? Value);

public sealed record MetadataImageValue(
    Guid Id,
    LinkedImageType ImageType,
    int ImageIndex,
    string? Path,
    MetadataImageSourceKind SourceKind,
    string? ProviderKey,
    string? RemoteUrl,
    int? Width,
    int? Height,
    string? Language,
    string? ContentHash,
    bool IsUserSelected,
    DateTimeOffset? DateModified);

public sealed record MetadataImageWrite(
    LinkedImageType ImageType,
    int ImageIndex,
    string? Path,
    MetadataImageSourceKind SourceKind,
    string? ProviderKey = null,
    string? RemoteUrl = null,
    int? Width = null,
    int? Height = null,
    string? Language = null,
    string? ContentHash = null,
    bool IsUserSelected = false,
    string? ContentType = null);

public sealed record MetadataImageSlot(LinkedImageType ImageType, int ImageIndex);

public sealed class MetadataItemSnapshot
{
    public long Revision { get; init; }
    public IReadOnlyDictionary<Guid, long> RelatedRevisions { get; set; } = new Dictionary<Guid, long>();
    public IReadOnlyDictionary<Guid, long> LibraryRevisions { get; set; } = new Dictionary<Guid, long>();
    public Guid? DatabaseId { get; set; }
    public Guid ItemId { get; init; }

    public MediaItemKind ItemKind { get; init; }

    public string? Path { get; init; }

    public Guid? LibraryId { get; init; }

    public IReadOnlyList<Guid> LibraryIds { get; init; } = [];

    public Guid? RootId { get; init; }

    public Guid? ParentId { get; init; }

    public Guid? RootAncestorId { get; init; }

    public string Name { get; init; } = string.Empty;

    public string? SortName { get; init; }

    public string? OriginalTitle { get; init; }

    public string? Overview { get; init; }

    public string? Tagline { get; init; }

    public string? OfficialRating { get; init; }

    public string? Artist { get; init; }

    public string? Album { get; init; }
    public Guid? ExistingAlbumId { get; init; }
    public Guid? NewAlbumDraftId { get; init; }
    public string? NewAlbumName { get; init; }


    public int? ProductionYear { get; init; }

    public DateOnly? PremiereDate { get; init; }

    public DateOnly? ReleaseDate { get; init; }

    public int? IndexNumber { get; init; }

    public int? ParentIndexNumber { get; init; }

    public string? EpisodeNumberText { get; init; }
    public string? EpisodeType { get; init; }
    public int? AirsBeforeSeasonNumber { get; init; }
    public int? AirsBeforeEpisodeNumber { get; init; }
    public int? AirsAfterSeasonNumber { get; init; }
    public int? AirsAfterEpisodeNumber { get; init; }

    public DateTimeOffset? DateLastSaved { get; init; }

    public DateTimeOffset? DateLastRefreshed { get; init; }

    public IReadOnlyList<string> Genres { get; init; } = [];

    public IReadOnlyList<string> Tags { get; init; } = [];

    public IReadOnlyList<MetadataPersonValue> People { get; init; } = [];

    public IReadOnlyList<MetadataStudioValue> Studios { get; init; } = [];

    public IReadOnlyList<MetadataRatingValue> Ratings { get; init; } = [];

    public IReadOnlyList<MetadataExternalIdValue> ExternalIds { get; init; } = [];

    public IReadOnlyList<MetadataFieldLockValue> FieldLocks { get; init; } = [];

    public IReadOnlyList<MetadataFieldSourceValue> FieldSources { get; init; } = [];

    public IReadOnlyList<MetadataImageValue> Images { get; init; } = [];
}

/// <summary>
/// An explicit, field-presence-aware metadata mutation. Unspecified fields and relations are left untouched.
/// </summary>
public sealed record MetadataItemUpdate
{
    public bool RequestNfoExport { get; init; }
    public Guid ItemId { get; init; }


    public long ExpectedRevision { get; init; }
    public IReadOnlyDictionary<Guid, long> RelatedRevisions { get; init; } = new Dictionary<Guid, long>();
    public IReadOnlyDictionary<Guid, long> LibraryRevisions { get; init; } = new Dictionary<Guid, long>();

    public bool OverwriteLockedFields { get; init; }

    public MetadataValue<string?> Name { get; init; }

    public MetadataValue<string?> SortName { get; init; }

    public MetadataValue<string?> OriginalTitle { get; init; }

    public MetadataValue<string?> Overview { get; init; }

    public MetadataValue<string?> Tagline { get; init; }

    public MetadataValue<string?> OfficialRating { get; init; }

    public MetadataValue<string?> Artist { get; init; }

    public MetadataValue<string?> Album { get; init; }
    public Guid? ExistingAlbumId { get; init; }
    public Guid? NewAlbumDraftId { get; init; }
    public string? NewAlbumName { get; init; }


    public MetadataValue<int?> ProductionYear { get; init; }

    public MetadataValue<DateOnly?> PremiereDate { get; init; }

    public MetadataValue<DateOnly?> ReleaseDate { get; init; }

    public MetadataValue<int?> IndexNumber { get; init; }

    public MetadataValue<int?> ParentIndexNumber { get; init; }

    public MetadataValue<string?> EpisodeNumberText { get; init; }
    public MetadataValue<string?> EpisodeType { get; init; }
    public MetadataValue<int?> AirsBeforeSeasonNumber { get; init; }
    public MetadataValue<int?> AirsBeforeEpisodeNumber { get; init; }
    public MetadataValue<int?> AirsAfterSeasonNumber { get; init; }
    public MetadataValue<int?> AirsAfterEpisodeNumber { get; init; }

    public MetadataValue<IReadOnlyList<string>> Genres { get; init; }

    public MetadataValue<IReadOnlyList<string>> Tags { get; init; }

    public MetadataValue<IReadOnlyList<MetadataPersonValue>> People { get; init; }

    public MetadataValue<IReadOnlyList<MetadataStudioValue>> Studios { get; init; }

    public MetadataValue<IReadOnlyList<MetadataRatingValue>> Ratings { get; init; }

    public IReadOnlyList<MetadataExternalIdValue> ExternalIdsToUpsert { get; init; } = [];

    public IReadOnlyList<string> ExternalIdProviderKeysToRemove { get; init; } = [];

    public IReadOnlyList<MetadataFieldSourceValue> FieldSourcesToUpsert { get; init; } = [];

    public IReadOnlyList<MetadataField> FieldSourcesToRemove { get; init; } = [];

    public IReadOnlyList<MetadataField> FieldsToLock { get; init; } = [];

    public IReadOnlyList<MetadataField> FieldsToUnlock { get; init; } = [];

    public IReadOnlyList<MetadataImageWrite> ImagesToUpsert { get; init; } = [];

    public IReadOnlyList<MetadataImageSlot> ImageSlotsToRemove { get; init; } = [];
}

public sealed record MetadataItemApplyResult(
    Guid ItemId,
    DateTimeOffset? DateLastSaved,
    DateTimeOffset DateLastRefreshed);

public sealed record MetadataRefreshJobCreate(
    Guid? MediaLibraryId,
    MetadataRefreshTrigger Trigger,
    MetadataRefreshMode Mode,
    IReadOnlyList<Guid> ItemIds,
    string? PreferredLanguage = null,
    string? Region = null);

public sealed record MetadataRefreshJobItemUpdate(
    Guid ItemId,
    MetadataRefreshItemStatus Status,
    string? ProviderKey = null,
    string? ExternalId = null,
    double? CandidateScore = null,
    string? ChangeSummaryJson = null,
    string? ErrorMessage = null);

public sealed record MetadataProviderCacheValue(
    string ProviderKey,
    string RequestKey,
    string Culture,
    string PayloadJson,
    DateTimeOffset ExpiresAt,
    string? ETag = null,
    DateTimeOffset? ResponseLastModified = null,
    DateTimeOffset? FailureUntil = null,
    DateTimeOffset? DateModified = null,
    bool IsExpired = false);

