using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Enums;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Data.Services;

internal sealed class PlaylistService(KoukeiDbContext context)
{
    internal bool HasTransaction => context.Database.CurrentTransaction is not null;
    public Task<Playlist> CreateAsync(string name, string? description = null, CancellationToken cancellationToken = default) =>
        InTransactionAsync(() => CreateCoreAsync(name, description, cancellationToken), cancellationToken);
    public Task<Playlist> UpdateAsync(Guid id, long expectedRevision, string name, string? description = null, CancellationToken cancellationToken = default) =>
        InTransactionAsync(() => UpdateCoreAsync(id, expectedRevision, name, description, cancellationToken), cancellationToken);
    public Task<bool> DeleteAsync(Guid id, long expectedRevision, CancellationToken cancellationToken = default) =>
        InTransactionAsync(() => DeleteCoreAsync(id, expectedRevision, cancellationToken), cancellationToken);
    public Task<PlaylistItem> AddItemAsync(Guid playlistId, Guid itemId, long expectedRevision, string? note = null, bool rejectDuplicate = true, CancellationToken cancellationToken = default) =>
        InTransactionAsync(() => AddItemCoreAsync(playlistId, itemId, expectedRevision, note, rejectDuplicate, cancellationToken), cancellationToken);
    public Task<PlaylistItemsAddResult> AddItemsAsync(Guid playlistId, IReadOnlyCollection<Guid> itemIds, long expectedRevision, CancellationToken cancellationToken = default) =>
        InTransactionAsync(() => AddItemsCoreAsync(playlistId, itemIds, expectedRevision, cancellationToken), cancellationToken);
    public Task<bool> RemoveItemAsync(Guid playlistItemId, long expectedRevision, CancellationToken cancellationToken = default) =>
        InTransactionAsync(() => RemoveItemCoreAsync(playlistItemId, expectedRevision, cancellationToken), cancellationToken);
    public Task<int> RemoveItemsAsync(Guid playlistId, IReadOnlyCollection<Guid> entryIds, long expectedRevision, CancellationToken cancellationToken = default) =>
        InTransactionAsync(() => RemoveItemsCoreAsync(playlistId, entryIds, expectedRevision, cancellationToken), cancellationToken);
    public Task<bool> MoveItemAsync(Guid playlistItemId, int newSortOrder, long expectedRevision, CancellationToken cancellationToken = default) =>
        InTransactionAsync(() => MoveItemCoreAsync(playlistItemId, newSortOrder, expectedRevision, cancellationToken), cancellationToken);
    public Task<int> ClearAsync(Guid playlistId, long expectedRevision, CancellationToken cancellationToken = default) =>
        InTransactionAsync(() => ClearCoreAsync(playlistId, expectedRevision, cancellationToken), cancellationToken);

    private async Task<T> InTransactionAsync<T>(Func<Task<T>> action, CancellationToken token)
    {
        if (context.HasPendingChanges) throw new InvalidOperationException("Save pending edits before changing a playlist.");
        await using var owned = context.Database.CurrentTransaction is null ? await context.Database.BeginTransactionAsync(token) : null;
        var transaction = owned ?? context.Database.CurrentTransaction!;
        var savepoint = "playlist_" + Guid.NewGuid().ToString("N");
        if (owned is null) await transaction.CreateSavepointAsync(savepoint, token);
        try
        {
            var result = await action();
            if (owned is not null) await transaction.CommitAsync(token);
            else await transaction.ReleaseSavepointAsync(savepoint, token);
            return result;
        }
        catch
        {
            if (owned is not null) await transaction.RollbackAsync(CancellationToken.None);
            else
            {
                await transaction.RollbackToSavepointAsync(savepoint, CancellationToken.None);
                await transaction.ReleaseSavepointAsync(savepoint, CancellationToken.None);
            }
            context.ChangeTracker.Clear();
            throw;
        }
    }

    private async Task CheckRevisionAsync(Playlist playlist, long expectedRevision, CancellationToken token)
    {
        var persistedRevision = await context.Playlists.AsNoTracking().Where(x => x.Id == playlist.Id)
            .Select(x => x.Revision).SingleAsync(token);
        if (expectedRevision < 1 || persistedRevision != expectedRevision)
            throw new DbUpdateConcurrencyException("The playlist changed after it was loaded. Reload before saving.");
        await context.Entry(playlist).ReloadAsync(token);
    }
    public Task<IReadOnlyList<PlaylistSummary>> ListAsync(CancellationToken cancellationToken = default) =>
        DataReadSnapshot.RunAsync(context, () => ListCoreAsync(cancellationToken), cancellationToken);

    public Task<Playlist?> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        DataReadSnapshot.RunAsync(context, () => GetCoreAsync(id, cancellationToken), cancellationToken);

    private async Task<IReadOnlyList<PlaylistSummary>> ListCoreAsync(CancellationToken cancellationToken = default)
    {
        var summaries = await context.Playlists.AsNoTracking()
            .OrderBy(playlist => playlist.SortName ?? playlist.Name)
            .Select(playlist => new PlaylistSummary
            {
                Id = playlist.Id,
                Revision = playlist.Revision,
                Name = playlist.Name,
                Description = playlist.Description,
                ItemCount = playlist.Items.Count,
                AudioItemCount = playlist.Items.Count(item => item.Item.Versions.Any()
                    ? item.Item.Versions.OrderByDescending(v => v.IsDefault).ThenBy(v => v.Id).Select(v => v.MediaClass).First() == MediaType.Audio
                    : item.Item is Koukei.Data.Entities.Audio.Audio),
                DateCreated = playlist.DateCreated,
                DateLastSaved = playlist.DateLastSaved
            })
            .ToListAsync(cancellationToken);

        if (summaries.Count == 0)
        {
            return summaries;
        }

        var coversByPlaylist = (await new ArtworkCoverQuery(context).PlaylistsAsync(cancellationToken))
            .ToDictionary(pair => Guid.Parse(pair.Key), pair => pair.Value);

        foreach (var summary in summaries)
        {
            if (coversByPlaylist.TryGetValue(summary.Id, out var thumbnailPaths))
            {
                summary.ThumbnailPaths = thumbnailPaths;
            }
        }

        return summaries;
    }

    private Task<Playlist?> GetCoreAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return context.Playlists.AsNoTracking()
            .Include(playlist => playlist.Items.OrderBy(item => item.SortOrder))
                .ThenInclude(item => item.Item)
                    .ThenInclude(item => item.Versions).ThenInclude(version => version.Parts).ThenInclude(part => part.File)
                        .ThenInclude(file => file.AttachmentLinks).ThenInclude(link => link.AttachmentFile)
            .Include(playlist => playlist.Items.OrderBy(item => item.SortOrder))
                .ThenInclude(item => item.Item)
                    .ThenInclude(item => item.Versions).ThenInclude(version => version.Parts).ThenInclude(part => part.File)
                        .ThenInclude(file => file.MediaStreams)
            .AsSplitQuery().FirstOrDefaultAsync(playlist => playlist.Id == id, cancellationToken);
    }

    private async Task<Playlist> CreateCoreAsync(
        string name,
        string? description = null,
        CancellationToken cancellationToken = default)
    {
        var playlist = new Playlist
        {
            Name = NormalizeName(name),
            SortName = NormalizeSortName(name),
            Description = NormalizeOptionalText(description)
        };

        context.Playlists.Add(playlist);
        await context.SaveChangesAsync(cancellationToken);
        return playlist;
    }

    private async Task<Playlist> UpdateCoreAsync(
        Guid id,
        long expectedRevision,
        string name,
        string? description = null,
        CancellationToken cancellationToken = default)
    {
        var playlist = await context.Playlists
            .FirstOrDefaultAsync(playlist => playlist.Id == id, cancellationToken);
        if (playlist is null)
        {
            throw new InvalidOperationException($"Playlist '{id}' does not exist.");
        }

        await CheckRevisionAsync(playlist, expectedRevision, cancellationToken);
        playlist.Name = NormalizeName(name);
        playlist.SortName = NormalizeSortName(name);
        playlist.Description = NormalizeOptionalText(description);
        await context.SaveChangesAsync(cancellationToken);
        return playlist;
    }

    private async Task<bool> DeleteCoreAsync(Guid id, long expectedRevision, CancellationToken cancellationToken = default)
    {
        var playlist = await context.Playlists
            .FirstOrDefaultAsync(playlist => playlist.Id == id, cancellationToken);
        if (playlist is null)
        {
            return false;
        }

        await CheckRevisionAsync(playlist, expectedRevision, cancellationToken);
        context.Playlists.Remove(playlist);
        await context.SaveChangesAsync(cancellationToken);
        return true;
    }

    private async Task<PlaylistItem> AddItemCoreAsync(
        Guid playlistId,
        Guid itemId,
        long expectedRevision,
        string? note = null,
        bool rejectDuplicate = true,
        CancellationToken cancellationToken = default)
    {
        var playlist = await context.Playlists
            .FirstOrDefaultAsync(playlist => playlist.Id == playlistId, cancellationToken);
        if (playlist is null)
        {
            throw new InvalidOperationException($"Playlist '{playlistId}' does not exist.");
        }

        await CheckRevisionAsync(playlist, expectedRevision, cancellationToken);
        var itemExists = await context.MediaItems.AnyAsync(item => item.Id == itemId, cancellationToken);
        if (!itemExists)
        {
            throw new InvalidOperationException($"Item '{itemId}' does not exist.");
        }

        if (rejectDuplicate &&
            await context.PlaylistItems.AnyAsync(
                item => item.PlaylistId == playlistId && item.ItemId == itemId,
                cancellationToken))
        {
            throw new InvalidOperationException($"Item '{itemId}' already exists in playlist '{playlistId}'.");
        }

        var nextSortOrder = await context.PlaylistItems
            .Where(item => item.PlaylistId == playlistId)
            .Select(item => (int?)item.SortOrder)
            .MaxAsync(cancellationToken) ?? -1;

        var playlistItem = new PlaylistItem
        {
            PlaylistId = playlistId,
            ItemId = itemId,
            SortOrder = nextSortOrder + 1,
            Note = NormalizeOptionalText(note)
        };

        context.PlaylistItems.Add(playlistItem);
        playlist.DateLastSaved = DateTimeOffset.UtcNow;
        await context.SaveChangesAsync(cancellationToken);
        return playlistItem;
    }

    private async Task<PlaylistItemsAddResult> AddItemsCoreAsync(
        Guid playlistId,
        IReadOnlyCollection<Guid> itemIds,
        long expectedRevision,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        var distinctItemIds = itemIds
            .Where(itemId => itemId != Guid.Empty)
            .Distinct()
            .ToArray();

        var playlist = await context.Playlists
            .FirstOrDefaultAsync(item => item.Id == playlistId, cancellationToken);
        if (playlist is null)
        {
            throw new InvalidOperationException($"Playlist '{playlistId}' does not exist.");
        }

        await CheckRevisionAsync(playlist, expectedRevision, cancellationToken);
        if (distinctItemIds.Length == 0) return new PlaylistItemsAddResult { Revision = playlist.Revision };
        var existingMediaIds = await context.MediaItems
            .Where(item => distinctItemIds.Contains(item.Id))
            .Select(item => item.Id)
            .ToListAsync(cancellationToken);
        var existingMediaIdSet = existingMediaIds.ToHashSet();
        var existingPlaylistItemIds = await context.PlaylistItems
            .Where(item =>
                item.PlaylistId == playlistId &&
                distinctItemIds.Contains(item.ItemId))
            .Select(item => item.ItemId)
            .ToListAsync(cancellationToken);
        var existingPlaylistItemIdSet = existingPlaylistItemIds.ToHashSet();
        var itemIdsToAdd = distinctItemIds
            .Where(itemId =>
                existingMediaIdSet.Contains(itemId) &&
                !existingPlaylistItemIdSet.Contains(itemId))
            .ToArray();

        if (itemIdsToAdd.Length > 0)
        {
            var nextSortOrder = (await context.PlaylistItems
                .Where(item => item.PlaylistId == playlistId)
                .Select(item => (int?)item.SortOrder)
                .MaxAsync(cancellationToken) ?? -1) + 1;
            var dateAdded = DateTimeOffset.UtcNow;
            context.PlaylistItems.AddRange(itemIdsToAdd.Select((itemId, index) =>
                new PlaylistItem
                {
                    PlaylistId = playlistId,
                    ItemId = itemId,
                    SortOrder = nextSortOrder + index,
                    DateAdded = dateAdded
                }));
            playlist.DateLastSaved = dateAdded;
            await context.SaveChangesAsync(cancellationToken);
        }

        return new PlaylistItemsAddResult
        {
            Revision = playlist.Revision,
            AddedCount = itemIdsToAdd.Length,
            DuplicateCount = existingPlaylistItemIdSet.Count,
            MissingCount = distinctItemIds.Length - existingMediaIdSet.Count
        };
    }

    private async Task<bool> RemoveItemCoreAsync(
        Guid playlistItemId,
        long expectedRevision,
        CancellationToken cancellationToken = default)
    {
        var playlistItem = await context.PlaylistItems
            .FirstOrDefaultAsync(item => item.Id == playlistItemId, cancellationToken);
        if (playlistItem is null)
        {
            return false;
        }

        var playlist = await context.Playlists.SingleAsync(x => x.Id == playlistItem.PlaylistId, cancellationToken);
        await CheckRevisionAsync(playlist, expectedRevision, cancellationToken);
        context.PlaylistItems.Remove(playlistItem);
        await context.SaveChangesAsync(cancellationToken);
        await NormalizeSortOrderAsync(playlistItem.PlaylistId, cancellationToken);
        await TouchPlaylistAsync(playlistItem.PlaylistId, cancellationToken);
        await context.SaveChangesAsync(cancellationToken);
        return true;
    }

    private async Task<int> RemoveItemsCoreAsync(Guid playlistId, IReadOnlyCollection<Guid> entryIds, long expectedRevision,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entryIds);
        var playlist = await context.Playlists.SingleAsync(x => x.Id == playlistId, cancellationToken);
        await CheckRevisionAsync(playlist, expectedRevision, cancellationToken);
        var ids = entryIds.Distinct().ToArray();
        if (ids.Length == 0) return 0;
        var entries = await context.PlaylistItems
            .Where(item => item.PlaylistId == playlistId && ids.Contains(item.Id)).ToListAsync(cancellationToken);
        if (entries.Count != ids.Length)
            throw new InvalidOperationException("Selected entries no longer belong to this playlist.");
        context.PlaylistItems.RemoveRange(entries);
        await context.SaveChangesAsync(cancellationToken);
        await NormalizeSortOrderAsync(playlistId, cancellationToken);
        await TouchPlaylistAsync(playlistId, cancellationToken);
        await context.SaveChangesAsync(cancellationToken);
        return entries.Count;
    }

    private async Task<bool> MoveItemCoreAsync(
        Guid playlistItemId,
        int newSortOrder,
        long expectedRevision,
        CancellationToken cancellationToken = default)
    {
        var playlistItem = await context.PlaylistItems
            .FirstOrDefaultAsync(item => item.Id == playlistItemId, cancellationToken);
        if (playlistItem is null)
        {
            return false;
        }

        var playlist = await context.Playlists.SingleAsync(x => x.Id == playlistItem.PlaylistId, cancellationToken);
        await CheckRevisionAsync(playlist, expectedRevision, cancellationToken);
        var playlistItems = await context.PlaylistItems
            .Where(item => item.PlaylistId == playlistItem.PlaylistId)
            .OrderBy(item => item.SortOrder)
            .ThenBy(item => item.DateAdded)
            .ToListAsync(cancellationToken);

        var originalOrder = playlistItems.Select(item => item.Id).ToArray();
        playlistItems.RemoveAll(item => item.Id == playlistItemId);
        var boundedSortOrder = Math.Clamp(newSortOrder, 0, playlistItems.Count);
        playlistItems.Insert(boundedSortOrder, playlistItem);
        if (originalOrder.SequenceEqual(playlistItems.Select(item => item.Id))) return false;

        // Use a disjoint positive range so the database can reject every negative order.
        var stagingStart = checked(playlistItems.Max(item => item.SortOrder) + 1);
        _ = checked(stagingStart + playlistItems.Count - 1);
        for (var index = 0; index < playlistItems.Count; index++)
        {
            playlistItems[index].SortOrder = stagingStart + index;
        }

        await context.SaveChangesAsync(cancellationToken);

        for (var index = 0; index < playlistItems.Count; index++)
        {
            playlistItems[index].SortOrder = index;
        }

        await TouchPlaylistAsync(playlistItem.PlaylistId, cancellationToken);
        await context.SaveChangesAsync(cancellationToken);
        return true;
    }

    private async Task<int> ClearCoreAsync(Guid playlistId, long expectedRevision, CancellationToken cancellationToken = default)
    {
        var playlist = await context.Playlists.SingleAsync(x => x.Id == playlistId, cancellationToken);
        await CheckRevisionAsync(playlist, expectedRevision, cancellationToken);
        var items = await context.PlaylistItems
            .Where(item => item.PlaylistId == playlistId)
            .ToListAsync(cancellationToken);

        if (items.Count == 0) return 0;
        context.PlaylistItems.RemoveRange(items);
        await TouchPlaylistAsync(playlistId, cancellationToken);
        await context.SaveChangesAsync(cancellationToken);
        return items.Count;
    }

    private async Task NormalizeSortOrderAsync(Guid playlistId, CancellationToken cancellationToken)
    {
        var items = await context.PlaylistItems
            .Where(item => item.PlaylistId == playlistId)
            .OrderBy(item => item.SortOrder)
            .ThenBy(item => item.DateAdded)
            .ToListAsync(cancellationToken);

        for (var index = 0; index < items.Count; index++)
        {
            items[index].SortOrder = index;
        }

        await context.SaveChangesAsync(cancellationToken);
    }

    private async Task TouchPlaylistAsync(Guid playlistId, CancellationToken cancellationToken)
    {
        var playlist = await context.Playlists
            .FirstOrDefaultAsync(playlist => playlist.Id == playlistId, cancellationToken);
        if (playlist is not null)
        {
            playlist.DateLastSaved = DateTimeOffset.UtcNow;
        }
    }

    private static string NormalizeName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return name.Trim();
    }

    private static string NormalizeSortName(string name)
    {
        return NormalizeName(name).ToUpperInvariant();
    }

    private static string? NormalizeOptionalText(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
