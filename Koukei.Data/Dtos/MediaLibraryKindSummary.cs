using Koukei.Data.Enums;

namespace Koukei.Data.Dtos;

public sealed class MediaLibraryKindSummary
{
    public MediaItemKind Kind { get; init; }

    public int ItemCount { get; init; }

    public IReadOnlyList<string> ThumbnailPaths { get; init; } = [];
}
