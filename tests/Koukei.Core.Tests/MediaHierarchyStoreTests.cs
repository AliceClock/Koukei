using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Entities.Video.TV;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class MediaHierarchyStoreTests
{
    private static Task<Dictionary<Guid, long>> Revisions(KoukeiDbContext db) =>
        db.MediaItems.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Revision);

    [Fact]
    public async Task Saved_edges_use_the_original_request_when_caller_changes_its_list_during_save()
    {
        var token = TestContext.Current.CancellationToken;
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var first = new MovieSeries { Name = "Same" }; var second = new MovieSeries { Name = "Same" };
        var movie = new Movie { Name = "Movie" }; db.AddRange(first, second, movie); await db.SaveChangesAsync(token);
        var request = new List<MediaMembershipAssignment> { new(movie.Id, first.Id, 3) };
        var revisions = await Revisions(db);
        EventHandler<SavingChangesEventArgs> change = (_, _) => request[0] = new(movie.Id, second.Id, 9);
        db.SavingChanges += change;
        try { await new MediaHierarchyStore(db).SaveAsync(request, revisions, token); }
        finally { db.SavingChanges -= change; }
        var edge = await db.MediaMemberships.AsNoTracking().SingleAsync(token);
        Assert.Equal(first.Id, edge.ParentId); Assert.Equal(3, edge.SortOrder);
        Assert.Equal(revisions[first.Id] + 1, await db.MediaItems.Where(x => x.Id == first.Id).Select(x => x.Revision).SingleAsync(token));
        Assert.Equal(revisions[second.Id], await db.MediaItems.Where(x => x.Id == second.Id).Select(x => x.Revision).SingleAsync(token));
        Assert.Empty(db.ChangeTracker.Entries());
    }

    [Fact]
    public async Task Revision_dictionary_is_frozen_before_database_reads_materialize_entities()
    {
        var token = TestContext.Current.CancellationToken;
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var parent = new MovieSeries { Name = "Parent" }; var movie = new Movie { Name = "Movie" };
        db.AddRange(parent, movie); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var revisions = await Revisions(db);
        EventHandler<Microsoft.EntityFrameworkCore.ChangeTracking.EntityTrackedEventArgs> change = (_, args) =>
        {
            if (args.FromQuery && args.Entry.Entity is MediaItem) revisions.Clear();
        };
        db.ChangeTracker.Tracked += change;
        try { await new MediaHierarchyStore(db).SaveAsync([new(movie.Id, parent.Id, 0)], revisions, token); }
        finally { db.ChangeTracker.Tracked -= change; }
        Assert.Empty(revisions);
        Assert.Equal(parent.Id, (await db.MediaMemberships.AsNoTracking().SingleAsync(token)).ParentId);
        Assert.Empty(db.ChangeTracker.Entries());
    }

    [Fact]
    public async Task Schema_check_rejects_a_named_but_disabled_cycle_trigger()
    {
        await using var database = await TestDatabase.CreateAsync();
        var db = database.Context;
        await db.Database.ExecuteSqlRawAsync("""
            DROP TRIGGER MediaMembership_Cycle0;
            CREATE TRIGGER MediaMembership_Cycle0 BEFORE INSERT ON MediaMembership
            BEGIN SELECT 1; END;
            """);
        var errors = await SchemaDefinitionVerifier.CompareAsync(
            (Microsoft.Data.Sqlite.SqliteConnection)db.Database.GetDbConnection(), CancellationToken.None);
        Assert.Contains("Containment cycle constraints", errors);
    }

    [Fact]
    public async Task Recursive_ancestors_follow_moves_and_detach_preserves_media_identity()
    {
        await using var database = await TestDatabase.CreateAsync();
        var db = database.Context;
        var first = new TvSeries { Name = "Namesake" };
        var second = new TvSeries { Name = "Namesake" };
        var season = new TvSeason { Name = "Season" };
        var episode = new TvEpisode { Name = "Episode" };
        db.AddRange(first, second, season, episode);
        await db.SaveChangesAsync();
        var store = new MediaHierarchyStore(db);
        await store.SaveAsync([new(season.Id, first.Id, 0), new(episode.Id, season.Id, 0)], await Revisions(db));
        Assert.Equal(new[] { new MediaAncestor(season.Id, 1), new MediaAncestor(first.Id, 2) }, await store.GetAncestorsAsync(episode.Id));
        Assert.Equal(new[] { new MediaDescendant(season.Id, 1), new MediaDescendant(episode.Id, 2) }, await store.GetDescendantsAsync(first.Id));
        await store.SaveAsync([new(season.Id, second.Id, 7)], await Revisions(db));
        Assert.Empty(await store.GetDescendantsAsync(first.Id));
        Assert.Equal(second.Id, (await store.GetAncestorsAsync(episode.Id))[1].Id);
        Assert.Equal(7, (await db.MediaMemberships.AsNoTracking().SingleAsync(x => x.ChildId == season.Id)).SortOrder);
        await store.SaveAsync([new(episode.Id, null, 0)], await Revisions(db));
        Assert.Empty(await store.GetAncestorsAsync(episode.Id));
        Assert.Equal(4, await db.MediaItems.CountAsync());
    }

    [Fact]
    public async Task Containment_joins_the_callers_transaction_without_committing_it()
    {
        await using var database = await TestDatabase.CreateAsync();
        var db = database.Context;
        var parent = new MovieSeries { Name = "Parent" };
        var child = new Movie { Name = "Child" };
        db.AddRange(parent, child);
        await db.SaveChangesAsync();
        var before = await Revisions(db);
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            await new MediaHierarchyStore(db).SaveAsync([new(child.Id, parent.Id, 0)], before);
            Assert.Single(await db.MediaMemberships.AsNoTracking().ToListAsync());
            await transaction.RollbackAsync();
        }
        db.ChangeTracker.Clear();
        Assert.Empty(await db.MediaMemberships.AsNoTracking().ToListAsync());
        Assert.Equal(before.OrderBy(x => x.Key), (await Revisions(db)).OrderBy(x => x.Key));
    }

    [Fact]
    public async Task Failed_containment_restores_its_savepoint_and_keeps_prior_transaction_work()
    {
        await using var database = await TestDatabase.CreateAsync();
        var db = database.Context;
        var parent = new MovieSeries { Name = "Parent" };
        var child = new Movie { Name = "Child" };
        db.AddRange(parent, child);
        await db.SaveChangesAsync();
        var store = new MediaHierarchyStore(db);
        await store.SaveAsync([new(child.Id, parent.Id, 1)], await Revisions(db));
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            db.Add(new Movie { Name = "Other transaction work" });
            await db.SaveChangesAsync();
            var before = await Revisions(db);
            var saves = 0;
            EventHandler<SavingChangesEventArgs> fail = (_, _) => { if (++saves == 2) throw new IOException("Injected failure"); };
            db.SavingChanges += fail;
            try { await Assert.ThrowsAsync<IOException>(() => store.SaveAsync([new(child.Id, null, 0)], before)); }
            finally { db.SavingChanges -= fail; }
            Assert.Single(await db.MediaMemberships.AsNoTracking().ToListAsync());
            Assert.Equal(before.OrderBy(x => x.Key), (await Revisions(db)).OrderBy(x => x.Key));
            await transaction.CommitAsync();
        }
        Assert.Equal(3, await db.MediaItems.CountAsync());
        Assert.Equal(parent.Id, (await db.MediaMemberships.AsNoTracking().SingleAsync()).ParentId);
    }

    [Fact]
    public async Task Invalid_type_missing_identity_and_stale_versions_leave_the_graph_unchanged()
    {
        await using var database = await TestDatabase.CreateAsync();
        var db = database.Context;
        var series = new MovieSeries { Name = "Collection" };
        var movie = new Movie { Name = "Movie" };
        db.AddRange(series, movie);
        await db.SaveChangesAsync();
        var store = new MediaHierarchyStore(db);
        var before = await Revisions(db);
        await store.SaveAsync([new(movie.Id, series.Id, 1)], before);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => store.SaveAsync([new(movie.Id, null, 0)], before));
        var current = await Revisions(db);
        await Assert.ThrowsAsync<ArgumentException>(() => store.SaveAsync([new(series.Id, movie.Id, 0)], current));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => store.SaveAsync([new(movie.Id, Guid.NewGuid(), 0)], current));
        Assert.Equal(series.Id, (await db.MediaMemberships.AsNoTracking().SingleAsync()).ParentId);
        Assert.Equal(current.OrderBy(x => x.Key), (await Revisions(db)).OrderBy(x => x.Key));
    }

    [Fact]
    public async Task Failure_after_removing_old_edges_rolls_back_graph_and_revisions()
    {
        await using var database = await TestDatabase.CreateAsync();
        var db = database.Context;
        var series = new MovieSeries { Name = "Collection" };
        var movie = new Movie { Name = "Movie" };
        db.AddRange(series, movie);
        await db.SaveChangesAsync();
        var store = new MediaHierarchyStore(db);
        await store.SaveAsync([new(movie.Id, series.Id, 3)], await Revisions(db));
        var before = await Revisions(db);
        var saves = 0;
        EventHandler<SavingChangesEventArgs> fail = (_, _) => { if (++saves == 2) throw new IOException("Injected failure"); };
        db.SavingChanges += fail;
        try { await Assert.ThrowsAsync<IOException>(() => store.SaveAsync([new(movie.Id, null, 0)], before)); }
        finally { db.SavingChanges -= fail; }
        Assert.False(db.ChangeTracker.HasChanges());
        Assert.Equal(3, (await db.MediaMemberships.AsNoTracking().SingleAsync()).SortOrder);
        Assert.Equal(before.OrderBy(x => x.Key), (await Revisions(db)).OrderBy(x => x.Key));
    }

    [Fact]
    public async Task Database_rejects_cycles_duplicate_parents_self_links_and_negative_order()
    {
        await using var database = await TestDatabase.CreateAsync();
        var db = database.Context;
        var first = new MovieSeries { Name = "First" };
        var second = new MovieSeries { Name = "Second" };
        var third = new Movie { Name = "Third" };
        var fourth = new Movie { Name = "Fourth" };
        db.AddRange(first, second, third, fourth);
        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO MediaMembership(ChildId, ParentId, SortOrder) VALUES ({second.Id}, {first.Id}, 0)");
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO MediaMembership(ChildId, ParentId, SortOrder) VALUES ({third.Id}, {second.Id}, 0)");
        foreach (var (child, parent, order) in new[] { (first.Id, third.Id, 0), (third.Id, first.Id, 0), (first.Id, first.Id, 0), (fourth.Id, second.Id, -1) })
            await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() => db.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO MediaMembership(ChildId, ParentId, SortOrder) VALUES ({child}, {parent}, {order})"));
        Assert.Equal(2, await db.MediaMemberships.CountAsync());
        await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() => db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE MediaMembership SET ParentId = {third.Id} WHERE ChildId = {second.Id}"));
        db.Remove(first);
        await db.SaveChangesAsync();
        Assert.Equal(3, await db.MediaItems.CountAsync());
        Assert.Single(await db.MediaMemberships.ToListAsync());
    }
}
