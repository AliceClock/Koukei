using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Entities.Video.TV;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Koukei.Core.Tests;

public sealed class QualifiedMediaSourceIdentityTests
{
    [Fact]
    public async Task Resource_qualification_round_trips_and_never_merges_local_media()
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var first = new Movie { Name = "Same" }; var second = new Movie { Name = "Same" }; var tv = new TvSeries { Name = "Same" };
        db.AddRange(first, second, tv); await db.SaveChangesAsync(); var store = new MetadataStore(db);
        await store.SetExternalIdsAsync(first.Id, (await store.GetItemSnapshotAsync(first.Id))!.Revision, [new("TMDB", "42", ResourceType: "Movie")]);
        await store.SetExternalIdsAsync(second.Id, (await store.GetItemSnapshotAsync(second.Id))!.Revision, [new("tmdb", "42", ResourceType: "movie")]);
        await store.SetExternalIdsAsync(tv.Id, (await store.GetItemSnapshotAsync(tv.Id))!.Revision, [new("tmdb", "42", ResourceType: "tv")]);
        Assert.Equal(3, await db.MediaItems.CountAsync());
        Assert.Equal(2, await db.MediaMetadataExternalIds.CountAsync(i => i.ProviderKey == "tmdb" && i.ResourceType == "movie" && i.ExternalId == "42"));
        Assert.Equal("tv", Assert.Single((await store.GetItemSnapshotAsync(tv.Id))!.ExternalIds).ResourceType);
        var snapshot = (await store.GetItemSnapshotAsync(first.Id))!;
        Assert.Equal("movie", Assert.Single(snapshot.ExternalIds).ResourceType);
        await store.ApplyItemMetadataAsync(new MetadataItemUpdate { ItemId = first.Id, ExpectedRevision = snapshot.Revision,
            ExternalIdsToUpsert = [new("tmdb", "42")] });
        Assert.Equal("movie", Assert.Single((await store.GetItemSnapshotAsync(first.Id))!.ExternalIds).ResourceType);
        await store.SetExternalIdsAsync(first.Id, (await store.GetItemSnapshotAsync(first.Id))!.Revision, [new("tmdb", "42")]);
        Assert.Equal("movie", Assert.Single((await store.GetItemSnapshotAsync(first.Id))!.ExternalIds).ResourceType);
        var current = (await store.GetItemSnapshotAsync(first.Id))!;
        await store.ApplyItemMetadataAsync(new MetadataItemUpdate { ItemId = first.Id, ExpectedRevision = current.Revision,
            ExternalIdsToUpsert = [new("tmdb", "99")] });
        Assert.Null(Assert.Single((await store.GetItemSnapshotAsync(first.Id))!.ExternalIds).ResourceType);
        await Assert.ThrowsAsync<ArgumentException>(async () => await store.SetExternalIdsAsync(first.Id, (await store.GetItemSnapshotAsync(first.Id))!.Revision, [new("tmdb", "42", ResourceType: "movie"), new("tmdb", "42", ResourceType: "tv")]));
        Assert.Equal("99", Assert.Single((await store.GetItemSnapshotAsync(first.Id))!.ExternalIds).ExternalId);
        await Assert.ThrowsAnyAsync<Exception>(() => db.Database.ExecuteSqlRawAsync("UPDATE MediaMetadataExternalIds SET ResourceType = ''"));
        await Assert.ThrowsAnyAsync<Exception>(() => db.Database.ExecuteSqlRawAsync("UPDATE MediaMetadataExternalIds SET ResourceType = ' Movie '"));
    }

    [Fact]
    public async Task Incremental_migration_keeps_unqualified_ids_and_local_media_identity()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("source-upgrade.db");
        await using var db = SqliteTestDatabase.CreateContext(path); var migrations = db.GetService<IMigrator>();
        await migrations.MigrateAsync("20260930190000_AggregateStorageInvariants");
        var movie = new Movie { Name = "Original" }; db.Add(movie); await db.SaveChangesAsync();
        var externalId = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO MediaMetadataExternalIds (Id, ItemId, ProviderKey, ExternalId, IsPrimary, DateVerified) VALUES ({externalId}, {movie.Id}, 'tmdb', '7', 1, 0)");
        var revision = movie.Revision;
        await migrations.MigrateAsync(); db.ChangeTracker.Clear();
        var saved = await db.MediaMetadataExternalIds.SingleAsync();
        Assert.Equal(externalId, saved.Id); Assert.Equal(movie.Id, saved.ItemId); Assert.Equal("7", saved.ExternalId); Assert.Null(saved.ResourceType);
        Assert.Equal(revision, await db.MediaItems.IgnoreAutoIncludes().Select(m => m.Revision).SingleAsync());
        Assert.True((await SqliteTestDatabase.VerifySchemaAsync(path)).IsValid); Assert.False(db.Database.HasPendingModelChanges());
    }
}
