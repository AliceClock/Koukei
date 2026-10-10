namespace Koukei.Application.Models;

public enum MediaCollectionKind
{
    Unknown = 0,
    MusicAlbum = 13,
    AudioBookSeries = 15,
    Radio = 17,
    MovieSeries = 103,
    TvSeason = 105,
    TvSeries = 106
}

public enum MediaCollectionMemberKind
{
    Unknown = 0,
    Music = 12,
    AudioBook = 14,
    RadioEpisode = 16,
    Movie = 102,
    TvEpisode = 104,
    TvSeason = 105
}

public sealed class MediaCollectionAssignment
{
    public IReadOnlyDictionary<Guid, long> ExpectedRevisions { get; init; } = new Dictionary<Guid, long>();

    public MediaCollectionKind CollectionKind { get; init; }

    public MediaCollectionMemberKind MemberKind { get; init; }

    public IReadOnlyCollection<Guid> ItemIds { get; init; } = [];

    public bool RemoveFromCollection { get; init; }

    public Guid? ExistingCollectionId { get; init; }

    public string? NewCollectionName { get; init; }

    public Guid? ExistingSeasonId { get; init; }

    public string? NewSeasonName { get; init; }

    public int? NewSeasonIndexNumber { get; init; }
}

public sealed class MediaCollectionAssignmentResult
{
    public int AffectedCount { get; init; }

    public Guid? CollectionId { get; init; }

    public Guid? SeasonId { get; init; }
}

public sealed class MediaCollectionQuery
{
    public MediaCollectionKind Kind { get; init; }

    public Guid? ParentCollectionId { get; init; }

    /// <summary>
    /// Limits results to structures containing at least one member from this
    /// logical media library.
    /// </summary>
    public Guid? LibraryId { get; init; }

    /// <summary>
    /// Limits results to structures containing at least one unmanaged member.
    /// Cannot be combined with <see cref="LibraryId"/>.
    /// </summary>
    public bool OnlyUnmanaged { get; init; }

    public bool OnlyFavorite { get; init; }

    public string? GenreName { get; init; }

    public string? TagName { get; init; }

    public IReadOnlyCollection<string> TagNames { get; init; } = [];

    /// <summary>ASCII initial A-Z, or # for non-ASCII-letter titles.</summary>
    public string? NameInitial { get; init; }

    public string? SearchText { get; init; }

    public MediaLibrarySortField SortField { get; init; } = MediaLibrarySortField.SortName;

    public SortDirection SortDirection { get; init; } = SortDirection.Ascending;

    public string? Cursor { get; init; }

    public int Take { get; init; } = 60;
}

public sealed class MediaCollectionItemsQuery
{
    public Guid CollectionId { get; init; }

    /// <summary>
    /// For a TV series, returns only episodes that are not assigned to a season.
    /// </summary>
    public bool DirectMembersOnly { get; init; }

    public string? SearchText { get; init; }

    public string? Cursor { get; init; }

    public int Take { get; init; } = 100;
}

public sealed class MediaCollectionSummary
{
    public long Revision { get; init; }

    public Guid Id { get; init; }

    public MediaCollectionKind Kind { get; init; }

    public string Name { get; init; } = string.Empty;

    public IReadOnlyList<string> Artists { get; init; } = [];

    public TimeSpan? TotalDuration { get; init; }

    public string? Overview { get; init; }

    public Guid? ParentCollectionId { get; init; }

    public int? IndexNumber { get; init; }

    public int ItemCount { get; init; }

    public int ChildCollectionCount { get; init; }

    public int PlayedItemCount { get; init; }

    public int UnplayedItemCount { get; init; }

    public bool IsFavorite { get; init; }

    public int? ProductionYear { get; init; }

    public IReadOnlyList<string> ThumbnailPaths { get; init; } = [];

    public string? PosterPath { get; init; }

    public string? BackdropPath { get; init; }

    public string? BannerPath { get; init; }

    public DateTimeOffset DateCreated { get; init; }

    public DateTimeOffset? DateLastSaved { get; init; }
}

public sealed class MediaCollectionDetail
{
    public int? MaximumSeasonNumber { get; init; }
    public Guid Id { get; init; }
    public long Revision { get; init; }

    public MediaCollectionKind Kind { get; init; }

    public string Name { get; init; } = string.Empty;

    public IReadOnlyList<string> Artists { get; init; } = [];

    public TimeSpan? TotalDuration { get; init; }

    public int? ProductionYear { get; init; }

    public bool IsFavorite { get; init; }

    public string? Overview { get; init; }

    public Guid? ParentCollectionId { get; init; }

    public int? IndexNumber { get; init; }

    public int ItemCount { get; init; }

    public int ChildCollectionCount { get; init; }

    public IReadOnlyList<string> ThumbnailPaths { get; init; } = [];

    public string? PosterPath { get; init; }

    public string? BackdropPath { get; init; }

    public string? BannerPath { get; init; }

    public IReadOnlyList<string> GenreNames { get; init; } = [];

    public IReadOnlyList<string> TagNames { get; init; } = [];

    public DateTimeOffset DateCreated { get; init; }

    public DateTimeOffset? DateLastSaved { get; init; }
}
