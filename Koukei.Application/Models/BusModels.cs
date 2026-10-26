namespace Koukei.Application.Models;

public enum MediaLibraryItemKind
{
    Unknown = 0,
    Video = 1,
    Audio = 2,
    Image = 3
}

public enum MediaAvailability
{
    Unknown = -1,
    Unmanaged = 0,
    Available = 1,
    Missing = 2,
    Excluded = 3
}

public enum MediaLibraryCategory
{
    Unknown = 0,
    OtherAudio = 10,
    AudioRecording = 11,
    Music = 12,
    AudioBook = 14,
    RadioEpisode = 16,
    OtherVideo = 100,
    VideoRecording = 101,
    Movie = 102,
    TvEpisode = 104,
    MusicVideo = 108
}

public enum MediaLibraryStreamKind
{
    Unknown = 0,
    Video = 1,
    Audio = 2,
    Subtitle = 3
}

public enum MediaLibrarySortField
{
    DateCreated = 0,
    Name = 1,
    SortName = 2,
    ProductionYear = 3,
    LastModified = 4,
    CommunityRating = 5,
    Duration = 6
}

public enum SortDirection
{
    Ascending = 0,
    Descending = 1
}

public sealed class MediaLibraryQuery
{
    public bool OnlyUnclassified { get; set; }
    public string? PrimaryCategory { get; set; }
    public string? ContentForm { get; set; }

    /// <summary>
    /// A <see cref="MediaCategoryTabs"/> key within <see cref="PrimaryCategory"/>; the "other" tab
    /// returns items whose content form no other tab of that category lists.
    /// </summary>
    public string? Tab { get; set; }

    /// <summary>Whole works only: one card per collection, members hidden, empty collections skipped.</summary>
    public bool WorksOnly { get; set; }

    public string? Cursor { get; set; }
    public string? SearchText { get; set; }

    public MediaLibraryItemKind? Kind { get; set; }

    public MediaLibraryCategory? Category { get; set; }

    public Guid? LibraryId { get; set; }

    public Guid? RootId { get; set; }

    public MediaAvailability? Availability { get; set; }

    public bool OnlyManaged { get; set; }

    public bool PlayableOnly { get; set; }

    /// <summary>
    /// Limits results to root-level entries. For the movie catalog this keeps
    /// movie-series cards and standalone movies while hiding series members.
    /// </summary>
    public bool TopLevelOnly { get; set; }

    /// <summary>Limits results to entries marked as favorites by the user.</summary>
    public bool OnlyFavorite { get; set; }

    /// <summary>Limits results to entries with the supplied genre.</summary>
    public string? GenreName { get; set; }

    /// <summary>Limits results to entries with the supplied tag.</summary>
    public string? TagName { get; set; }

    /// <summary>Limits results to entries containing any of the supplied tags.</summary>
    public IReadOnlyCollection<string> TagNames { get; set; } = [];

    /// <summary>
    /// Limits results to an ASCII initial (A-Z), or <c>#</c> for titles whose
    /// normalized name does not begin with an ASCII letter.
    /// </summary>
    public string? NameInitial { get; set; }

    public MediaRelatedVideoScope RelatedVideoScope { get; set; } = MediaRelatedVideoScope.All;

    public bool IncludeLocked { get; set; } = true;

    public MediaLibrarySortField SortField { get; set; } = MediaLibrarySortField.DateCreated;

    public SortDirection SortDirection { get; set; } = SortDirection.Descending;

    public int Take { get; set; } = 100;
}

public enum MediaRelatedVideoScope
{
    All = 0,
    UnrelatedOnly = 1,
    RelatedOnly = 2
}

public sealed class MediaLibraryPlaybackQuery
{
    public string? SearchText { get; init; }

    public MediaLibraryItemKind Kind { get; init; }
}

public sealed class MediaLibraryPlaybackItem
{
    public Guid? VersionId { get; init; }
    public Guid? VersionPartId { get; init; }

    public Guid MediaItemId { get; init; }

    public Guid MediaFileId { get; init; }

    public Guid Id { get; init; }

    public string Title { get; init; } = string.Empty;

    public string Path { get; init; } = string.Empty;

    public IReadOnlyList<MediaFileAttachment> Attachments { get; init; } = [];

    public DateTimeOffset DateCreated { get; init; }

    public TimeSpan? Duration { get; init; }

    public MediaLibraryItemKind Kind { get; init; }

    public Guid? LibraryId { get; init; }

    public Guid? RootId { get; init; }

    public MediaAvailability Availability { get; init; }

    public string? Artist { get; init; }

    public string? Album { get; init; }

    public string? ThumbnailPath { get; init; }

    public TimeSpan? PlaybackPosition { get; init; }
}

public sealed class PagedResult<T>
{
    public string? NextCursor { get; init; }
    public required IReadOnlyList<T> Items { get; init; }

    public int TotalCount { get; init; }

    public int Skip { get; init; }

    public int Take { get; init; }
}

public sealed class MediaLibraryItem
{
    public Guid? VersionId { get; init; }
    public Guid? VersionPartId { get; init; }
    public string? PrimaryCategory { get; init; }
    public string? ContentForm { get; init; }

    public Guid? MediaFileId { get; init; }

    public long Revision { get; init; }

    public Guid Id { get; init; }

    public string Name { get; init; } = string.Empty;

    public string Path { get; init; } = string.Empty;

    public IReadOnlyList<MediaFileAttachment> Attachments { get; init; } = [];

    public string Extension { get; init; } = string.Empty;

    public string? ContainerFormat { get; init; }

    public long? FileSize { get; init; }

    public DateTimeOffset DateCreated { get; init; }

    public DateTimeOffset? MetadataRefreshedAt { get; init; }

    public DateTimeOffset? FileProbedAt { get; init; }

    public DateTimeOffset? LastModified { get; init; }

    public TimeSpan? Duration { get; init; }

    public int? Width { get; init; }

    public int? Height { get; init; }

    public MediaLibraryItemKind Kind { get; init; }

    public MediaLibraryCategory Category { get; init; }

    /// <summary>Semantic detail target for cards that are not directly playable files.</summary>
    public MediaDetailKind DetailKind { get; init; }

    /// <summary>Set when the card is itself a collection (series, season, album, audiobook series or show).</summary>
    public MediaCollectionKind? CollectionKind { get; init; }

    /// <summary>
    /// Gets the identifier of the semantic top-level structure that owns this item
    /// (album, audio-book series, radio, movie series, or TV series).
    /// </summary>
    public Guid? CollectionId { get; init; }

    /// <summary>
    /// Gets the TV season identifier when this item is a TV episode.
    /// </summary>
    public Guid? SeasonId { get; init; }

    public IReadOnlyList<Guid> LibraryIds { get; init; } = [];

    public Guid? LibraryId { get; init; }

    public Guid? RootId { get; init; }

    public MediaAvailability Availability { get; init; }

    public string? ThumbnailPath { get; init; }

    public string? PosterPath { get; init; }

    public string? BackdropPath { get; init; }

    public string? BannerPath { get; init; }

    public string? Overview { get; init; }

    public int? ProductionYear { get; init; }

    public string? Artist { get; init; }
    public CreditPresentationKind CreditPresentationKind { get; init; }

    public string? Album { get; init; }

    public int? TrackNumber { get; init; }

    public int? IndexNumber { get; init; }
    public int? ParentIndexNumber { get; init; }
    public string? EpisodeNumberText { get; init; }
    public string? EpisodeType { get; init; }
    public int? AirsBeforeSeasonNumber { get; init; }
    public int? AirsBeforeEpisodeNumber { get; init; }
    public int? AirsAfterSeasonNumber { get; init; }
    public int? AirsAfterEpisodeNumber { get; init; }
    public int? DiscNumber { get; init; }

    public IReadOnlyList<MediaStreamProbeResult> Streams { get; init; } = [];

    public bool IsFavorite { get; init; }

    public int UserRating { get; init; }

    public DateTimeOffset? LastOpenedAt { get; init; }

    public DateTimeOffset? LastPlayedAt { get; init; }

    public TimeSpan? PlaybackPosition { get; init; }

    public int PlayCount { get; init; }

    public MediaIdentificationStatus IdentificationStatus { get; init; }

    public MediaMetadataStatus MetadataStatus { get; init; }

    public MediaOrganizationStatus OrganizationStatus { get; init; }
}

public sealed class MediaGenreFacet
{
    public string Name { get; init; } = string.Empty;

    public int Count { get; init; }
}

public sealed class MediaTagFacet
{
    public string Name { get; init; } = string.Empty;

    public int Count { get; init; }
}

public enum MediaDetailKind
{
    MusicAlbum = 13,
    Unknown = 0,
    Video = 100,
    Movie = 102,
    MovieSeries = 103,
    TvEpisode = 104,
    TvSeason = 105,
    TvSeries = 106,
    MusicVideo = 108
}

public enum MediaArtworkKind
{
    Poster = 0,
    Backdrop = 1,
    Thumbnail = 2,
    Logo = 3,
    Banner = 4
}

public enum MediaCreditRole
{
    Unknown = 0,
    Actor,
    Director,
    Composer,
    Writer,
    GuestStar,
    Producer,
    Creator,
    Conductor,
    Lyricist,
    Arranger,
    Engineer,
    Mixer,
    Remixer,
    Artist,
    AlbumArtist,
    Author,
    Illustrator,
    Penciller,
    Inker,
    Colorist,
    Letterer,
    CoverArtist,
    Editor,
    Translator,
    Narrator,
    Performer
}

public sealed class MediaArtwork
{
    public MediaArtworkKind Kind { get; init; }

    public int Index { get; init; }

    public string Path { get; init; } = string.Empty;
}

public sealed class MediaCredit
{
    public Guid PersonId { get; init; }

    public string Name { get; init; } = string.Empty;

    public MediaCreditRole Role { get; init; }

    public string? RoleName { get; init; }

    public string? CreditedAs { get; init; }
    public string DisplayName => string.IsNullOrWhiteSpace(CreditedAs) ? Name : CreditedAs;

    public int SortOrder { get; init; }

    public string? ImagePath { get; init; }
}

public sealed class MediaRating
{
    public string Source { get; init; } = string.Empty;

    public double? Value { get; init; }
}

/// <summary>A persisted external identity that can be safely rendered as a link.</summary>
public sealed class MediaExternalId
{
    public string? ResourceType { get; init; }

    public string ProviderKey { get; init; } = string.Empty;

    public string Value { get; init; } = string.Empty;

    public string? CanonicalUri { get; init; }

    public bool IsPrimary { get; init; }
}

public sealed class MediaItemDetail
{
    public bool IsPrimaryCategoryUserSelected { get; init; }
    public string? PrimaryCategory { get; init; }
    public string? ContentForm { get; init; }

    public Guid Id { get; init; }

    public long Revision { get; init; }

    public Guid? PlaybackPartId { get; init; }

    public MediaDetailKind DetailKind { get; init; }

    public MediaLibraryItemKind Kind { get; init; }

    public MediaLibraryCategory Category { get; init; }

    public string Name { get; init; } = string.Empty;

    public string? OriginalTitle { get; init; }

    /// <summary>Series title shown above an individual episode title.</summary>
    public string? SeriesName { get; init; }

    public string? Overview { get; init; }

    public string? Tagline { get; init; }

    public string? OfficialRating { get; init; }

    public int? ProductionYear { get; init; }

    public DateOnly? PremiereDate { get; init; }

    public int? IndexNumber { get; init; }

    public int? ParentIndexNumber { get; init; }

    public string Path { get; init; } = string.Empty;

    public Guid? PreferredFileId { get; init; }

    public IReadOnlyList<MediaFileSummary> Files { get; init; } = [];

    public string? ContainerFormat { get; init; }

    public long? FileSize { get; init; }

    public TimeSpan? Duration { get; init; }

    public int? Width { get; init; }

    public int? Height { get; init; }

    public Guid? CollectionId { get; init; }

    public Guid? SeasonId { get; init; }

    public IReadOnlyList<Guid> LibraryIds { get; init; } = [];

    public Guid? LibraryId { get; init; }

    public Guid? RootId { get; init; }

    public MediaAvailability Availability { get; init; }

    public IReadOnlyList<string> GenreNames { get; init; } = [];

    public IReadOnlyList<string> TagNames { get; init; } = [];

    public IReadOnlyList<string> StudioNames { get; init; } = [];

    public IReadOnlyList<MediaStudioCredit> Studios { get; init; } = [];

    public IReadOnlyList<MediaCredit> People { get; init; } = [];
    public IReadOnlyList<MediaCreditGroup> CreditGroups => MediaCreditPresentation.Group(People);

    public IReadOnlyList<MediaRating> Ratings { get; init; } = [];

    public IReadOnlyList<MediaExternalId> ExternalIds { get; init; } = [];

    public IReadOnlyList<MediaRelatedVideoSummary> RelatedVideos { get; init; } = [];

    public MediaRelatedVideoOwnerSummary? RelatedVideoOwner { get; init; }

    public IReadOnlyList<MediaArtwork> Artwork { get; init; } = [];

    public IReadOnlyList<MediaStreamProbeResult> Streams { get; init; } = [];

    public bool IsFavorite { get; init; }

    public int UserRating { get; init; }

    public TimeSpan? PlaybackPosition { get; init; }

    public int PlayCount { get; init; }

    public DateTimeOffset DateCreated { get; init; }

    public DateTimeOffset? MetadataRefreshedAt { get; init; }

    public DateTimeOffset? LastModified { get; init; }

    public MediaIdentificationStatus IdentificationStatus { get; init; }

    public MediaMetadataStatus MetadataStatus { get; init; }

    public MediaOrganizationStatus OrganizationStatus { get; init; }
}

public sealed class MediaFileSummary
{
    public MediaLibraryItemKind MediaClass { get; init; }
    public IReadOnlyList<MediaFileRole> Roles { get; init; } = [];
    public Guid? AttachmentLinkId { get; init; }
    public Guid? VersionId { get; init; }

    public Guid? VersionPartId { get; init; }
    public Guid Id { get; init; }

    public Guid? MediaItemId { get; init; }

    public Guid? OwnerFileId { get; init; }

    public MediaFileRole Role { get; init; }

    public string Path { get; init; } = string.Empty;

    public string FileName { get; init; } = string.Empty;

    public string? Container { get; init; }

    public long? FileSize { get; init; }

    public DateTimeOffset? LastModified { get; init; }

    public MediaAvailability Availability { get; init; }

    public MediaFileProbeStatus ProbeStatus { get; init; }

    public DateTimeOffset? LastProbeAt { get; init; }

    public string? ProbeError { get; init; }

    public string? ProbeErrorCode { get; init; }

    public string? ProbeEvidenceJson { get; init; }

    public string? VersionLabel { get; init; }

    public string? EditionName { get; init; }

    public int? PartIndex { get; init; }

    public MediaFileAssociationSource? AssociationSource { get; init; }

    public MediaOrganizationConfidence? AssociationConfidence { get; init; }

    public bool IsPreferred { get; init; }

    public TimeSpan? PlaybackPosition { get; init; }

    public int PlayCount { get; init; }

    public DateTimeOffset? LastPlayedAt { get; init; }

    public DateTimeOffset? LastOpenedAt { get; init; }

    public IReadOnlyList<MediaStreamProbeResult> Streams { get; init; } = [];
}

public enum MediaRelatedVideoKind
{
    Trailer = 0,
    Teaser = 1,
    Featurette = 2,
    BehindTheScenes = 3,
    Interview = 4,
    DeletedScene = 5,
    Clip = 6,
    Other = 100
}

public sealed class MediaRelatedVideoSummary
{
    public Guid VideoItemId { get; init; }
    public string Name { get; init; } = string.Empty;
    public MediaRelatedVideoKind Kind { get; init; }
    public int SortOrder { get; init; }
    public string? ThumbnailPath { get; init; }
    public TimeSpan? Duration { get; init; }
    public Guid? PreferredFileId { get; init; }
    public bool IsFavorite { get; init; }
    public IReadOnlyList<MediaFileSummary> Files { get; init; } = [];
}

public sealed class MediaRelatedVideoOwnerSummary
{
    public Guid OwnerItemId { get; init; }
    public string Name { get; init; } = string.Empty;
    public MediaDetailKind DetailKind { get; init; }
    public MediaRelatedVideoKind Kind { get; init; }
}

public enum MediaFileRole
{
    Playable = 0,
    Subtitle = 1,
    Lyrics = 2,
    Metadata = 3,
    Artwork = 4,
    Other = 5
}

public sealed class MediaFileAttachment
{
    public Guid AttachmentLinkId { get; init; }
    public Guid Id { get; init; }

    public Guid OwnerFileId { get; init; }

    public MediaFileRole Role { get; init; }

    public string Path { get; init; } = string.Empty;

    public long? FileSize { get; init; }

    public DateTimeOffset? LastModified { get; init; }

    public MediaAvailability Availability { get; init; }
}

public enum MediaFileProbeStatus
{
    Unknown = 0,
    Pending = 1,
    Succeeded = 2,
    Failed = 3,
    Unsupported = 4
}

public enum MediaFileAssociationSource
{
    SystemDefault = 0,
    Scan = 1,
    ExternalId = 2,
    User = 3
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

public enum MediaIdentificationStatus
{
    Provisional = 0,
    Identified = 1,
    Independent = 2,
    NeedsAttention = 3
}

public enum MediaMetadataStatus
{
    NotStarted = 0,
    Refreshing = 1,
    Ready = 2,
    Failed = 3
}

public enum MediaOrganizationStatus
{
    Unresolved = 0,
    Resolved = 1,
    NeedsAttention = 2,
    UserResolved = 3
}

public sealed class MediaFileSearchQuery
{
    public Guid? LibraryId { get; init; }

    /// <summary>Missing, unreadable or unlinked files: the management window's 需处理 filter.</summary>
    public bool NeedsAttention { get; init; }

    /// <summary>Only files in this state; when null, excluded files are left out.</summary>
    public MediaAvailability? Availability { get; init; }

    public string? SearchText { get; init; }

    public bool OnlyUnassigned { get; init; }

    public MediaFileProbeStatus? ProbeStatus { get; init; }

    public string? Cursor { get; init; }

    public int Take { get; init; } = 60;
}

public sealed class MediaFileDiscovery
{
    public Guid? LibraryId { get; init; }

    public Guid? RootId { get; init; }

    public string Path { get; init; } = string.Empty;

    public string? FileIdentity { get; init; }

    public long? FileSize { get; init; }

    public DateTimeOffset? FileCreatedAt { get; init; }

    public DateTimeOffset? FileModifiedAt { get; init; }

    public Guid? ScanId { get; init; }
}

public sealed class MediaImportRequest
{
    public Guid? ExistingAlbumId { get; init; }
    public Guid? NewAlbumDraftId { get; init; }
    public string? NewAlbumName { get; init; }

    public required MediaItemDraft Media { get; init; }

    public required MediaFileProbeResult File { get; init; }

    public IReadOnlyList<MediaArtworkFileProbeResult> ArtworkFiles { get; init; } = [];
}

public sealed class MediaItemDraft
{
    public string? PrimaryCategory { get; init; }
    public string? ContentForm { get; init; }

    public string Name { get; init; } = string.Empty;

    public DateTimeOffset DateCreated { get; init; } = DateTimeOffset.UtcNow;

    public MediaLibraryItemKind Kind { get; init; }

    public MediaLibraryCategory Category { get; init; }

    public string? Artist { get; init; }

    public string? Album { get; init; }
}

public sealed class MediaArtworkFileProbeResult
{
    public bool IsDerived { get; init; }
    public string Path { get; init; } = string.Empty;

    public MediaArtworkKind Kind { get; init; } = MediaArtworkKind.Thumbnail;

    public int Index { get; init; }
}

public sealed class MediaFileProbeResult
{

    public string Path { get; init; } = string.Empty;

    public IReadOnlyList<MediaAttachmentFileProbeResult> Attachments { get; init; } = [];

    public string Extension { get; init; } = string.Empty;

    public string? ContainerFormat { get; init; }

    public long? FileSize { get; init; }

    public DateTimeOffset? FileCreatedAt { get; init; }

    public DateTimeOffset? LastModified { get; init; }

    public TimeSpan? Duration { get; init; }

    public int? Width { get; init; }

    public int? Height { get; init; }

    public IReadOnlyList<MediaStreamProbeResult> Streams { get; init; } = [];
}

public sealed class MediaAttachmentFileProbeResult
{
    public string Path { get; init; } = string.Empty;

    public MediaFileRole Role { get; init; } = MediaFileRole.Other;

    public long? FileSize { get; init; }

    public DateTimeOffset? FileCreatedAt { get; init; }

    public DateTimeOffset? LastModified { get; init; }

    public string? Hash { get; init; }
}

public sealed class MediaStreamProbeResult
{
    public MediaLibraryStreamKind Kind { get; init; }

    public int StreamIndex { get; init; }

    public TimeSpan? Duration { get; init; }

    public string? Codec { get; init; }

    public string? CodecProfile { get; init; }

    public string? Language { get; init; }

    public long? BitRate { get; init; }

    public bool IsDefault { get; init; }

    public bool IsForced { get; init; }

    public string? Title { get; init; }

    public int? Width { get; init; }

    public int? Height { get; init; }

    public double? FrameRate { get; init; }

    public string? PixelFormat { get; init; }

    public int? Rotation { get; init; }

    public int? Channels { get; init; }

    public string? ChannelLayout { get; init; }

    public int? SampleRate { get; init; }

    public int? BitDepth { get; init; }
}

public sealed class MediaLibraryImportResult
{
    public required IReadOnlyList<MediaLibraryItem> AddedItems { get; init; }

    public int SkippedDuplicateCount { get; init; }
}

public sealed class MediaCategorySummary
{
    public MediaLibraryCategory Category { get; init; }

    public int ItemCount { get; init; }

    public IReadOnlyList<string> ThumbnailPaths { get; init; } = [];
}

public sealed class MediaCategoryAssignment
{
    public Guid ItemId { get; init; }

    public MediaLibraryCategory Category { get; init; }
}

public sealed class MediaFileProbeUpdate
{
    public required ProbeTargetConfirmation OriginalConfirmation { get; init; }
    public Guid MediaItemId { get; init; }

    public required MediaFileProbeResult ProbeResult { get; init; }
}

public sealed class PlaylistSummary
{
    public long Revision { get; init; }
    public Guid Id { get; init; }

    public string Name { get; init; } = string.Empty;

    public string? Description { get; init; }

    public int ItemCount { get; init; }

    public int AudioItemCount { get; init; }

    public IReadOnlyList<string> ThumbnailPaths { get; init; } = [];

    public DateTimeOffset DateCreated { get; init; }

    public DateTimeOffset? DateLastSaved { get; init; }

    /// <summary>
    /// Playlists are listed under the family most of their items belong to; an empty
    /// playlist has no family yet and is listed under both.
    /// </summary>
    public bool BelongsTo(MediaLibraryItemKind family) => ItemCount == 0 ||
        (family == MediaLibraryItemKind.Audio) == (AudioItemCount * 2 > ItemCount);
}

public sealed class PlaylistDetail
{
    public long Revision { get; init; }
    public Guid Id { get; init; }

    public string Name { get; init; } = string.Empty;

    public string? Description { get; init; }

    public DateTimeOffset DateCreated { get; init; }

    public DateTimeOffset? DateLastSaved { get; init; }

    public IReadOnlyList<PlaylistMediaItem> Items { get; init; } = [];
}

public sealed class PlaylistMediaItem
{
    public Guid? VersionId { get; init; }
    public Guid? VersionPartId { get; init; }
    public string? PrimaryCategory { get; init; }
    public string? ContentForm { get; init; }
    public Guid PlaylistItemId { get; init; }

    public Guid MediaId { get; init; }

    public string Title { get; init; } = string.Empty;

    public string Path { get; init; } = string.Empty;

    public IReadOnlyList<MediaFileAttachment> Attachments { get; init; } = [];

    public MediaLibraryItemKind Kind { get; init; }

    public TimeSpan? Duration { get; init; }

    public string? Artist { get; init; }

    public string? Album { get; init; }

    public string? ThumbnailPath { get; init; }

    public TimeSpan? PlaybackPosition { get; init; }

    public int SortOrder { get; init; }

    public DateTimeOffset DateAdded { get; init; }

    public string? Note { get; init; }
}

public sealed class PlaylistItemsAddResult
{
    public long Revision { get; init; }

    public int AddedCount { get; init; }

    public int DuplicateCount { get; init; }

    public int MissingCount { get; init; }
}

public sealed class KoukeiSchemaStatus
{
    public required IReadOnlyList<string> MissingTables { get; init; }

    public required IReadOnlyList<string> MissingIndexes { get; init; }

    public required IReadOnlyList<string> MissingUniqueIndexes { get; init; }

    public IReadOnlyList<string> InvalidDefinitions { get; init; } = [];

    public bool IsValid => MissingTables.Count == 0 &&
        MissingIndexes.Count == 0 &&
        MissingUniqueIndexes.Count == 0 && InvalidDefinitions.Count == 0;
}

