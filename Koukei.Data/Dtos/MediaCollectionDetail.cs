using Koukei.Data.Enums;

namespace Koukei.Data.Dtos;

public sealed class MediaCollectionDetail
{
    public Guid Id { get; init; }

    public long Revision { get; init; }

    public MediaItemKind Kind { get; init; }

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
    public int? MaximumSeasonNumber { get; init; }

    public IReadOnlyList<string> ThumbnailPaths { get; init; } = [];

    public string? PosterPath { get; init; }

    public string? BackdropPath { get; init; }

    public string? BannerPath { get; init; }

    public IReadOnlyList<string> GenreNames { get; init; } = [];

    public IReadOnlyList<string> TagNames { get; init; } = [];

    public DateTimeOffset DateCreated { get; init; }

    public DateTimeOffset? DateLastSaved { get; init; }
}
