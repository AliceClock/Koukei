using Koukei.Application.Models;

namespace Koukei.Application.Services;

/// <summary>
/// Owns durable metadata-refresh execution state so application hosts never
/// consume database entities or the Data-layer metadata store directly.
/// </summary>
public interface IMetadataRefreshWorkflowBus
{
    Task<IReadOnlyList<Guid>> ResolveItemIdsAsync(
        Guid? libraryId,
        Guid? collectionId,
        bool includeChildren,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<MetadataRefreshItemContext>> GetItemContextsAsync(
        IReadOnlyCollection<Guid> itemIds,
        CancellationToken cancellationToken = default);

    Task<MetadataRefreshItemContext?> GetItemContextAsync(
        Guid itemId,
        CancellationToken cancellationToken = default);

    Task<Guid> CreateJobAsync(
        MetadataRefreshExecutionCreate request,
        CancellationToken cancellationToken = default);

    Task<MetadataRefreshExecutionJob?> GetJobAsync(
        Guid jobId,
        CancellationToken cancellationToken = default);

    Task StartJobAsync(Guid jobId, CancellationToken cancellationToken = default);

    Task UpdateJobItemAsync(
        Guid jobId,
        MetadataRefreshExecutionItemUpdate update,
        CancellationToken cancellationToken = default);

    Task CompleteJobAsync(
        Guid jobId,
        MetadataJobStatus status,
        string? error = null,
        CancellationToken cancellationToken = default);

    Task CancelJobAsync(Guid jobId, CancellationToken cancellationToken = default);

    Task<int> InterruptActiveJobsAsync(CancellationToken cancellationToken = default);
}
