using Koukei.Data.Enums;

namespace Koukei.Data.Dtos;

public sealed class MediaLibraryKindAssignment
{
    public Guid ItemId { get; init; }

    public MediaItemKind Kind { get; init; }
}
