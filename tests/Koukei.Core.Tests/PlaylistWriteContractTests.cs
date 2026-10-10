using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class PlaylistWriteContractTests
{
    [Fact]
    public async Task Stale_add_remove_clear_delete_and_empty_requests_preserve_the_saved_playlist()
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var first = new Movie { Name = "First" }; var second = new Movie { Name = "Second" };
        db.AddRange(first, second); await db.SaveChangesAsync();
        var store = new PlaylistService(db); var playlist = await store.CreateAsync("List"); var old = playlist.Revision;
        var added = await store.AddItemsAsync(playlist.Id, [first.Id], old);
        var entry = await db.PlaylistItems.AsNoTracking().SingleAsync();
        Assert.Equal(old + 1, added.Revision);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => store.AddItemsAsync(playlist.Id, [second.Id], old));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => store.AddItemsAsync(playlist.Id, [], old));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => store.AddItemAsync(playlist.Id, second.Id, old));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => store.RemoveItemAsync(entry.Id, old));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => store.RemoveItemsAsync(playlist.Id, [], old));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => store.ClearAsync(playlist.Id, old));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => store.DeleteAsync(playlist.Id, old));
        Assert.Equal(entry.Id, (await db.PlaylistItems.AsNoTracking().SingleAsync()).Id);
        Assert.Equal(added.Revision, (await store.GetAsync(playlist.Id))!.Revision);
        var duplicate = await store.AddItemsAsync(playlist.Id, [first.Id], added.Revision);
        Assert.Equal(0, duplicate.AddedCount); Assert.Equal(added.Revision, duplicate.Revision);
        Assert.Equal(1, await store.ClearAsync(playlist.Id, duplicate.Revision));
        var current = (await store.GetAsync(playlist.Id))!.Revision;
        Assert.Equal(0, await store.ClearAsync(playlist.Id, current));
        Assert.Equal(current, (await store.GetAsync(playlist.Id))!.Revision);
    }

    [Fact]
    public async Task Unchanged_reordering_checks_the_original_version_without_touching_data()
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var movie = new Movie { Name = "Movie" }; db.Add(movie); await db.SaveChangesAsync();
        var store = new PlaylistService(db); var list = await store.CreateAsync("List"); var original = list.Revision;
        var added = await store.AddItemsAsync(list.Id, [movie.Id], list.Revision);
        var entry = await db.PlaylistItems.AsNoTracking().SingleAsync();
        Assert.False(await store.MoveItemAsync(entry.Id, 100, added.Revision));
        Assert.Equal(added.Revision, (await store.GetAsync(list.Id))!.Revision);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => store.MoveItemAsync(entry.Id, 0, original));
        Assert.Equal(entry.SortOrder, (await db.PlaylistItems.AsNoTracking().SingleAsync()).SortOrder);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Removal_failure_rolls_back_only_its_operation_and_preserves_outer_work(bool outer)
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var first = new Movie { Name = "First" }; var second = new Movie { Name = "Second" };
        db.AddRange(first, second); await db.SaveChangesAsync(); var store = new PlaylistService(db);
        var playlist = await store.CreateAsync("List"); var added = await store.AddItemsAsync(playlist.Id, [first.Id, second.Id], playlist.Revision);
        var before = await db.PlaylistItems.AsNoTracking().OrderBy(x => x.SortOrder).ToArrayAsync();
        await using var transaction = outer ? await db.Database.BeginTransactionAsync() : null;
        var sentinel = new Movie { Name = "Outer saved work" };
        if (outer) { db.Add(sentinel); await db.SaveChangesAsync(); }
        var saves = 0; EventHandler<SavingChangesEventArgs> fail = (_, _) => { if (++saves == 2) throw new InvalidOperationException("Injected failure"); };
        db.SavingChanges += fail;
        try { await Assert.ThrowsAsync<InvalidOperationException>(() => store.RemoveItemsAsync(playlist.Id, [before[0].Id], added.Revision)); }
        finally { db.SavingChanges -= fail; }
        var after = await db.PlaylistItems.AsNoTracking().OrderBy(x => x.SortOrder).ToArrayAsync();
        Assert.Equal(before.Select(x => (x.Id, x.SortOrder)), after.Select(x => (x.Id, x.SortOrder)));
        Assert.Equal(added.Revision, (await store.GetAsync(playlist.Id))!.Revision);
        if (outer) { Assert.True(await db.MediaItems.AnyAsync(x => x.Id == sentinel.Id)); await transaction!.CommitAsync(); }
        Assert.Equal(1, await store.RemoveItemsAsync(playlist.Id, [before[0].Id], added.Revision));
    }
}
