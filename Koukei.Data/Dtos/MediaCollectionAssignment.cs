using Koukei.Data.Enums;

namespace Koukei.Data.Dtos;

public sealed class MediaCollectionAssignment
{
    public IReadOnlyDictionary<Guid, long> ExpectedRevisions { get; init; } = new Dictionary<Guid, long>();

    public MediaItemKind CollectionKind { get; init; }

    public MediaItemKind MemberKind { get; init; }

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
