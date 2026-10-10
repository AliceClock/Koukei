using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Document.Book;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class LibraryMembershipTests
{
    [Fact]
    public async Task Explicit_sharing_and_removal_preserve_independent_namesakes()
    {
        using var temp = new TempDirectory();
        var path = temp.GetPath("inclusion.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var first = new MediaLibrary { Name = "Same" };
        var second = new MediaLibrary { Name = "Same" };
        var item = new Book { Name = "Same" };
        var namesake = new Book { Name = "Same" };
        db.AddRange(first, second, item, namesake);
        await db.SaveChangesAsync();
        var store = new LibraryMembershipStore(db);
        await store.SetIncludedAsync(first.Id, item.Id, true, first.Revision, item.Revision);
        var revision = await db.MediaItems.Where(x => x.Id == item.Id).Select(x => x.Revision).SingleAsync();
        await store.SetIncludedAsync(second.Id, item.Id, true, second.Revision, revision);
        Assert.Equal(2, await db.LibraryMemberships.CountAsync());
        Assert.False(await db.LibraryMemberships.AnyAsync(x => x.ItemId == namesake.Id));
        var metadata = new MetadataStore(db);
        var sharedSnapshot = await metadata.GetItemSnapshotAsync(item.Id);
        Assert.NotNull(sharedSnapshot);
        Assert.Null(sharedSnapshot.LibraryId);
        Assert.Equal(new[] { first.Id, second.Id }.Order(), sharedSnapshot.LibraryIds);
        foreach (var libraryId in new[] { first.Id, second.Id })
            Assert.Equal(item.Id, Assert.Single(await metadata.ResolveRefreshItemIdsAsync(libraryId, null, true)));
        var browse = new MediaLibraryService(db);
        foreach (var libraryId in new[] { first.Id, second.Id })
            Assert.Equal(item.Id, Assert.Single((await browse.SearchAsync(new() { LibraryId = libraryId })).Items).Id);
        Assert.Equal(item.Id, Assert.Single((await browse.SearchAsync(new() { OnlyManaged = true })).Items).Id);
        Assert.Equal(namesake.Id, Assert.Single((await browse.SearchAsync(new() { OnlyUnmanaged = true })).Items).Id);
        revision = await db.MediaItems.Where(x => x.Id == item.Id).Select(x => x.Revision).SingleAsync();
        var libraryRevision = await db.MediaLibraries.Where(x => x.Id == first.Id).Select(x => x.Revision).SingleAsync();
        await store.SetIncludedAsync(first.Id, item.Id, false, libraryRevision, revision);
        Assert.Equal(second.Id, (await db.LibraryMemberships.SingleAsync()).LibraryId);
        Assert.Equal(2, await db.MediaItems.CountAsync());
        var remainingSnapshot = await metadata.GetItemSnapshotAsync(item.Id);
        Assert.Equal(second.Id, remainingSnapshot!.LibraryId);
        Assert.Equal([second.Id], remainingSnapshot.LibraryIds);
        Assert.Empty((await browse.SearchAsync(new() { LibraryId = first.Id })).Items);
        Assert.Equal(item.Id, Assert.Single((await browse.SearchAsync(new() { LibraryId = second.Id })).Items).Id);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() =>
            store.SetIncludedAsync(first.Id, item.Id, true, libraryRevision, revision));
        Assert.Single(await db.LibraryMemberships.ToListAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Failed_owner_update_rolls_back_inclusion_and_both_revisions(bool outer)
    {
        using var temp = new TempDirectory();
        var path = temp.GetPath("failure.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var library = new MediaLibrary { Name = "Library" };
        var item = new Book { Name = "Book" };
        db.AddRange(library, item);
        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER FailInclusion BEFORE UPDATE ON MediaItems BEGIN SELECT RAISE(ABORT, 'injected'); END");
        await using var transaction = outer ? await db.Database.BeginTransactionAsync() : null;
        await Assert.ThrowsAnyAsync<Exception>(() => new LibraryMembershipStore(db)
            .SetIncludedAsync(library.Id, item.Id, true, library.Revision, item.Revision));
        Assert.Empty(await db.LibraryMemberships.ToListAsync());
        Assert.Equal(library.Revision, await db.MediaLibraries.Select(x => x.Revision).SingleAsync());
        Assert.Equal(item.Revision, await db.MediaItems.Select(x => x.Revision).SingleAsync());
        if (transaction is not null) await transaction.CommitAsync();
    }
}
