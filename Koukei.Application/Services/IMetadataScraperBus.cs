using Koukei.Application.Models;

namespace Koukei.Application.Services;

public interface IMetadataScraperBus
{
    Task<IReadOnlyList<MetadataProviderInfo>> GetProvidersAsync(
        Guid? itemId = null,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<MetadataCandidate>> SearchAsync(
        MetadataSearchRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Discovers album/series/season candidates without changing item metadata
    /// or collection relationships.
    /// </summary>
    Task<IReadOnlyList<MetadataStructureCandidate>> GetStructureCandidatesAsync(
        MetadataStructureLookupRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<MetadataStructureCandidate>>([]);
    }

    Task<MetadataApplyPreview> PreviewAsync(
        MetadataPreviewRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>Fetches the reviewed provider data and prepares images outside the write transaction.</summary>
    Task<MetadataPreparedApply> PrepareApplyAsync(MetadataApplyRequest request, CancellationToken cancellationToken = default);

    /// <summary>Applies a frozen request without network or image reads; keep it alive until the outer transaction finishes.</summary>
    Task<MetadataApplyResult> ApplyPreparedAsync(MetadataPreparedApply prepared, CancellationToken cancellationToken = default);

    Task<MetadataApplyResult> ApplyAsync(
        MetadataApplyRequest request,
        CancellationToken cancellationToken = default);

    Task<MetadataItemEditor?> GetItemEditorAsync(
        Guid itemId,
        CancellationToken cancellationToken = default);

    Task<MetadataItemEditor> SaveItemEditorAsync(
        MetadataEditRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces the first image of <paramref name="kind"/> with a local picture, or removes it when
    /// <paramref name="localPath"/> is null. Returns the stored path it replaced so the change can be undone.
    /// </summary>
    Task<string?> SetItemImageAsync(
        Guid itemId,
        MediaArtworkKind kind,
        string? localPath,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    Task<PagedResult<MetadataRefreshJobSummary>> GetJobsAsync(
        Guid? libraryId = null,
        string? cursor = null,
        int take = 50,
        CancellationToken cancellationToken = default);

    Task<MetadataRefreshJobDetail?> GetJobAsync(
        Guid jobId,
        CancellationToken cancellationToken = default);

    Task<bool> CompleteJobItemReviewAsync(
        Guid jobId,
        Guid itemId,
        MetadataApplyResult result,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Application-hosted controller for long-running metadata work. It creates a
/// fresh dependency-injection scope for every item so EF contexts never escape
/// their scope or run concurrently.
/// </summary>
public interface IMetadataRefreshController
{
    Task<Guid> StartAsync(
        MetadataRefreshRequest request,
        CancellationToken cancellationToken = default);

    Task<bool> CancelAsync(Guid jobId, CancellationToken cancellationToken = default);
}
