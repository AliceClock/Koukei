using Koukei.Application.Models;

namespace Koukei.Application.Services;

public interface IPlaylistBus
{
    Task<IReadOnlyList<PlaylistSummary>> ListAsync(CancellationToken cancellationToken = default);

    Task<PlaylistDetail?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    Task<PlaylistSummary> CreateAsync(
        string name,
        string? description = null,
        CancellationToken cancellationToken = default);

    Task<PlaylistSummary> UpdateAsync(
        Guid id,
        long expectedRevision,
        string name,
        string? description = null,
        CancellationToken cancellationToken = default);

    Task<bool> DeleteAsync(Guid id, long expectedRevision, CancellationToken cancellationToken = default);

    Task<PlaylistItemsAddResult> AddItemsAsync(
        Guid playlistId,
        IReadOnlyCollection<Guid> itemIds,
        long expectedRevision,
        CancellationToken cancellationToken = default);

    Task<bool> RemoveItemAsync(
        Guid playlistItemId,
        long expectedRevision,
        CancellationToken cancellationToken = default);

    Task<bool> MoveItemAsync(
        Guid playlistItemId,
        int newSortOrder,
        long expectedRevision,
        CancellationToken cancellationToken = default);

    Task<int> ClearAsync(Guid playlistId, long expectedRevision, CancellationToken cancellationToken = default);
}
