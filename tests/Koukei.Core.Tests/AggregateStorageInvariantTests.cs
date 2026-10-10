using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Koukei.Data;

namespace Koukei.Core.Tests;

public sealed class AggregateStorageInvariantTests
{
    [Fact]
    public async Task Raw_sql_cannot_write_negative_revisions_or_playlist_orders()
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var movie = new Movie { Name = "Film" }; var library = new MediaLibrary { Name = "Library" }; var playlist = new Playlist { Name = "List" };
        var person = new Person { Name = "Person" }; var profile = new CreditMetadataProfile { PersonId = person.Id };
        db.AddRange(movie, library, playlist, person, profile); await db.SaveChangesAsync();
        db.Add(new PlaylistItem { PlaylistId = playlist.Id, ItemId = movie.Id }); await db.SaveChangesAsync();
        foreach (var table in new[] { "MediaItems", "MediaLibraries", "Playlists", "CreditMetadataProfiles" })
            await Assert.ThrowsAnyAsync<Exception>(() => db.Database.ExecuteSqlRawAsync($"UPDATE {table} SET Revision = -1"));
        await Assert.ThrowsAnyAsync<Exception>(() => db.Database.ExecuteSqlRawAsync("UPDATE PlaylistItems SET SortOrder = -1"));
        var second = new Movie { Name = "Second" }; db.Add(second); await db.SaveChangesAsync();
        var service = new PlaylistService(db);
        await service.AddItemsAsync(playlist.Id, [second.Id], playlist.Revision);
        var revision = await db.Playlists.AsNoTracking().Where(p => p.Id == playlist.Id).Select(p => p.Revision).SingleAsync();
        var entry = await db.PlaylistItems.SingleAsync(p => p.ItemId == second.Id);
        Assert.True(await service.MoveItemAsync(entry.Id, 0, revision));
        Assert.Equal(new[] { 0, 1 }, await db.PlaylistItems.OrderBy(p => p.SortOrder).Select(p => p.SortOrder).ToArrayAsync());
    }

    [Theory]
    [InlineData("revision")]
    [InlineData("order")]
    public async Task Invalid_existing_values_abort_migration_without_rewriting_records(string fault)
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("upgrade.db");
        await using var db = SqliteTestDatabase.CreateContext(path);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20260930161000_PersonIdentitySearchIndex");
        var movie = new Movie { Name = "Keep" }; var playlist = new Playlist { Name = "List" };
        db.AddRange(movie, playlist); await db.SaveChangesAsync();
        db.Add(new PlaylistItem { PlaylistId = playlist.Id, ItemId = movie.Id }); await db.SaveChangesAsync();
        var before = (await db.Database.GetAppliedMigrationsAsync()).ToArray();
        var corrupt = fault == "revision" ? "UPDATE MediaItems SET Revision = -1" : "UPDATE PlaylistItems SET SortOrder = -1";
        await db.Database.ExecuteSqlRawAsync(corrupt);
        await Assert.ThrowsAnyAsync<Exception>(() => migrator.MigrateAsync());
        Assert.Equal(before, await db.Database.GetAppliedMigrationsAsync());
        Assert.Equal("Keep", await db.MediaItems.IgnoreAutoIncludes().AsNoTracking().Select(m => m.Name).SingleAsync());
        var invalid = fault == "revision" ? await db.MediaItems.IgnoreAutoIncludes().AsNoTracking().Select(m => m.Revision).SingleAsync()
            : await db.PlaylistItems.AsNoTracking().Select(m => (long)m.SortOrder).SingleAsync();
        Assert.Equal(-1, invalid);
        await db.Database.ExecuteSqlRawAsync(fault == "revision" ? "UPDATE MediaItems SET Revision = 1" : "UPDATE PlaylistItems SET SortOrder = 0");
        await migrator.MigrateAsync();
        Assert.True((await SqliteTestDatabase.VerifySchemaAsync(path)).IsValid);
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER AggregateInvariant_Playlists_Revision_1");
        Assert.Contains("Aggregate invariants", (await SqliteTestDatabase.VerifySchemaAsync(path)).InvalidDefinitions);
    }

    [Fact]
    public async Task Related_video_changes_touch_current_former_and_video_aggregates()
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var first = new Movie { Name = "First" }; var second = new Movie { Name = "Second" }; var video = new VideoRecording { Name = "Extra" };
        db.AddRange(first, second, video); await db.SaveChangesAsync();
        var service = new MediaRelatedVideoService(db);
        async Task<Dictionary<Guid, long>> Revisions() => await db.MediaItems.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Revision);
        await service.SetOwnerAsync(video.Id, first.Id, MediaRelatedVideoKind.Trailer, await Revisions());
        var revisions = await Revisions();
        Assert.Equal(2, revisions[first.Id]); Assert.Equal(2, revisions[video.Id]); Assert.Equal(1, revisions[second.Id]);
        await service.SetOwnerAsync(video.Id, second.Id, MediaRelatedVideoKind.Other, revisions, allowReassign: true);
        revisions = await Revisions();
        Assert.Equal(3, revisions[first.Id]); Assert.Equal(3, revisions[video.Id]); Assert.Equal(2, revisions[second.Id]);
        Assert.True(await service.RemoveAsync(video.Id, revisions));
        revisions = await Revisions(); Assert.Equal(3, revisions[second.Id]); Assert.Equal(4, revisions[video.Id]);
    }
}
