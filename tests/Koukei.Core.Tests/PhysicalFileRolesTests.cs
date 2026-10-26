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
    public async Task Old_physical_role_schema_is_rejected_without_changing_its_contents()
    {
        await LegacyLibraryCompatibility.AssertRejectedAsync("20260929152942_VersionOwnerLookupIndex", "roles");
    }
}
