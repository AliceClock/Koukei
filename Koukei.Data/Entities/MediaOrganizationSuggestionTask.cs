using Koukei.Data.Enums;

namespace Koukei.Data.Entities;

public sealed class MediaOrganizationSuggestionTask
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public MediaOrganizationSuggestionTrigger Trigger { get; set; }

    public MediaOrganizationSuggestionTaskStatus Status { get; set; } =
        MediaOrganizationSuggestionTaskStatus.Pending;

    public DateTimeOffset DateCreated { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? StartedAt { get; set; }

    public DateTimeOffset? CompletedAt { get; set; }

    public int ProcessedCount { get; set; }

    public int FailedCount { get; set; }

    public string? ErrorMessage { get; set; }

    public ICollection<MediaOrganizationSuggestionTaskItem> Items { get; set; } = [];
}
