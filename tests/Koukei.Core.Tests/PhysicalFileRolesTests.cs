using Koukei.Core.Tests.Infrastructure;
using Koukei.Data;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Koukei.Core.Tests;

public sealed class PhysicalFileRolesTests
{
    [Fact]
    public async Task One_file_can_be_playback_and_artwork_without_relabeling_or_losing_either_owner()
    {
        using var temp = new TempDirectory();
        await using var database = await TestDatabase.CreateAsync();
        var db = database.Context;
        var path = temp.GetPath("shared.png");
        var first = new Movie { Name = "First" }.WithMediaFile(path);
        var second = new Movie { Name = "Second" };
        db.AddRange(first, second); await db.SaveChangesAsync();
        var fileId = first.PrimaryFile().Id;
        var files = new MediaFileService(db);
        var library = new MediaLibraryService(db);
        var reused = await library.RegisterThumbnailAsync(second.Id, path);
        Assert.Equal(fileId, reused!.Id);
        db.ChangeTracker.Clear();
        var inventory = (await files.GetOwnershipAsync([fileId]))[fileId];
        Assert.True(inventory.IsAssociated);
        Assert.Null(inventory.UniqueMediaItemId);
        Assert.Equal([MediaFileRole.Playable, MediaFileRole.Artwork], inventory.Roles);
        Assert.Equal(fileId, Assert.Single((await files.SearchAsync(new MediaFileQuery
            { MediaItemId = second.Id, Role = MediaFileRole.Artwork })).Items).Id);
        Assert.Empty((await files.SearchAsync(new MediaFileQuery { OnlyUnassigned = true })).Items);
        Assert.Empty((await files.SearchAsync(new MediaFileQuery { NeedsAttention = true })).Items);
        await library.RegisterThumbnailAsync(second.Id, null);
        var retained = (await files.GetOwnershipAsync([fileId]))[fileId];
        Assert.Equal(first.Id, retained.UniqueMediaItemId);
        Assert.Equal([MediaFileRole.Playable], retained.Roles);
        Assert.Equal(fileId, (await db.VersionParts.SingleAsync()).FileId);
        Assert.Single(await db.MediaFiles.ToListAsync());
    }

    [Fact]
    public async Task Unassociated_file_has_no_role_until_a_real_relationship_is_saved()
    {
        using var temp = new TempDirectory();
        await using var database = await TestDatabase.CreateAsync();
        var files = new MediaFileService(database.Context);
        var file = await files.UpsertAsync(new() { Path = temp.GetPath("name-subtitle.srt") });
        var result = (await files.GetOwnershipAsync([file.Id]))[file.Id];
        Assert.False(result.IsAssociated);
        Assert.Empty(result.Roles);
        Assert.Null(result.UniqueMediaItemId);
        Assert.Empty((await files.SearchAsync(new MediaFileQuery { Role = MediaFileRole.Subtitle })).Items);
        Assert.Equal(file.Id, Assert.Single((await files.SearchAsync(new MediaFileQuery { OnlyUnassigned = true })).Items).Id);
    }

    [Fact]
    public async Task Upgrade_removes_only_physical_role_preserving_relationships_locations_and_search_triggers()
    {
        using var temp = new TempDirectory();
        var path = temp.GetPath("upgrade.db");
        await using var db = SqliteTestDatabase.CreateContext(path);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20260929152942_VersionOwnerLookupIndex");
        var root = new StorageRoot { Path = temp.GetPath("files") };
        var movie = new Movie { Name = "Existing" };
        db.AddRange(root, movie); await db.SaveChangesAsync();
        var fileId = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO MediaFiles(Id,StorageRootId,RelativePath,NormalizedRelativePath,ContentRevision,Role,FileName,DateDiscovered,ProbeStatus,SourceType,Availability)
            VALUES({fileId},{root.Id},{"existing.mkv"},koukei_relative_key({"existing.mkv"}),9,5,{"existing.mkv"},0,0,0,0)
            """);
        // An inaccurate old physical role must not erase or reinterpret the actual version relationship.
        movie.SetDefaultFileId(fileId);
        await db.SaveChangesAsync();
        var partId = movie.Versions.Single().Parts.Single().Id;
        await migrator.MigrateAsync();
        db.ChangeTracker.Clear();
        var saved = await db.MediaFiles.SingleAsync();
        Assert.Equal(fileId, saved.Id);
        Assert.Equal(9, saved.ContentRevision);
        Assert.Equal(partId, (await db.VersionParts.SingleAsync()).Id);
        Assert.Equal([MediaFileRole.Playable], (await new MediaFileService(db).GetOwnershipAsync([fileId]))[fileId].Roles);
        saved.Path = temp.GetPath("files/renamed.mkv");
        await db.SaveChangesAsync();
        Assert.Equal([fileId], await SqliteSearchIndex.Match(db, "MediaFiles", "renamed").ToArrayAsync());
        Assert.Empty(await SqliteSearchIndex.Match(db, "MediaFiles", "existing").ToArrayAsync());
        Assert.True((await SqliteTestDatabase.VerifySchemaAsync(path)).IsValid);
        Assert.False(db.Database.HasPendingModelChanges());
    }
}
