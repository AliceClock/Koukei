using Koukei.Application.Models;
using Koukei.Data.Services;
using DataEnums = Koukei.Data.Enums;

namespace Koukei.Application.Services;

internal sealed class MediaOrganizationSuggestionQueueBus(
    MediaOrganizationSuggestionTaskQueue queue)
    : IMediaOrganizationSuggestionQueueBus
{
    public async Task<MediaOrganizationSuggestionTaskResult> EnqueueAsync(
        MediaOrganizationSuggestionTrigger trigger,
        IReadOnlyCollection<Guid> itemIds,
        CancellationToken cancellationToken = default)
    {
        var result = await queue.EnqueueAsync(
            (DataEnums.MediaOrganizationSuggestionTrigger)(int)trigger,
            itemIds,
            cancellationToken).ConfigureAwait(false);
        return new MediaOrganizationSuggestionTaskResult
        {
            TaskId = result.TaskId,
            Status = (MediaOrganizationSuggestionTaskStatus)(int)result.Status,
            ProcessedCount = result.ProcessedCount,
            FailedCount = result.FailedCount
        };
    }

    public async Task<MediaOrganizationSuggestionQueueWorkItem?> ClaimNextAsync(
        CancellationToken cancellationToken = default)
    {
        var work = await queue.ClaimNextAsync(cancellationToken).ConfigureAwait(false);
        return work is null
            ? null
            : new MediaOrganizationSuggestionQueueWorkItem
            {
                TaskId = work.TaskId,
                Trigger = (MediaOrganizationSuggestionTrigger)(int)work.Trigger,
                ItemIds = work.ItemIds
            };
    }

    public Task CompleteAsync(
        Guid taskId,
        MediaOrganizationSuggestionTaskStatus status,
        string? errorMessage = null,
        CancellationToken cancellationToken = default) => queue.CompleteAsync(
            taskId,
            (DataEnums.MediaOrganizationSuggestionTaskStatus)(int)status,
            errorMessage,
            cancellationToken);
}
