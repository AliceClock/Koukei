using Koukei.Data.Dtos;
using Koukei.Data.Enums;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Data.Services;

internal sealed record RelatedMediaIdentity(Guid Id, string Name, MediaItemKind Kind, long Revision);
internal sealed record MediaRelationState(IReadOnlyList<MediaRelationValue> Relations, IReadOnlyList<RelatedMediaIdentity> Items);

internal sealed class MediaRelationStore(KoukeiDbContext context)
{
    internal async Task<MediaRelationState> GetStateAsync(Guid itemId, CancellationToken token)
    {
        await using var transaction = context.Database.CurrentTransaction is null ? await context.Database.BeginTransactionAsync(token) : null;
        var relations = await ReadAsync(itemId, token);
        var ids = relations.SelectMany(x => new[] { x.SourceId, x.TargetId }).Append(itemId).Distinct().ToArray();
        var items = await context.MediaItems.AsNoTracking().Where(x => ids.Contains(x.Id))
            .Select(x => new RelatedMediaIdentity(x.Id, x.Name, EF.Property<MediaItemKind>(x, "ItemKind"), x.Revision)).ToListAsync(token);
        if (items.Count != ids.Length) throw new KeyNotFoundException("A related media item no longer exists.");
        if (transaction is not null) await transaction.CommitAsync(token);
        return new(relations, items);
    }

    internal Task<List<MediaRelationValue>> ReadAsync(Guid itemId, CancellationToken token = default) =>
        context.MediaRelations.AsNoTracking().Where(x => x.SourceId == itemId || x.TargetId == itemId)
            .OrderBy(x => x.Kind).ThenBy(x => x.SortOrder).ThenBy(x => x.Id)
            .Select(x => new MediaRelationValue(x.Id, x.SourceId, x.TargetId, x.Kind, x.SortOrder)).ToListAsync(token);

    internal async Task<bool> SaveAsync(Guid itemId, IReadOnlyList<MediaRelationValue> values,
        IReadOnlyDictionary<Guid, long> expectedRevisions, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(expectedRevisions);
        values = values.ToArray();
        expectedRevisions = expectedRevisions.ToDictionary(x => x.Key, x => x.Value);
        if (context.HasPendingChanges) throw new InvalidOperationException("Save pending edits before changing media relations.");
        // SQL updates below revise both endpoints. Do not leave tracked entities with obsolete
        // concurrency tokens for a later edit in this scope; unsaved edits were rejected above.
        context.ChangeTracker.Clear();
        if (itemId == Guid.Empty || values.Any(x => x.Id == Guid.Empty || x.SourceId == x.TargetId || x.SortOrder < 0 ||
            !Enum.IsDefined(x.Kind) || (x.SourceId != itemId && x.TargetId != itemId)) ||
            values.DistinctBy(x => x.Id).Count() != values.Count ||
            values.DistinctBy(x => (x.SourceId, x.TargetId, x.Kind)).Count() != values.Count)
            throw new ArgumentException("Invalid media relations.", nameof(values));
        await using var owned = context.Database.CurrentTransaction is null ? await context.Database.BeginTransactionAsync(token) : null;
        var transaction = owned ?? context.Database.CurrentTransaction!;
        var savepoint = "relations_" + Guid.NewGuid().ToString("N");
        if (owned is null) await transaction.CreateSavepointAsync(savepoint, token);
        try
        {
            var previous = await ReadAsync(itemId, token);
            var ids = previous.Concat(values).SelectMany(x => new[] { x.SourceId, x.TargetId }).Append(itemId).Distinct().ToArray();
            var items = await context.MediaItems.Where(x => ids.Contains(x.Id))
                .Select(x => new { x.Id, x.Revision, Kind = EF.Property<MediaItemKind>(x, "ItemKind") }).ToDictionaryAsync(x => x.Id, token);
            if (items.Count != ids.Length) throw new KeyNotFoundException("A related media item no longer exists.");
            foreach (var item in items.Values)
                if (!expectedRevisions.TryGetValue(item.Id, out var revision) || revision != item.Revision)
                    throw new DbUpdateConcurrencyException("The media relations changed after they were read.");
            if (values.Any(x => !Allows(x.Kind, items[x.SourceId].Kind, items[x.TargetId].Kind)))
                throw new ArgumentException("These media types cannot form this relation.", nameof(values));
            var requestedIds = values.Select(x => x.Id).ToArray();
            if (await context.MediaRelations.AnyAsync(x => requestedIds.Contains(x.Id) && x.SourceId != itemId && x.TargetId != itemId, token))
                throw new ArgumentException("A relation identity belongs to another pair of works.", nameof(values));
            var changed = !previous.OrderBy(x => x.Id).SequenceEqual(values.OrderBy(x => x.Id));
            if (changed)
            {
                await context.MediaRelations.Where(x => x.SourceId == itemId || x.TargetId == itemId).ExecuteDeleteAsync(token);
                foreach (var value in values)
                    await context.Database.ExecuteSqlInterpolatedAsync($"""
                        INSERT INTO MediaRelations (Id, SourceId, TargetId, Kind, SortOrder)
                        VALUES ({value.Id}, {value.SourceId}, {value.TargetId}, {(int)value.Kind}, {value.SortOrder})
                        """, token);
                var now = DateTimeOffset.UtcNow;
                foreach (var item in items.Values)
                    if (await context.MediaItems.Where(x => x.Id == item.Id && x.Revision == item.Revision).ExecuteUpdateAsync(
                        updates => updates.SetProperty(x => x.Revision, x => x.Revision + 1).SetProperty(x => x.DateLastSaved, now), token) != 1)
                        throw new DbUpdateConcurrencyException("A related media item was changed.");
            }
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
            throw;
        }
        finally { context.ChangeTracker.Clear(); }
    }

    internal async Task RestoreAsync(Guid itemId, IReadOnlyList<MediaRelationValue> values, CancellationToken token)
    {
        if (context.Database.CurrentTransaction is null) throw new InvalidOperationException("Restoring relations requires a transaction.");
        var ids = (await ReadAsync(itemId, token)).Concat(values).SelectMany(x => new[] { x.SourceId, x.TargetId }).Append(itemId).Distinct().ToArray();
        var revisions = await context.MediaItems.Where(x => ids.Contains(x.Id)).Select(x => new { x.Id, x.Revision })
            .ToDictionaryAsync(x => x.Id, x => x.Revision, token);
        await SaveAsync(itemId, values, revisions, token);
    }

    internal async Task PruneInvalidAsync(Guid itemId, CancellationToken token)
    {
        var previous = await ReadAsync(itemId, token);
        if (previous.Count == 0) return;
        var ids = previous.SelectMany(x => new[] { x.SourceId, x.TargetId }).Distinct().ToArray();
        var kinds = await context.MediaItems.Where(x => ids.Contains(x.Id))
            .Select(x => new { x.Id, Kind = EF.Property<MediaItemKind>(x, "ItemKind") }).ToDictionaryAsync(x => x.Id, x => x.Kind, token);
        await RestoreAsync(itemId, previous.Where(x => Allows(x.Kind, kinds[x.SourceId], kinds[x.TargetId])).ToArray(), token);
    }

    internal static bool Allows(MediaRelationKind kind, MediaItemKind source, MediaItemKind target) => (kind, source, target) switch
    {
        (MediaRelationKind.AudioAdaptation, MediaItemKind.AudioBook, MediaItemKind.Book) => true,
        (MediaRelationKind.AudioAdaptation, MediaItemKind.AudioBookSeries, MediaItemKind.BookSeries) => true,
        (MediaRelationKind.MusicVideo, MediaItemKind.MusicVideo, MediaItemKind.Music) => true,
        _ => false
    };
}
