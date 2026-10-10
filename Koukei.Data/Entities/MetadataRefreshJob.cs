using Koukei.Data.Enums;

namespace Koukei.Data.Entities;

public sealed class MetadataRefreshJob
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid? MediaLibraryId { get; set; }

    public MediaLibrary? MediaLibrary { get; set; }

    public MetadataRefreshTrigger Trigger { get; set; }

    public MetadataRefreshMode Mode { get; set; }

    public MetadataRefreshJobStatus Status { get; set; } = MetadataRefreshJobStatus.Pending;

    public string? PreferredLanguage { get; set; }

    public string? Region { get; set; }

    public int TotalItems { get; set; }

    public int CompletedItems { get; set; }

    public int FailedItems { get; set; }

    public int AmbiguousItems { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? StartedAt { get; set; }

    public DateTimeOffset? CompletedAt { get; set; }

    public DateTimeOffset? CancellationRequestedAt { get; set; }

    public string? ErrorMessage { get; set; }

    public ICollection<MetadataRefreshJobItem> Items { get; set; } = [];
}
