using Koukei.Data.Enums;

namespace Koukei.Data.Dtos;

public enum MediaRelatedVideoScope
{
    All = 0,
    UnrelatedOnly = 1,
    RelatedOnly = 2
}

public sealed class MediaLibraryQuery
{
    public string? Cursor { get; set; }
    public string? SearchText { get; set; }

    public MediaItemKind? Kind { get; set; }

    public IReadOnlyCollection<MediaItemKind>? Kinds { get; set; }

    public Guid? ParentId { get; set; }

    public Guid? RootAncestorId { get; set; }

    public SourceType? SourceType { get; set; }

    public Guid? LibraryId { get; set; }

    public Guid? RootId { get; set; }

    public MediaItemAvailability? Availability { get; set; }

    public bool OnlyUnmanaged { get; set; }

    public bool OnlyManaged { get; set; }

    public bool TopLevelOnly { get; set; }

    public bool OnlyFavorite { get; set; }

    public string? GenreName { get; set; }

    public string? TagName { get; set; }

    public IReadOnlyCollection<string>? TagNames { get; set; }

    public string? NameInitial { get; set; }

    /// <summary>Controls whether videos assigned as trailers or extras are returned.</summary>
    public MediaRelatedVideoScope RelatedVideoScope { get; set; } = MediaRelatedVideoScope.All;

    public bool IncludeLocked { get; set; } = true;

    public MediaLibrarySortField SortField { get; set; } = MediaLibrarySortField.DateCreated;

    public SortDirection SortDirection { get; set; } = SortDirection.Descending;


    public int Take { get; set; } = 100;
}
