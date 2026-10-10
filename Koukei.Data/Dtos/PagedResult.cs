namespace Koukei.Data.Dtos;

public sealed class PagedResult<T>
{
    public string? NextCursor { get; init; }
    public required IReadOnlyList<T> Items { get; init; }

    public int TotalCount { get; init; }

    public int Skip { get; init; }

    public int Take { get; init; }
}
