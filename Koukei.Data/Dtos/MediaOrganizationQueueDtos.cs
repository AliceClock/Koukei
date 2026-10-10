using Koukei.Data.Enums;

namespace Koukei.Data.Dtos;

public sealed class MediaOrganizationSuggestionQueueWorkItem
{
    public Guid TaskId { get; init; }

    public MediaOrganizationSuggestionTrigger Trigger { get; init; }

    public IReadOnlyList<Guid> ItemIds { get; init; } = [];
}

