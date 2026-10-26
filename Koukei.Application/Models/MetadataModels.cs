namespace Koukei.Application.Models;

/// <summary>
/// Stable semantic kinds understood by the metadata subsystem. These include
/// playable items and the structural items that own them.
/// </summary>
public enum MetadataMediaKind
{
    Unknown = 0,
    OtherAudio = 10,
    AudioRecording = 11,
    MusicTrack = 12,
    MusicAlbum = 13,
    AudioBook = 14,
    AudioBookSeries = 15,
    RadioEpisode = 16,
    Radio = 17,
    OtherVideo = 100,
    VideoRecording = 101,
    Movie = 102,
    MovieSeries = 103,
    TvEpisode = 104,
    TvSeason = 105,
    TvSeries = 106,
    MusicVideo = 108,
    Book = 10002,
    BookSeries = 10003
}

public enum MetadataField
{
    Name = 0,
    SortName = 1,
    OriginalTitle = 2,
    Overview = 3,
    ProductionYear = 4,
    PremiereDate = 5,
    ReleaseDate = 6,
    Artist = 7,
    Album = 8,
    IndexNumber = 9,
    ParentIndexNumber = 10,
    Genres = 11,
    Tags = 12,
    Studios = 13,
    People = 14,
    Ratings = 15,
    ExternalIds = 16,
    Images = 17,
    Tagline = 18,
    OfficialRating = 19,
    EpisodeNumberText,
    EpisodeType,
    AirsBeforeSeasonNumber,
    AirsBeforeEpisodeNumber,
    AirsAfterSeasonNumber,
    AirsAfterEpisodeNumber
}

public enum MetadataSourceKind
{
    Unknown = 0,
    FileName = 1,
    EmbeddedTag = 2,
    LocalImage = 3,
    LocalNfo = 4,
    RemoteProvider = 5,
    User = 6,
    Inherited = 7
}

public enum MetadataApplyMode
{
    FillMissing = 0,
    UpdateIdentified = 1,
    ReplaceSelected = 2
}

public enum MetadataImagePolicy
{
    KeepExisting = 0,
    FillMissing = 1,
    ReplaceSelected = 2
}

public enum MetadataJobStatus
{
    Pending = 0,
    Running = 1,
    Completed = 2,
    PartiallyCompleted = 3,
    Failed = 4,
    Canceled = 5,
    Interrupted = 6
}

public enum MetadataJobItemStatus
{
    Pending = 0,
    Searching = 1,
    AwaitingConfirmation = 2,
    Applying = 3,
    Completed = 4,
    Skipped = 5,
    Failed = 6,
    Canceled = 7
}

public sealed record MetadataExternalId(string ProviderKey, string Value, bool IsPrimary = false, string? ResourceType = null);

public sealed record MetadataProviderInfo
{
    public string Key { get; init; } = string.Empty;

    public string DisplayName { get; init; } = string.Empty;

    public IReadOnlyList<MetadataMediaKind> SupportedKinds { get; init; } = [];

    public bool SupportsSearch { get; init; }

    public bool SupportsFetch { get; init; }

    public bool SupportsImages { get; init; }

    public bool SupportsStructureCandidates { get; init; }

    public bool IsLocal { get; init; }

    public bool RequiresCredential { get; init; }

    public bool IsConfigured { get; init; }

    public string? ConfigurationMessage { get; init; }
}

public sealed record MetadataSearchRequest
{
    public Guid ItemId { get; init; }

    public string? Query { get; init; }

    public int? Year { get; init; }

    public string? Language { get; init; }

    public string? Region { get; init; }

    public string? ProviderKey { get; init; }

    public IReadOnlyList<MetadataExternalId> ExternalIds { get; init; } = [];
}

public sealed record MetadataCandidate
{
    public string ProviderKey { get; init; } = string.Empty;

    public string ExternalId { get; init; } = string.Empty;

    public MetadataMediaKind Kind { get; init; }

    public string Name { get; init; } = string.Empty;

    public string? OriginalTitle { get; init; }

    public int? Year { get; init; }

    public string? Overview { get; init; }

    public string? Tagline { get; init; }

    public string? OfficialRating { get; init; }

    public string? PrimaryImageUrl { get; init; }

    public double MatchScore { get; init; }

    public bool IsExactIdMatch { get; init; }

    public IReadOnlyList<string> MatchReasons { get; init; } = [];

    public IReadOnlyList<MetadataExternalId> ExternalIds { get; init; } = [];

    public IReadOnlyList<string> Warnings { get; init; } = [];
}

public sealed record MetadataPreviewRequest
{
    public Guid ItemId { get; init; }

    public string ProviderKey { get; init; } = string.Empty;

    public required string ExternalId { get; init; }

    public MetadataApplyMode Mode { get; init; } = MetadataApplyMode.FillMissing;

    public MetadataImagePolicy ImagePolicy { get; init; } = MetadataImagePolicy.FillMissing;

    public string? Language { get; init; }

    public string? Region { get; init; }
}

public sealed record MetadataCreditPreview(string Name, MediaCreditRole Role, string? CreditedAs, string? RoleName);

public sealed record MetadataFieldChange
{
    public IReadOnlyList<MetadataCreditPreview>? CurrentPeople { get; init; }
    public IReadOnlyList<MetadataCreditPreview>? ProposedPeople { get; init; }
    public CreditPresentationKind CreditPresentationKind { get; init; }
    public MetadataField Field { get; init; }

    public string? CurrentValue { get; init; }

    public string? ProposedValue { get; init; }

    public MetadataSourceKind ProposedSource { get; init; }

    public string? ProviderKey { get; init; }

    public bool IsLocked { get; init; }

    public bool WillApply { get; init; }

    public bool IsConflict { get; init; }
}

public sealed record MetadataImageCandidate
{
    public string ProviderKey { get; init; } = string.Empty;

    public string Url { get; init; } = string.Empty;

    public string ImageType { get; init; } = "Primary";

    public int? Width { get; init; }

    public int? Height { get; init; }

    public string? Language { get; init; }

    public double? Score { get; init; }

    public bool IsSelected { get; init; }
}

public sealed record MetadataStructureSuggestion
{
    public required string Kind { get; init; }

    public required string Description { get; init; }

    public Guid? CurrentParentId { get; init; }

    public Guid? ProposedParentId { get; init; }

    public bool RequiresConfirmation { get; init; } = true;
}

public sealed record MetadataApplyPreview
{
    public bool RequiresPersonSelection { get; init; }
    public Guid ItemId { get; init; }

    public MetadataMediaKind Kind { get; init; }

    public required MetadataCandidate Candidate { get; init; }

    public long ExpectedRevision { get; init; }

    public required string DocumentFingerprint { get; init; }

    public MetadataApplyMode Mode { get; init; }

    public MetadataImagePolicy ImagePolicy { get; init; }

    /// <summary>
    /// The culture used to build this preview. Apply re-fetches with the same
    /// values before validating <see cref="DocumentFingerprint"/>.
    /// </summary>
    public string? Language { get; init; }

    public string? Region { get; init; }

    public IReadOnlyList<MetadataFieldChange> FieldChanges { get; init; } = [];

    public IReadOnlyList<MetadataImageCandidate> Images { get; init; } = [];

    public IReadOnlyList<MetadataStructureSuggestion> StructureSuggestions { get; init; } = [];

    public IReadOnlyList<string> Warnings { get; init; } = [];
}

public sealed record MetadataApplyRequest
{
    public required MetadataApplyPreview Preview { get; init; }

    public IReadOnlySet<MetadataField> SelectedFields { get; init; } =
        new HashSet<MetadataField>();

    public IReadOnlyList<MetadataImageCandidate> SelectedImages { get; init; } = [];

    public bool OverwriteLockedFields { get; init; }
}

public sealed record MetadataApplyResult
{
    public Guid ItemId { get; init; }

    public int ChangedFieldCount { get; init; }

    public int ChangedImageCount { get; init; }

    public bool StructureChanged { get; init; }

    public DateTimeOffset AppliedAt { get; init; }

    /// <summary>
    /// Non-transactional side effects, such as an optional NFO write, report
    /// failures here after the database change has committed.
    /// </summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

public sealed record MetadataItemEditor
{
    public Guid ItemId { get; init; }

    public MetadataMediaKind Kind { get; init; }

    public string Name { get; init; } = string.Empty;

    public string? SortName { get; init; }

    public string? OriginalTitle { get; init; }

    public string? Overview { get; init; }

    public string? Tagline { get; init; }

    public string? OfficialRating { get; init; }

    public int? ProductionYear { get; init; }

    public DateTimeOffset? PremiereDate { get; init; }

    public DateTimeOffset? ReleaseDate { get; init; }

    public string? Artist { get; init; }

    public string? Album { get; init; }
    public Guid? ExistingAlbumId { get; init; }
    public Guid? NewAlbumDraftId { get; init; }
    public string? NewAlbumName { get; init; }


    public int? IndexNumber { get; init; }

    public int? ParentIndexNumber { get; init; }

    public string? EpisodeNumberText { get; init; }
    public string? EpisodeType { get; init; }
    public int? AirsBeforeSeasonNumber { get; init; }
    public int? AirsBeforeEpisodeNumber { get; init; }
    public int? AirsAfterSeasonNumber { get; init; }
    public int? AirsAfterEpisodeNumber { get; init; }

    public IReadOnlyList<string> Genres { get; init; } = [];

    public IReadOnlyList<string> Tags { get; init; } = [];

    public IReadOnlyList<MetadataStudioSelection> Studios { get; init; } = [];

    public IReadOnlyList<MetadataExternalId> ExternalIds { get; init; } = [];

    public IReadOnlySet<MetadataField> LockedFields { get; init; } =
        new HashSet<MetadataField>();

    public IReadOnlyDictionary<MetadataField, string> FieldSources { get; init; } =
        new Dictionary<MetadataField, string>();

    public long Revision { get; init; }
    public IReadOnlyDictionary<Guid, long> RelatedRevisions { get; init; } = new Dictionary<Guid, long>();
    public IReadOnlyDictionary<Guid, long> LibraryRevisions { get; init; } = new Dictionary<Guid, long>();

    public DateTimeOffset? LastRefreshedAt { get; init; }
}

public sealed record MetadataEditRequest
{
    public required MetadataItemEditor Item { get; init; }

    public IReadOnlySet<MetadataField> ChangedFields { get; init; } =
        new HashSet<MetadataField>();

    public IReadOnlySet<MetadataField> LockedFields { get; init; } =
        new HashSet<MetadataField>();
}

public enum MetadataRefreshTrigger
{
    Manual = 0,
    Import = 1,
    Startup = 2,
    Scheduled = 3
}

public sealed record MetadataRefreshRequest
{
    public IReadOnlyList<Guid> ItemIds { get; init; } = [];

    public Guid? LibraryId { get; init; }

    public Guid? CollectionId { get; init; }

    public bool IncludeChildren { get; init; }

    public MetadataRefreshTrigger Trigger { get; init; } = MetadataRefreshTrigger.Manual;

    public MetadataApplyMode Mode { get; init; } = MetadataApplyMode.FillMissing;

    public MetadataImagePolicy ImagePolicy { get; init; } = MetadataImagePolicy.FillMissing;

    public bool AutomaticallyApplyExactMatches { get; init; } = true;

    public bool AutomaticallyApplyHighConfidenceMatches { get; init; }

    public string? Language { get; init; }

    public string? Region { get; init; }
}

public sealed record MetadataRefreshJobSummary
{
    public Guid Id { get; init; }

    public Guid? LibraryId { get; init; }

    public MetadataJobStatus Status { get; init; }

    public int TotalCount { get; init; }

    public int CompletedCount { get; init; }

    public int AwaitingConfirmationCount { get; init; }

    public int FailedCount { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset? CompletedAt { get; init; }

    public string? Error { get; init; }
}

public sealed record MetadataRefreshJobItem
{
    public string? OutcomeCode { get; init; }
    public Guid Id { get; init; }

    public Guid JobId { get; init; }

    public Guid ItemId { get; init; }

    public string ItemName { get; init; } = string.Empty;

    public MetadataJobItemStatus Status { get; init; }

    public string? ProviderKey { get; init; }

    public string? ExternalId { get; init; }

    public double? MatchScore { get; init; }

    public string? Error { get; init; }
}

public sealed record MetadataRefreshJobDetail
{
    public required MetadataRefreshJobSummary Summary { get; init; }

    public IReadOnlyList<MetadataRefreshJobItem> Items { get; init; } = [];
}

public sealed record MetadataRefreshExecutionCreate
{
    public Guid? LibraryId { get; init; }

    public MetadataRefreshTrigger Trigger { get; init; }

    public MetadataApplyMode Mode { get; init; }

    public IReadOnlyList<Guid> ItemIds { get; init; } = [];

    public string? Language { get; init; }

    public string? Region { get; init; }
}

public sealed record MetadataRefreshItemContext
{
    public IReadOnlyList<Guid> LibraryIds { get; init; } = [];
    public Guid ItemId { get; init; }

    public Guid? LibraryId { get; init; }

    public MetadataMediaKind Kind { get; init; }
}

public sealed record MetadataRefreshExecutionItemUpdate
{
    public Guid ItemId { get; init; }

    public MetadataJobItemStatus Status { get; init; }

    public string? ProviderKey { get; init; }

    public string? ExternalId { get; init; }

    public double? MatchScore { get; init; }

    public string? ChangeSummaryJson { get; init; }

    public string? Error { get; init; }
}

public sealed record MetadataRefreshExecutionJobItem
{
    public string? OutcomeCode { get; init; }
    public Guid ItemId { get; init; }

    public MetadataJobItemStatus Status { get; init; }

    public string? ProviderKey { get; init; }

    public string? ExternalId { get; init; }

    public double? MatchScore { get; init; }

    public string? Error { get; init; }
}

public sealed record MetadataRefreshExecutionJob
{
    public Guid Id { get; init; }

    public Guid? MediaLibraryId { get; init; }

    public MetadataRefreshTrigger Trigger { get; init; }

    public MetadataJobStatus Status { get; init; }

    public IReadOnlyList<MetadataRefreshExecutionJobItem> Items { get; init; } = [];
}


/// <summary>Frozen provider application prepared before a transaction. Dispose after commit, rollback or cancellation.</summary>
public sealed class MetadataPreparedApply : IDisposable
{
    public Guid ItemId { get; }
    public long ExpectedRevision { get; }
    internal object Payload { get; }
    internal int ChangedFieldCount { get; }
    internal int ChangedImageCount { get; }
    internal bool ExportNfo { get; }
    internal IReadOnlyList<string> Warnings { get; }
    private readonly IDisposable _lease;
    internal MetadataPreparedApply(Guid itemId, long revision, object payload, IDisposable lease,
        int fields, int images, bool exportNfo, IReadOnlyList<string> warnings)
    { ItemId = itemId; ExpectedRevision = revision; Payload = payload; _lease = lease;
        ChangedFieldCount = fields; ChangedImageCount = images; ExportNfo = exportNfo; Warnings = warnings; }
    public void Dispose() => _lease.Dispose();
}
