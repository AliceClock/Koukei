using Koukei.Application.Models;

namespace Koukei.Application.Services;

public interface IMediaOrganizationSuggestionQueueBus
{
    Task<MediaOrganizationSuggestionTaskResult> EnqueueAsync(
        MediaOrganizationSuggestionTrigger trigger,
        IReadOnlyCollection<Guid> itemIds,
        CancellationToken cancellationToken = default);

    Task<MediaOrganizationSuggestionQueueWorkItem?> ClaimNextAsync(
        CancellationToken cancellationToken = default);

    Task CompleteAsync(
        Guid taskId,
        MediaOrganizationSuggestionTaskStatus status,
        string? errorMessage = null,
        CancellationToken cancellationToken = default);
}

