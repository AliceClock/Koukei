using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class MetadataWriteContractTests
{
    [Fact]
    public async Task Source_and_lock_writes_require_original_versions_and_reject_pending_drafts()
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var movie = new Movie { Name = "Movie" }; db.Add(movie); await db.SaveChangesAsync();
        var store = new MetadataStore(db); var original = movie.Revision;
        await store.SetExternalIdsAsync(movie.Id, original, [new("tmdb", "42", ResourceType: "movie")]);
        await Assert.ThrowsAsync<MetadataConcurrencyException>(() => store.SetExternalIdsAsync(movie.Id, original, []));
        await Assert.ThrowsAsync<MetadataConcurrencyException>(() => store.SetFieldLocksAsync(movie.Id, original, []));
        var current = (await store.GetItemSnapshotAsync(movie.Id))!.Revision;
        await store.SetFieldLocksAsync(movie.Id, current, [MetadataField.Tags, MetadataField.Ratings]);
        await Assert.ThrowsAsync<MetadataConcurrencyException>(() => store.SetFieldLocksAsync(movie.Id, current, []));
        var saved = (await store.GetItemSnapshotAsync(movie.Id))!;
        var tracked = await db.Movies.SingleAsync(); tracked.Name = "Unsaved draft";
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SetExternalIdsAsync(movie.Id, saved.Revision, []));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SetFieldLocksAsync(movie.Id, saved.Revision, []));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ApplyItemMetadataAsync(new() { ItemId = movie.Id, ExpectedRevision = saved.Revision, Name = MetadataValue<string?>.From("Overwrite") }));
        Assert.True(db.HasPendingChanges); Assert.Equal("Unsaved draft", tracked.Name);
        db.ChangeTracker.Clear();
        Assert.Equal("Movie", await db.Movies.Select(item => item.Name).SingleAsync());
        Assert.Equal("42", Assert.Single(await db.MediaMetadataExternalIds.ToArrayAsync()).ExternalId);
        Assert.Equal(2, await db.MediaMetadataFieldLocks.CountAsync());
        Assert.Null(typeof(MediaLibraryService).GetMethod("SetTagsAsync"));
        Assert.Null(typeof(MediaLibraryService).GetMethod("SetRatingAsync"));
    }

    [Fact]
    public async Task Metadata_apply_always_requires_the_original_positive_revision()
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var movie = new Movie { Name = "Original" }; db.Add(movie); await db.SaveChangesAsync();
        var store = new MetadataStore(db); var original = movie.Revision;
        foreach (var invalid in new long[] { 0, -1 })
            await Assert.ThrowsAsync<MetadataConcurrencyException>(() => store.ApplyItemMetadataAsync(new()
            { ItemId = movie.Id, ExpectedRevision = invalid, Name = MetadataValue<string?>.From("Rejected") }));
        await store.ApplyItemMetadataAsync(new()
        { ItemId = movie.Id, ExpectedRevision = original, Name = MetadataValue<string?>.From("Saved") });
        await Assert.ThrowsAsync<MetadataConcurrencyException>(() => store.ApplyItemMetadataAsync(new()
        { ItemId = movie.Id, ExpectedRevision = original, Name = MetadataValue<string?>.From("Stale") }));
        var current = (await store.GetItemSnapshotAsync(movie.Id))!;
        Assert.Equal("Saved", current.Name); Assert.True(current.Revision > original);
        Assert.Null(typeof(MetadataItemUpdate).GetProperty("EnforceConcurrency"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Failed_source_replacement_restores_ids_versions_and_prior_outer_work(bool outer)
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var movie = new Movie { Name = "Movie" }; db.Add(movie); await db.SaveChangesAsync();
        var store = new MetadataStore(db);
        await store.SetExternalIdsAsync(movie.Id, movie.Revision, [new("tmdb", "42", ResourceType: "movie")]);
        var snapshot = (await store.GetItemSnapshotAsync(movie.Id))!;
        var original = await db.MediaMetadataExternalIds.AsNoTracking().SingleAsync();
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectIdentity BEFORE INSERT ON MediaMetadataExternalIds WHEN NEW.ExternalId = '99' BEGIN SELECT RAISE(ABORT, 'Injected failure'); END;");
        await using var transaction = outer ? await db.Database.BeginTransactionAsync() : null;
        var sentinel = new Movie { Name = "Prior work" };
        if (outer) { db.Add(sentinel); await db.SaveChangesAsync(); }
        await Assert.ThrowsAsync<DbUpdateException>(() => store.SetExternalIdsAsync(movie.Id, snapshot.Revision, [new("tmdb", "99", ResourceType: "movie")]));
        var after = await db.MediaMetadataExternalIds.AsNoTracking().SingleAsync();
        Assert.Equal(original.Id, after.Id); Assert.Equal(original.ExternalId, after.ExternalId);
        Assert.Equal(snapshot.Revision, (await store.GetItemSnapshotAsync(movie.Id))!.Revision);
        if (outer) Assert.True(await db.Movies.AnyAsync(item => item.Id == sentinel.Id));
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectIdentity;");
        await store.SetExternalIdsAsync(movie.Id, snapshot.Revision, [new("tmdb", "99", ResourceType: "movie")]);
        if (outer)
        {
            await transaction!.RollbackAsync();
            Assert.Equal(original.Id, (await db.MediaMetadataExternalIds.AsNoTracking().SingleAsync()).Id);
            Assert.False(await db.Movies.AnyAsync(item => item.Id == sentinel.Id));
        }
    }

    [Fact]
    public async Task Metadata_apply_failure_rolls_back_classifications_ratings_and_names_inside_outer_transaction()
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var movie = new Movie { Name = "Movie" }; db.Add(movie); await db.SaveChangesAsync();
        var store = new MetadataStore(db); var original = movie.Revision;
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectName BEFORE UPDATE OF Name ON MediaItems WHEN NEW.Name = 'Rejected' BEGIN SELECT RAISE(ABORT, 'Injected failure'); END;");
        await using var transaction = await db.Database.BeginTransactionAsync();
        var sentinel = new Movie { Name = "Prior work" }; db.Add(sentinel); await db.SaveChangesAsync();
        var request = new MetadataItemUpdate { ItemId = movie.Id, ExpectedRevision = original, Name = MetadataValue<string?>.From("Rejected"),
            Tags = MetadataValue<IReadOnlyList<string>>.From(["New tag"]),
            Ratings = MetadataValue<IReadOnlyList<MetadataRatingValue>>.From([new("source", 7)]) };
        await Assert.ThrowsAsync<DbUpdateException>(() => store.ApplyItemMetadataAsync(request));
        Assert.Empty(await db.Tags.ToArrayAsync()); Assert.Empty(await db.Ratings.ToArrayAsync());
        Assert.Equal(original, (await store.GetItemSnapshotAsync(movie.Id))!.Revision);
        Assert.True(await db.Movies.AnyAsync(item => item.Id == sentinel.Id));
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectName;");
        await store.ApplyItemMetadataAsync(request); Assert.Single(await db.Tags.ToArrayAsync()); Assert.Single(await db.Ratings.ToArrayAsync());
        await transaction.RollbackAsync(); Assert.Empty(await db.Tags.ToArrayAsync()); Assert.Empty(await db.Ratings.ToArrayAsync());
        Assert.Equal("Movie", await db.Movies.Select(item => item.Name).SingleAsync());
    }
}
