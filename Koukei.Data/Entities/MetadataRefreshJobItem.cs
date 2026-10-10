using Koukei.Data.Enums;

namespace Koukei.Data.Entities;

public sealed class MetadataRefreshJobItem
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid MetadataRefreshJobId { get; set; }

    public MetadataRefreshJob MetadataRefreshJob { get; set; } = null!;

    public Guid ItemId { get; set; }

    public MediaItem Item { get; set; } = null!;

    public MetadataRefreshItemStatus Status { get; set; } = MetadataRefreshItemStatus.Pending;

    public string? ProviderKey { get; set; }

    public string? ExternalId { get; set; }

    public double? CandidateScore { get; set; }

    public string? ChangeSummaryJson { get; set; }

    public string? ErrorMessage { get; set; }

    public DateTimeOffset? StartedAt { get; set; }

    public DateTimeOffset? CompletedAt { get; set; }
}
