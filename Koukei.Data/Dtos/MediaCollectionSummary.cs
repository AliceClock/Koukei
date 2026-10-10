using Koukei.Data.Enums;

namespace Koukei.Data.Dtos;

public sealed class MediaCollectionSummary
{
    public long Revision { get; init; }

    public Guid Id { get; init; }

    public MediaItemKind Kind { get; init; }

    public string Name { get; init; } = string.Empty;

    public IReadOnlyList<string> Artists { get; init; } = [];

    public TimeSpan? TotalDuration { get; init; }

    public string? Overview { get; init; }

    public Guid? ParentCollectionId { get; init; }

    public int? IndexNumber { get; init; }

    public int ItemCount { get; init; }

    public int ChildCollectionCount { get; init; }

    /// <summary>
    /// Number of direct playable members that have been completed at least once.
    /// </summary>
    public int PlayedItemCount { get; init; }

    /// <summary>
    /// Number of direct playable members that have not yet been completed.
    /// </summary>
    public int UnplayedItemCount { get; init; }

    /// <summary>
    /// Gets whether the collection itself is in the user's favorites.
    /// </summary>
    public bool IsFavorite { get; init; }

    public int? ProductionYear { get; init; }

    public IReadOnlyList<string> ThumbnailPaths { get; init; } = [];

    public string? PosterPath { get; init; }

    public string? BackdropPath { get; init; }

    public string? BannerPath { get; init; }

    public DateTimeOffset DateCreated { get; init; }

    public DateTimeOffset? DateLastSaved { get; init; }
}
