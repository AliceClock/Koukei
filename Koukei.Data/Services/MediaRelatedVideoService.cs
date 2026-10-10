using Koukei.Data.Entities;
using Koukei.Data.Enums;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Data.Services;

internal sealed class MediaRelatedVideoService(KoukeiDbContext context)
{
    public Task<List<MediaRelatedVideo>> GetForOwnerAsync(Guid ownerItemId, CancellationToken cancellationToken = default) =>
        DataReadSnapshot.RunAsync(context, () => GetForOwnerCoreAsync(ownerItemId, cancellationToken), cancellationToken);

    private Task<List<MediaRelatedVideo>> GetForOwnerCoreAsync(
        Guid ownerItemId,
        CancellationToken cancellationToken = default) =>
        context.MediaRelatedVideos.AsNoTracking()
            .Where(relation => relation.OwnerItemId == ownerItemId)
            .OrderBy(relation => relation.Kind)
            .ThenBy(relation => relation.SortOrder)
            .ThenBy(relation => relation.VideoItem.Name)
            .Include(relation => relation.VideoItem).ThenInclude(item => item.Versions).ThenInclude(version => version.Parts).ThenInclude(part => part.File).ThenInclude(file => file.MediaStreams)
            .Include(relation => relation.VideoItem).ThenInclude(item => item.Images).ThenInclude(image => image.MediaFile)
            .Include(relation => relation.VideoItem).ThenInclude(item => item.Artwork).ThenInclude(image => image.Asset)
            .AsSplitQuery()
            .ToListAsync(cancellationToken);

    public Task<MediaRelatedVideo?> GetOwnerAsync(
        Guid videoItemId,
        CancellationToken cancellationToken = default) =>
        context.MediaRelatedVideos.AsNoTracking()
            .Include(relation => relation.OwnerItem)
            .FirstOrDefaultAsync(relation => relation.VideoItemId == videoItemId, cancellationToken);

    internal bool HasTransaction => context.Database.CurrentTransaction is not null;

    public Task<bool> SetOwnerAsync(
        Guid videoItemId, Guid ownerItemId, MediaRelatedVideoKind kind,
        IReadOnlyDictionary<Guid, long> expectedRevisions,
        int sortOrder = 0, bool allowReassign = false, CancellationToken cancellationToken = default)
    {
        if (videoItemId == Guid.Empty || ownerItemId == Guid.Empty || videoItemId == ownerItemId ||
            sortOrder < 0 || !Enum.IsDefined(kind))
            throw new ArgumentException("Invalid related-video relationship.");
        return ChangeAsync(videoItemId, ownerItemId, kind, sortOrder, allowReassign, expectedRevisions, cancellationToken);
    }

    public Task<bool> RemoveAsync(Guid videoItemId, IReadOnlyDictionary<Guid, long> expectedRevisions,
        CancellationToken cancellationToken = default)
    {
        if (videoItemId == Guid.Empty) throw new ArgumentException("A video identity is required.");
        return ChangeAsync(videoItemId, null, default, 0, false, expectedRevisions, cancellationToken);
    }

    private async Task<bool> ChangeAsync(Guid videoItemId, Guid? ownerItemId, MediaRelatedVideoKind kind,
        int sortOrder, bool allowReassign, IReadOnlyDictionary<Guid, long> expectedRevisions, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(expectedRevisions);
        var expected = expectedRevisions.ToDictionary(x => x.Key, x => x.Value);
        if (context.HasPendingChanges) throw new InvalidOperationException("Save pending edits before changing related videos.");
        context.ChangeTracker.Clear();
        await using var owned = context.Database.CurrentTransaction is null ? await context.Database.BeginTransactionAsync(token) : null;
        var transaction = owned ?? context.Database.CurrentTransaction!;
        var savepoint = "related_video_" + Guid.NewGuid().ToString("N");
        if (owned is null) await transaction.CreateSavepointAsync(savepoint, token);
        try
        {
            var relation = await context.MediaRelatedVideos.SingleOrDefaultAsync(x => x.VideoItemId == videoItemId, token);
            var ids = new[] { videoItemId, ownerItemId, relation?.OwnerItemId }.OfType<Guid>().Distinct().ToArray();
            var items = await context.MediaItems.IgnoreAutoIncludes().Where(x => ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id, token);
            if (items.Count != ids.Length) throw new KeyNotFoundException("A related-video media item no longer exists.");
            foreach (var item in items.Values)
                if (!expected.TryGetValue(item.Id, out var revision) || revision != item.Revision)
                    throw new DbUpdateConcurrencyException("The related-video media changed after it was read.");
            if (ownerItemId is { } owner)
            {
                var ownerKind = context.Entry(items[owner]).Property<MediaItemKind>("ItemKind").CurrentValue;
                var videoKind = context.Entry(items[videoItemId]).Property<MediaItemKind>("ItemKind").CurrentValue;
                if (ownerKind is not (MediaItemKind.Movie or MediaItemKind.TvSeason) ||
                    videoKind is not (MediaItemKind.Video or MediaItemKind.VideoRecording))
                    throw new InvalidOperationException("These media types cannot form a related-video relationship.");
                if (relation is not null && relation.OwnerItemId != owner && !allowReassign)
                    throw new InvalidOperationException("related-video.owner-conflict");
                if (relation is null)
                {
                    relation = new MediaRelatedVideo { VideoItemId = videoItemId };
                    context.MediaRelatedVideos.Add(relation);
                }
                relation.OwnerItemId = owner; relation.Kind = kind; relation.SortOrder = sortOrder;
            }
            else if (relation is not null) context.MediaRelatedVideos.Remove(relation);
            var changed = context.HasPendingChanges;
            if (changed) await context.SaveChangesAsync(token);
            if (owned is not null) await transaction.CommitAsync(token);
            else await transaction.ReleaseSavepointAsync(savepoint, token);
            return changed;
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
}
