using Koukei.Data.Enums;

namespace Koukei.Data.Entities;

public sealed class MediaOrganizationSuggestionTaskItem
{
    public Guid MediaOrganizationSuggestionTaskId { get; set; }

    public MediaOrganizationSuggestionTask Task { get; set; } = null!;

    public Guid ItemId { get; set; }

    public MediaItem Item { get; set; } = null!;

    public MediaOrganizationSuggestionItemStatus Status { get; set; } =
        MediaOrganizationSuggestionItemStatus.Pending;

    public string? ErrorMessage { get; set; }

    public DateTimeOffset? DateModified { get; set; }
}
