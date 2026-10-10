namespace Koukei.Data.Dtos;

public sealed class PlaylistItemsAddResult
{
    public long Revision { get; init; }

    public int AddedCount { get; init; }

    public int DuplicateCount { get; init; }

    public int MissingCount { get; init; }
}
