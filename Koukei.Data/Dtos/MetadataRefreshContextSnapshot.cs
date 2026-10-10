using Koukei.Data.Enums;

namespace Koukei.Data.Dtos;

internal sealed record MetadataRefreshContextSnapshot(Guid ItemId, MediaItemKind ItemKind, IReadOnlyList<Guid> LibraryIds)
{
    public Guid? LibraryId => LibraryIds.Count == 1 ? LibraryIds[0] : null;
}
