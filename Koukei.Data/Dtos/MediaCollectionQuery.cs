using Koukei.Data.Enums;

namespace Koukei.Data.Dtos;

public sealed class MediaCollectionQuery
{
    public MediaItemKind Kind { get; init; }

    public Guid? ParentCollectionId { get; init; }

    public Guid? LibraryId { get; init; }

    public bool OnlyUnmanaged { get; init; }

    public bool OnlyFavorite { get; init; }

    public string? GenreName { get; init; }

    public string? TagName { get; init; }

    public IReadOnlyCollection<string>? TagNames { get; init; }

    public string? NameInitial { get; init; }

    public string? SearchText { get; init; }

    public MediaLibrarySortField SortField { get; init; } = MediaLibrarySortField.SortName;

    public SortDirection SortDirection { get; init; } = SortDirection.Ascending;

    public string? Cursor { get; init; }

    public int Take { get; init; } = 60;
}
