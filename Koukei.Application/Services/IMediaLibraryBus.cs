using Koukei.Application.Models;

namespace Koukei.Application.Services;

public interface IMediaLibraryBus
{
    Task AssignPrimaryCategoriesAsync(IReadOnlyList<PrimaryCategoryAssignment> assignments, IReadOnlyDictionary<Guid, long> expectedRevisions, CancellationToken cancellationToken = default);
    Task<PagedResult<MediaLibraryItem>> SearchAsync(
        MediaLibraryQuery query,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<MediaGenreFacet>> GetGenreFacetsAsync(
        MediaLibraryQuery query,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<MediaTagFacet>> GetTagFacetsAsync(
        MediaLibraryQuery query,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<MediaLibraryPlaybackItem>> GetPlaybackItemsAsync(
        MediaLibraryPlaybackQuery query,
        CancellationToken cancellationToken = default);

    Task<MediaItemDetail?> GetDetailAsync(
        Guid id,
        CancellationToken cancellationToken = default);

    /// <summary>Returns local titles most closely related to the supplied item.</summary>
    Task<IReadOnlyList<MediaLibraryItem>> GetSimilarAsync(
        Guid itemId,
        int take = 12,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<MediaLibraryItem>> GetRecentlyOpenedAsync(
        int take = 8,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<MediaCategorySummary>> GetCategorySummariesAsync(
        MediaLibraryItemKind family,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyDictionary<Guid, long>> ReadReclassificationRevisionsAsync(
        IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken = default);

    Task ReclassifyAsync(
        IReadOnlyList<MediaCategoryAssignment> assignments,
        IReadOnlyDictionary<Guid, long> expectedRevisions,
        CancellationToken cancellationToken = default);

    Task SetFavoriteAsync(Guid itemId, bool isFavorite, CancellationToken cancellationToken = default);

    Task SetUserRatingAsync(Guid itemId, int? rating, CancellationToken cancellationToken = default);

    Task SetPartPlaybackPositionAsync(
        Guid itemId,
        Guid versionPartId,
        TimeSpan? position,
        CancellationToken cancellationToken = default);

    Task RecordPlayedAsync(
        Guid itemId,
        CancellationToken cancellationToken = default);

    Task RecordPartPlayedAsync(
        Guid itemId,
        Guid versionPartId,
        TimeSpan? position = null,
        CancellationToken cancellationToken = default);

    Task SetRelatedVideoAsync(
        Guid videoItemId,
        Guid ownerItemId,
        MediaRelatedVideoKind kind,
        IReadOnlyDictionary<Guid, long> expectedRevisions,
        int sortOrder = 0,
        bool allowReassign = false,
        CancellationToken cancellationToken = default);

    Task<bool> RemoveRelatedVideoAsync(
        Guid videoItemId,
        IReadOnlyDictionary<Guid, long> expectedRevisions,
        CancellationToken cancellationToken = default);
}
