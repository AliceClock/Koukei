using Koukei.Application.Models;
using Koukei.Data.Dtos;
using Koukei.Data.Services;
using DataEnums = Koukei.Data.Enums;

namespace Koukei.Application.Services;

internal sealed class MetadataRefreshWorkflowBus(MetadataStore store)
    : IMetadataRefreshWorkflowBus
{
    public Task<IReadOnlyList<Guid>> ResolveItemIdsAsync(
        Guid? libraryId,
        Guid? collectionId,
        bool includeChildren,
        CancellationToken cancellationToken = default) =>
        store.ResolveRefreshItemIdsAsync(
            libraryId,
            collectionId,
            includeChildren,
            cancellationToken);

    public async Task<MetadataRefreshItemContext?> GetItemContextAsync(
        Guid itemId,
        CancellationToken cancellationToken = default)
    {
        return (await GetItemContextsAsync([itemId], cancellationToken).ConfigureAwait(false)).SingleOrDefault();
    }

    public async Task<IReadOnlyList<MetadataRefreshItemContext>> GetItemContextsAsync(
        IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken = default)
    {
        var snapshots = await store.GetRefreshContextsAsync(itemIds, cancellationToken).ConfigureAwait(false);
        return snapshots.Select(snapshot => new MetadataRefreshItemContext
            {
                ItemId = snapshot.ItemId,
                LibraryId = snapshot.LibraryId,
                LibraryIds = snapshot.LibraryIds,
                Kind = MetadataBusMapper.ToBusKind(snapshot.ItemKind)
            }).ToArray();
    }

    public async Task<Guid> CreateJobAsync(
        MetadataRefreshExecutionCreate request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var job = await store.CreateRefreshJobAsync(
            new MetadataRefreshJobCreate(
                request.LibraryId,
                ToDataTrigger(request.Trigger),
                ToDataMode(request.Mode),
                request.ItemIds,
                request.Language,
                request.Region),
            cancellationToken).ConfigureAwait(false);
        return job.Id;
    }

    public async Task<MetadataRefreshExecutionJob?> GetJobAsync(
        Guid jobId,
        CancellationToken cancellationToken = default)
    {
        var job = await store.GetRefreshJobAsync(jobId, cancellationToken).ConfigureAwait(false);
        return job is null
            ? null
            : new MetadataRefreshExecutionJob
            {
                Id = job.Id,
                MediaLibraryId = job.MediaLibraryId,
                Trigger = ToBusTrigger(job.Trigger),
                Status = ToBusStatus(job.Status),
                Items = job.Items.Select(item => new MetadataRefreshExecutionJobItem
                {
                    OutcomeCode = MetadataScraperBus.ReadOutcomeCode(item.ChangeSummaryJson),
                    ItemId = item.ItemId,
                    Status = ToBusStatus(item.Status),
                    ProviderKey = item.ProviderKey,
                    ExternalId = item.ExternalId,
                    MatchScore = item.CandidateScore,
                    Error = item.ErrorMessage
                }).ToArray()
            };
    }

    public async Task StartJobAsync(
        Guid jobId,
        CancellationToken cancellationToken = default)
    {
        await store.StartRefreshJobAsync(jobId, cancellationToken).ConfigureAwait(false);
    }

    public async Task UpdateJobItemAsync(
        Guid jobId,
        MetadataRefreshExecutionItemUpdate update,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(update);
        await store.UpdateRefreshJobItemAsync(
            jobId,
            new MetadataRefreshJobItemUpdate(
                update.ItemId,
                ToDataStatus(update.Status),
                update.ProviderKey,
                update.ExternalId,
                update.MatchScore,
                update.ChangeSummaryJson,
                update.Error),
            cancellationToken).ConfigureAwait(false);
    }

    public async Task CompleteJobAsync(
        Guid jobId,
        MetadataJobStatus status,
        string? error = null,
        CancellationToken cancellationToken = default)
    {
        await store.CompleteRefreshJobAsync(
            jobId,
            ToDataStatus(status),
            error,
            cancellationToken).ConfigureAwait(false);
    }

    public async Task CancelJobAsync(
        Guid jobId,
        CancellationToken cancellationToken = default)
    {
        await store.CancelRefreshJobAsync(jobId, cancellationToken).ConfigureAwait(false);
    }

    public Task<int> InterruptActiveJobsAsync(CancellationToken cancellationToken = default) =>
        store.InterruptActiveRefreshJobsAsync(cancellationToken);

    private static DataEnums.MetadataRefreshTrigger ToDataTrigger(MetadataRefreshTrigger trigger) =>
        trigger switch
        {
            MetadataRefreshTrigger.Manual => DataEnums.MetadataRefreshTrigger.Manual,
            MetadataRefreshTrigger.Import => DataEnums.MetadataRefreshTrigger.Import,
            MetadataRefreshTrigger.Startup => DataEnums.MetadataRefreshTrigger.Startup,
            MetadataRefreshTrigger.Scheduled => DataEnums.MetadataRefreshTrigger.Scheduled,
            _ => throw new ArgumentOutOfRangeException(nameof(trigger))
        };

    private static MetadataRefreshTrigger ToBusTrigger(DataEnums.MetadataRefreshTrigger trigger) =>
        trigger switch
        {
            DataEnums.MetadataRefreshTrigger.Manual => MetadataRefreshTrigger.Manual,
            DataEnums.MetadataRefreshTrigger.Import => MetadataRefreshTrigger.Import,
            DataEnums.MetadataRefreshTrigger.Startup => MetadataRefreshTrigger.Startup,
            DataEnums.MetadataRefreshTrigger.Scheduled => MetadataRefreshTrigger.Scheduled,
            _ => throw new ArgumentOutOfRangeException(nameof(trigger))
        };

    private static DataEnums.MetadataRefreshMode ToDataMode(MetadataApplyMode mode) => mode switch
    {
        MetadataApplyMode.FillMissing => DataEnums.MetadataRefreshMode.FillMissing,
        MetadataApplyMode.UpdateIdentified => DataEnums.MetadataRefreshMode.UpdateIdentified,
        MetadataApplyMode.ReplaceSelected => DataEnums.MetadataRefreshMode.ReidentifyAndReplace,
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    private static MetadataJobStatus ToBusStatus(DataEnums.MetadataRefreshJobStatus status) =>
        status switch
        {
            DataEnums.MetadataRefreshJobStatus.Pending => MetadataJobStatus.Pending,
            DataEnums.MetadataRefreshJobStatus.Running => MetadataJobStatus.Running,
            DataEnums.MetadataRefreshJobStatus.Completed => MetadataJobStatus.Completed,
            DataEnums.MetadataRefreshJobStatus.CompletedWithErrors => MetadataJobStatus.PartiallyCompleted,
            DataEnums.MetadataRefreshJobStatus.Failed => MetadataJobStatus.Failed,
            DataEnums.MetadataRefreshJobStatus.Canceled => MetadataJobStatus.Canceled,
            DataEnums.MetadataRefreshJobStatus.Interrupted => MetadataJobStatus.Interrupted,
            _ => MetadataJobStatus.Failed
        };

    private static MetadataJobItemStatus ToBusStatus(DataEnums.MetadataRefreshItemStatus status) =>
        status switch
        {
            DataEnums.MetadataRefreshItemStatus.Pending => MetadataJobItemStatus.Pending,
            DataEnums.MetadataRefreshItemStatus.Searching => MetadataJobItemStatus.Searching,
            DataEnums.MetadataRefreshItemStatus.AwaitingConfirmation => MetadataJobItemStatus.AwaitingConfirmation,
            DataEnums.MetadataRefreshItemStatus.Applying => MetadataJobItemStatus.Applying,
            DataEnums.MetadataRefreshItemStatus.Completed => MetadataJobItemStatus.Completed,
            DataEnums.MetadataRefreshItemStatus.Skipped => MetadataJobItemStatus.Skipped,
            DataEnums.MetadataRefreshItemStatus.Failed => MetadataJobItemStatus.Failed,
            DataEnums.MetadataRefreshItemStatus.Canceled => MetadataJobItemStatus.Canceled,
            _ => MetadataJobItemStatus.Failed
        };

    private static DataEnums.MetadataRefreshItemStatus ToDataStatus(MetadataJobItemStatus status) =>
        status switch
        {
            MetadataJobItemStatus.Pending => DataEnums.MetadataRefreshItemStatus.Pending,
            MetadataJobItemStatus.Searching => DataEnums.MetadataRefreshItemStatus.Searching,
            MetadataJobItemStatus.AwaitingConfirmation => DataEnums.MetadataRefreshItemStatus.AwaitingConfirmation,
            MetadataJobItemStatus.Applying => DataEnums.MetadataRefreshItemStatus.Applying,
            MetadataJobItemStatus.Completed => DataEnums.MetadataRefreshItemStatus.Completed,
            MetadataJobItemStatus.Skipped => DataEnums.MetadataRefreshItemStatus.Skipped,
            MetadataJobItemStatus.Failed => DataEnums.MetadataRefreshItemStatus.Failed,
            MetadataJobItemStatus.Canceled => DataEnums.MetadataRefreshItemStatus.Canceled,
            _ => throw new ArgumentOutOfRangeException(nameof(status))
        };

    private static DataEnums.MetadataRefreshJobStatus ToDataStatus(MetadataJobStatus status) =>
        status switch
        {
            MetadataJobStatus.Pending => DataEnums.MetadataRefreshJobStatus.Pending,
            MetadataJobStatus.Running => DataEnums.MetadataRefreshJobStatus.Running,
            MetadataJobStatus.Completed => DataEnums.MetadataRefreshJobStatus.Completed,
            MetadataJobStatus.PartiallyCompleted => DataEnums.MetadataRefreshJobStatus.CompletedWithErrors,
            MetadataJobStatus.Failed => DataEnums.MetadataRefreshJobStatus.Failed,
            MetadataJobStatus.Canceled => DataEnums.MetadataRefreshJobStatus.Canceled,
            MetadataJobStatus.Interrupted => DataEnums.MetadataRefreshJobStatus.Interrupted,
            _ => throw new ArgumentOutOfRangeException(nameof(status))
        };
}
