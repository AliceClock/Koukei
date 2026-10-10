using Koukei.Data.Enums;

namespace Koukei.Data.Dtos;

internal sealed record MetadataRefreshJobCard(Guid Id, Guid? MediaLibraryId, MetadataRefreshJobStatus Status,
    int TotalItems, int CompletedItems, int AmbiguousItems, int FailedItems,
    DateTimeOffset CreatedAt, DateTimeOffset? CompletedAt, string? ErrorMessage);
