using Koukei.Application.Models;

namespace Koukei.Application.Services;

public interface IMediaCollectionBus
{
    Task<IReadOnlyDictionary<Guid, long>> ReadAssignmentRevisionsAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken = default);

    Task<MediaCollectionAssignmentResult> ApplyAssignmentAsync(
        MediaCollectionAssignment assignment,
        CancellationToken cancellationToken = default);

    Task<MediaCollectionDetail> CreateAsync(
        MediaCollectionKind kind,
        string name,
        string? overview = null,
        Guid? parentCollectionId = null,
        int? indexNumber = null,
        long? expectedParentRevision = null,
        CancellationToken cancellationToken = default);

    Task<PagedResult<MediaCollectionSummary>> SearchAsync(
        MediaCollectionQuery query,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<MediaGenreFacet>> GetGenreFacetsAsync(
        MediaCollectionQuery query,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<MediaTagFacet>> GetTagFacetsAsync(
        MediaCollectionQuery query,
        CancellationToken cancellationToken = default);

    Task<MediaCollectionDetail?> GetAsync(
        Guid id,
        CancellationToken cancellationToken = default);

    Task<PagedResult<MediaLibraryItem>> GetItemsAsync(
        MediaCollectionItemsQuery query,
        CancellationToken cancellationToken = default);
}
