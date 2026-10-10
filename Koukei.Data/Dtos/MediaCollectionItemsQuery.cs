namespace Koukei.Data.Dtos;

public sealed class MediaCollectionItemsQuery
{
    public Guid CollectionId { get; init; }

    public bool DirectMembersOnly { get; init; }

    public string? SearchText { get; init; }

    public string? Cursor { get; init; }

    public int Take { get; init; } = 100;
}
