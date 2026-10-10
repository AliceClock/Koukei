using Koukei.Data.Enums;

namespace Koukei.Data.Dtos;

internal sealed class MetadataRefreshJobDetailSnapshot
{
    public Guid Id { get; init; }
    public Guid? MediaLibraryId { get; init; }
    public MetadataRefreshTrigger Trigger { get; init; }
    public MetadataRefreshMode Mode { get; init; }
    public MetadataRefreshJobStatus Status { get; init; }
    public string? PreferredLanguage { get; init; }
    public string? Region { get; init; }
    public int TotalItems { get; init; }
    public int CompletedItems { get; init; }
    public int FailedItems { get; init; }
    public int AmbiguousItems { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? StartedAt { get; init; }
    public DateTimeOffset? CompletedAt { get; init; }
    public DateTimeOffset? CancellationRequestedAt { get; init; }
    public string? ErrorMessage { get; init; }
    public IReadOnlyList<MetadataRefreshJobItemSnapshot> Items { get; set; } = [];
}

internal sealed record MetadataRefreshJobItemSnapshot(
    Guid Id, Guid MetadataRefreshJobId, Guid ItemId, string ItemName,
    MetadataRefreshItemStatus Status, string? ProviderKey, string? ExternalId,
    double? CandidateScore, string? ChangeSummaryJson, string? ErrorMessage,
    DateTimeOffset? StartedAt, DateTimeOffset? CompletedAt);
