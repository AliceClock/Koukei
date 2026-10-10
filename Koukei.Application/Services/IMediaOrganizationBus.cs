using Koukei.Application.Models;

namespace Koukei.Application.Services;

public interface IMediaOrganizationBus
{
    Task<MediaOrganizationInboxItem?> GetItemAsync(
        Guid itemId,
        CancellationToken cancellationToken = default);

    Task<MediaOrganizationInboxSummary> GetInboxSummaryAsync(
        MediaOrganizationQuery? query = null,
        CancellationToken cancellationToken = default);

    Task<PagedResult<MediaOrganizationInboxItem>> SearchInboxAsync(
        MediaOrganizationQuery query,
        CancellationToken cancellationToken = default);

    Task<PagedResult<MediaOrganizationTarget>> GetTargetsAsync(
        MediaOrganizationTargetQuery query,
        CancellationToken cancellationToken = default);

    Task<MediaOrganizationSuggestionTaskResult> RefreshSuggestionsAsync(
        MediaOrganizationRefreshRequest request,
        CancellationToken cancellationToken = default);

    Task<MediaOrganizationPreviewResult> PreviewAsync(
        MediaOrganizationPreviewRequest request,
        CancellationToken cancellationToken = default);

    Task<MediaOrganizationCommitResult> CommitAsync(
        MediaOrganizationCommitRequest request,
        CancellationToken cancellationToken = default);

    Task<MediaOrganizationAutoResolveResult> AutoResolveAsync(
        MediaOrganizationAutoResolveRequest request,
        CancellationToken cancellationToken = default);

    Task<MediaOrganizationPreviewResult> PreviewImportAsync(
        MediaOrganizationImportPreviewRequest request,
        CancellationToken cancellationToken = default);

    Task<MediaOrganizationCommitResult> CommitImportAsync(
        MediaOrganizationImportCommitRequest request,
        CancellationToken cancellationToken = default);

    Task<PagedResult<MediaOrganizationOperationSummary>> GetHistoryAsync(
        MediaOrganizationHistoryQuery query,
        CancellationToken cancellationToken = default);

    Task<MediaOrganizationUndoPreview> PreviewUndoAsync(
        Guid operationId,
        IReadOnlyCollection<Guid>? itemIds = null,
        CancellationToken cancellationToken = default);

    Task<MediaOrganizationCommitResult> UndoAsync(
        MediaOrganizationUndoRequest request,
        CancellationToken cancellationToken = default);
}

public interface IMediaOrganizationSuggestionEngine
{
    IReadOnlyList<MediaOrganizationSuggestionComputation> Compute(
        IReadOnlyList<MediaOrganizationSuggestionInput> items,
        IReadOnlyList<MediaOrganizationTarget> targets);
}
