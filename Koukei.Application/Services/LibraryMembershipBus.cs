using Koukei.Data;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Application.Services;

internal sealed class LibraryMembershipBus(LibraryMembershipStore store, KoukeiDbContext context,
    MediaContentChangeNotifier changes) : ILibraryMembershipBus
{
    public async Task<LibraryInclusionPage> GetItemsAsync(Guid libraryId, LibraryInclusionCursor? cursor = null,
        int take = 60, CancellationToken cancellationToken = default)
    {
        if (cursor is not null && (cursor.LibraryId != libraryId || cursor.Name is null))
            throw new ArgumentException("The cursor belongs to another library or is invalid.", nameof(cursor));
        var rows = await store.ReadItemsAsync(libraryId, cursor?.Name, cursor?.ItemId, take, cancellationToken);
        var hasMore = rows.Count > take;
        var items = rows.Take(take).Select(x => new LibraryIncludedWork(x.Id, x.Name, x.Revision)).ToArray();
        return new(items, hasMore ? new LibraryInclusionCursor(libraryId, items[^1].Name, items[^1].Id) : null);
    }

    public async Task<LibraryInclusionState> GetAsync(Guid libraryId, Guid itemId, CancellationToken cancellationToken = default)
    {
        var state = await store.ReadAsync(libraryId, itemId, cancellationToken);
        return new(libraryId, itemId, state.Included, state.LibraryRevision, state.ItemRevision);
    }

    public async Task SetIncludedAsync(LibraryInclusionState expected, bool included, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(expected);
        var ownsCommit = context.Database.CurrentTransaction is null;
        bool changed;
        try
        {
            changed = await store.SetIncludedAsync(expected.LibraryId, expected.ItemId, included,
                expected.LibraryRevision, expected.ItemRevision, cancellationToken);
        }
        catch (DbUpdateConcurrencyException) { throw new LibraryInclusionConflictException(); }
        if (ownsCommit && changed) changes.Publish();
    }
}
