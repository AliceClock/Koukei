using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class PlaylistServiceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Failed_reorder_or_remove_rolls_back_entries_order_and_revision(bool remove)
    {
        await using var database = await TestDatabase.CreateAsync();
        var context = database.Context;
        var movies = new[] { new Movie { Name = "First" }, new Movie { Name = "Second" }, new Movie { Name = "Third" } };
        context.AddRange(movies);
        await context.SaveChangesAsync();
        var service = new PlaylistService(context);
        var playlist = await service.CreateAsync("List");
        await service.AddItemsAsync(playlist.Id, movies.Select(x => x.Id).ToArray(), playlist.Revision);
        var revision = playlist.Revision;
        var before = await context.PlaylistItems.AsNoTracking().OrderBy(x => x.SortOrder).ToArrayAsync();
        var saves = 0;
        EventHandler<SavingChangesEventArgs> fail = (_, _) =>
        {
            if (++saves == 2) throw new InvalidOperationException("Injected write failure");
        };
        context.SavingChanges += fail;
        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            {
                if (remove) await service.RemoveItemAsync(before[0].Id, revision);
                else await service.MoveItemAsync(before[2].Id, 0, revision);
            });
        }
        finally { context.SavingChanges -= fail; }
        Assert.False(context.ChangeTracker.HasChanges());
        var after = await context.PlaylistItems.AsNoTracking().OrderBy(x => x.SortOrder).ToArrayAsync();
        Assert.Equal(before.Select(x => (x.Id, x.SortOrder)), after.Select(x => (x.Id, x.SortOrder)));
        Assert.Equal(revision, (await service.GetAsync(playlist.Id))!.Revision);
        Assert.True(await service.MoveItemAsync(before[2].Id, 0, revision));
        Assert.Equal(revision + 1, (await service.GetAsync(playlist.Id))!.Revision);
    }

    [Fact]
    public async Task Stale_edit_and_reorder_cannot_overwrite_a_newer_playlist()
    {
        await using var database = await TestDatabase.CreateAsync();
        var service = new PlaylistService(database.Context);
        var movie = new Movie { Name = "Movie" };
        database.Context.Add(movie);
        await database.Context.SaveChangesAsync();
        var playlist = await service.CreateAsync("Original");
        await service.AddItemsAsync(playlist.Id, [movie.Id], playlist.Revision);
        var revision = playlist.Revision;
        var entry = await database.Context.PlaylistItems.SingleAsync();
        await service.UpdateAsync(playlist.Id, revision, "Saved");
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.UpdateAsync(playlist.Id, revision, "Stale"));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.MoveItemAsync(entry.Id, 0, revision));
        var saved = (await service.GetAsync(playlist.Id))!;
        Assert.Equal("Saved", saved.Name);
        Assert.Equal(revision + 1, saved.Revision);
        Assert.Equal(saved.Revision, (await service.ListAsync()).Single().Revision);
    }

    [Fact]
    public async Task Stale_no_op_edit_checks_persisted_revision_even_when_entity_is_tracked()
    {
        await using var database = await TestDatabase.CreateAsync();
        var service = new PlaylistService(database.Context);
        var playlist = await service.CreateAsync("Unchanged title");
        var revision = playlist.Revision;
        await database.Context.Playlists.Where(x => x.Id == playlist.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.Revision, revision + 1));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.UpdateAsync(playlist.Id, revision, "Unchanged title"));
        Assert.Equal(revision + 1, (await service.GetAsync(playlist.Id))!.Revision);
    }

    [Fact]
    public async Task Playlist_lifecycle_keeps_counts_and_sort_order_consistent()
    {
        await using var database = await TestDatabase.CreateAsync();
        var context = database.Context;
        var first = new Movie { Name = "First" };
        var second = new Movie { Name = "Second" };
        var third = new Movie { Name = "Third" };
        context.Movies.AddRange(first, second, third);
        await context.SaveChangesAsync();

        var service = new PlaylistService(context);
        var playlist = await service.CreateAsync("  Favorites  ", "   ");
        var addResult = await service.AddItemsAsync(
            playlist.Id,
            [first.Id, second.Id, first.Id, Guid.Empty, Guid.NewGuid()], playlist.Revision);

        Assert.Equal("Favorites", playlist.Name);
        Assert.Equal("FAVORITES", playlist.SortName);
        Assert.Null(playlist.Description);
        Assert.Equal(2, addResult.AddedCount);
        Assert.Equal(0, addResult.DuplicateCount);
        Assert.Equal(1, addResult.MissingCount);

        var duplicateResult = await service.AddItemsAsync(
            playlist.Id,
            [first.Id, third.Id, Guid.NewGuid()], playlist.Revision);
        Assert.Equal(1, duplicateResult.AddedCount);
        Assert.Equal(1, duplicateResult.DuplicateCount);
        Assert.Equal(1, duplicateResult.MissingCount);

        var ordered = await context.PlaylistItems.AsNoTracking()
            .Where(item => item.PlaylistId == playlist.Id)
            .OrderBy(item => item.SortOrder)
            .ToListAsync();
        Assert.Equal([0, 1, 2], ordered.Select(item => item.SortOrder));

        Assert.True(await service.MoveItemAsync(ordered[2].Id, -10, playlist.Revision));
        ordered = await context.PlaylistItems.AsNoTracking()
            .Where(item => item.PlaylistId == playlist.Id)
            .OrderBy(item => item.SortOrder)
            .ToListAsync();
        Assert.Equal(third.Id, ordered[0].ItemId);
        Assert.Equal([0, 1, 2], ordered.Select(item => item.SortOrder));

        Assert.True(await service.RemoveItemAsync(ordered[1].Id, playlist.Revision));
        var remainingOrders = await context.PlaylistItems.AsNoTracking()
            .Where(item => item.PlaylistId == playlist.Id)
            .OrderBy(item => item.SortOrder)
            .Select(item => item.SortOrder)
            .ToListAsync();
        Assert.Equal([0, 1], remainingOrders);

        Assert.Equal(2, await service.ClearAsync(playlist.Id, playlist.Revision));
        Assert.Empty(await context.PlaylistItems.Where(item => item.PlaylistId == playlist.Id).ToListAsync());
        Assert.True(await service.DeleteAsync(playlist.Id, (await service.GetAsync(playlist.Id))?.Revision ?? playlist.Revision));
        Assert.False(await service.DeleteAsync(playlist.Id, (await service.GetAsync(playlist.Id))?.Revision ?? playlist.Revision));
    }
}
