using Microsoft.EntityFrameworkCore;

namespace Koukei.Data.Services;

/// <summary>Explicit inclusion only: never resolves works by name or provider identity.</summary>
internal sealed class LibraryMembershipStore(KoukeiDbContext context)
{
    internal Task<List<LibraryIncludedItem>> ReadItemsAsync(Guid libraryId, string? afterName, Guid? afterId,
        int take, CancellationToken token = default)
    {
        if (libraryId == Guid.Empty || take is < 1 or > 60 || (afterName is null) != (afterId is null) || afterId == Guid.Empty)
            throw new ArgumentException("Invalid library page request.");
        var items = context.MediaItems.AsNoTracking().IgnoreAutoIncludes()
            .Where(x => x.LibraryMemberships.Any(link => link.LibraryId == libraryId));
        if (afterName is not null && afterId is { } id)
            items = items.Where(x => SqliteQueryFunctions.AfterText(x.Name, afterName) ||
                x.Name == afterName && SqliteQueryFunctions.AfterId(x.Id, id));
        return items.OrderBy(x => x.Name).ThenBy(x => x.Id).Take(take + 1)
            .Select(x => new LibraryIncludedItem(x.Id, x.Name, x.Revision)).ToListAsync(token);
    }

    internal async Task<(long LibraryRevision, long ItemRevision, bool Included)> ReadAsync(
        Guid libraryId, Guid itemId, CancellationToken token = default)
    {
        await using var transaction = context.Database.CurrentTransaction is null
            ? await context.Database.BeginTransactionAsync(token) : null;
        var library = await context.MediaLibraries.Where(x => x.Id == libraryId)
            .Select(x => (long?)x.Revision).SingleOrDefaultAsync(token);
        var item = await context.MediaItems.Where(x => x.Id == itemId)
            .Select(x => (long?)x.Revision).SingleOrDefaultAsync(token);
        if (library is null || item is null)
            throw new KeyNotFoundException("The library or media item no longer exists.");
        var included = await context.LibraryMemberships.AnyAsync(x => x.LibraryId == libraryId && x.ItemId == itemId, token);
        if (transaction is not null) await transaction.CommitAsync(token);
        return (library.Value, item.Value, included);
    }

    internal async Task<bool> SetIncludedAsync(Guid libraryId, Guid itemId, bool included,
        long expectedLibraryRevision, long expectedItemRevision, CancellationToken token = default)
    {
        if (libraryId == Guid.Empty || itemId == Guid.Empty)
            throw new ArgumentException("Library and media identities are required.");
        if (context.HasPendingChanges)
            throw new InvalidOperationException("Save pending edits before changing library inclusion.");
        context.ChangeTracker.Clear();
        await using var owned = context.Database.CurrentTransaction is null
            ? await context.Database.BeginTransactionAsync(token) : null;
        var transaction = owned ?? context.Database.CurrentTransaction!;
        var savepoint = "inclusion_" + Guid.NewGuid().ToString("N");
        if (owned is null) await transaction.CreateSavepointAsync(savepoint, token);
        try
        {
            var libraryRevision = await context.MediaLibraries.Where(x => x.Id == libraryId)
                .Select(x => (long?)x.Revision).SingleOrDefaultAsync(token);
            var itemRevision = await context.MediaItems.Where(x => x.Id == itemId)
                .Select(x => (long?)x.Revision).SingleOrDefaultAsync(token);
            if (libraryRevision is null || itemRevision is null)
                throw new KeyNotFoundException("The library or media item no longer exists.");
            if (libraryRevision != expectedLibraryRevision || itemRevision != expectedItemRevision)
                throw new DbUpdateConcurrencyException("Library inclusion changed after it was read.");
            var existing = context.LibraryMemberships.Where(x => x.LibraryId == libraryId && x.ItemId == itemId);
            var changed = await existing.AnyAsync(token) != included;
            if (changed)
            {
                var now = DateTimeOffset.UtcNow;
                if (included)
                    await context.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO LibraryMembership (LibraryId, ItemId, DateAdded) VALUES ({libraryId}, {itemId}, {now})", token);
                else
                    await existing.ExecuteDeleteAsync(token);
                if (await context.MediaLibraries.Where(x => x.Id == libraryId && x.Revision == expectedLibraryRevision)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.Revision, x => x.Revision + 1)
                        .SetProperty(x => x.DateLastSaved, now), token) != 1 ||
                    await context.MediaItems.Where(x => x.Id == itemId && x.Revision == expectedItemRevision)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.Revision, x => x.Revision + 1)
                        .SetProperty(x => x.DateLastSaved, now), token) != 1)
                    throw new DbUpdateConcurrencyException("Library inclusion changed during save.");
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
}

internal sealed record LibraryIncludedItem(Guid Id, string Name, long Revision);
