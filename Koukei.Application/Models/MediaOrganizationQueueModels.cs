namespace Koukei.Application.Models;

public sealed class MediaOrganizationSuggestionQueueWorkItem
{
    public Guid TaskId { get; init; }

    public MediaOrganizationSuggestionTrigger Trigger { get; init; }

    public IReadOnlyList<Guid> ItemIds { get; init; } = [];
}

