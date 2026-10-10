using Koukei.Data.Dtos;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests.Infrastructure;
internal static class DeletionTestActions
{
    public static async Task<bool> DeleteAsync(KoukeiDbContext db, Guid id, CancellationToken token = default)
    {
        var item = await db.MediaItems.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, token);
        if (item is null) return false;
        var operation = item.Kind is MediaItemKind.MusicAlbum or MediaItemKind.AudioBookSeries or MediaItemKind.Radio or
            MediaItemKind.MovieSeries or MediaItemKind.TvSeries or MediaItemKind.TvSeason
            ? MediaDeletionOperation.CollectionStructure : MediaDeletionOperation.LibraryRecords;
        return await DeleteAsync(db, id, operation, token);
    }
    public static async Task<bool> DeleteAlbumAsync(KoukeiDbContext db, Guid id, CancellationToken token = default)
    {
        var item = await db.MediaItems.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, token);
        if (item is null) return false;
        if (item.Kind != MediaItemKind.MusicAlbum) throw new InvalidOperationException("Not an album.");
        return await DeleteAsync(db, id, MediaDeletionOperation.LibraryRecords, token);
    }
    private static async Task<bool> DeleteAsync(KoukeiDbContext db, Guid id, MediaDeletionOperation operation, CancellationToken token)
    {
        var service = new MediaDeletionService(db);
        var request = new MediaDeletionRequest { Operation = operation, Ids = [id] };
        var preview = await service.PreviewAsync(request, token);
        return (await service.DeleteAsync(request, preview.Token, token)).DeletedMediaIds.Contains(id);
    }
    public static async Task<int> RemoveAsync(KoukeiDbContext db, Guid owner, IReadOnlyCollection<Guid> ids)
    {
        var service = new MediaDeletionService(db);
        var request = new MediaDeletionRequest { Operation = MediaDeletionOperation.CollectionMembership, OwnerId = owner, Ids = ids.ToArray() };
        var preview = await service.PreviewAsync(request);
        return (await service.DeleteAsync(request, preview.Token)).AffectedCount;
    }
}
