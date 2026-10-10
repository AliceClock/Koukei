using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;
using VideoItem = Koukei.Data.Entities.Video.Video;

namespace Koukei.Core.Tests;

public sealed class DirectImportRelatedRevisionTests
{
    [Theory]
    [InlineData(0, false)] [InlineData(0, true)]
    [InlineData(1, false)] [InlineData(1, true)]
    [InlineData(2, false)] [InlineData(2, true)]
    public async Task Related_import_protects_owner_and_existing_video_and_retries_atomic_failure(int mode, bool borrow)
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        using var directory = new TempDirectory(); var path = directory.GetPath("extra.mkv");
        var owner = new Movie { Name = "Owner" }; db.Add(owner);
        var video = new VideoItem { Name = "Extra" };
        if (mode != 0) { video.WithMediaFile(path); db.Add(video); }
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var initialOwner = owner.Revision; var initialVideo = video.Revision;
        var fileCount = await db.MediaFiles.CountAsync(); var itemCount = await db.MediaItems.CountAsync();
        DirectMediaImportRequest Request(long? ownerRevision, long? videoRevision = null) => new()
        {
            RelatedOwnerItemId = owner.Id, ExpectedRelatedOwnerRevision = ownerRevision,
            ExistingMediaItemId = mode == 0 ? null : video.Id, ExpectedItemRevision = videoRevision,
            DuplicateResolution = mode == 2 ? MediaImportDuplicateResolution.UseExisting : MediaImportDuplicateResolution.CreateNew,
            RelatedVideoKind = MediaRelatedVideoKind.BehindTheScenes,
            Probe = new() { Media = new() { Kind = MediaItemKind.Video, Name = "Extra" },
                File = new() { Path = path, Extension = ".mkv" } }
        };
        var service = new MediaImportService(db);
        await using var outer = borrow ? await db.Database.BeginTransactionAsync() : null;
        var sentinel = new MediaLibrary { Name = "Prior work" }; db.Add(sentinel); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        Assert.Equal("related-video.owner-conflict", (await service.CommitPreparedAsync(Request(null, initialVideo))).ErrorCode);
        await db.MediaItems.Where(x => x.Id == owner.Id).ExecuteUpdateAsync(x => x.SetProperty(y => y.Revision, y => y.Revision + 1));
        Assert.Equal("related-video.owner-conflict", (await service.CommitPreparedAsync(Request(initialOwner, initialVideo))).ErrorCode);
        var freshOwner = await db.MediaItems.Where(x => x.Id == owner.Id).Select(x => x.Revision).SingleAsync();
        if (mode != 0)
        {
            Assert.Equal("duplicate.target-conflict", (await service.CommitPreparedAsync(Request(freshOwner))).ErrorCode);
            await db.MediaItems.Where(x => x.Id == video.Id).ExecuteUpdateAsync(x => x.SetProperty(y => y.Revision, y => y.Revision + 1));
            Assert.Equal("duplicate.target-conflict", (await service.CommitPreparedAsync(Request(freshOwner, initialVideo))).ErrorCode);
        }
        var freshVideo = mode == 0 ? (long?)null : await db.MediaItems.Where(x => x.Id == video.Id).Select(x => x.Revision).SingleAsync();
        Assert.Empty(await db.MediaRelatedVideos.ToListAsync());
        Assert.Equal(fileCount, await db.MediaFiles.CountAsync()); Assert.Equal(itemCount, await db.MediaItems.CountAsync());
        var request = Request(freshOwner, freshVideo);
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectImportedRelated BEFORE INSERT ON MediaRelatedVideos BEGIN SELECT RAISE(ABORT, 'failure'); END");
        await Assert.ThrowsAsync<DbUpdateException>(() => service.CommitPreparedAsync(request));
        Assert.Equal(fileCount, await db.MediaFiles.CountAsync()); Assert.Equal(itemCount, await db.MediaItems.CountAsync());
        Assert.Equal(freshOwner, await db.MediaItems.Where(x => x.Id == owner.Id).Select(x => x.Revision).SingleAsync());
        if (mode != 0) Assert.Equal(freshVideo, await db.MediaItems.Where(x => x.Id == video.Id).Select(x => x.Revision).SingleAsync());
        Assert.Empty(await db.MediaRelatedVideos.ToListAsync()); Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id));
        Assert.Same(outer, db.Database.CurrentTransaction); Assert.Empty(db.ChangeTracker.Entries());
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectImportedRelated");
        var result = await service.CommitPreparedAsync(request); Assert.True(result.HasChanges);
        Assert.Equal(mode == 0 ? DirectMediaImportCommitStatus.Imported : DirectMediaImportCommitStatus.Existing, result.Status);
        var relation = await db.MediaRelatedVideos.SingleAsync(); Assert.Equal(owner.Id, relation.OwnerItemId);
        Assert.Equal(result.MediaItemId, relation.VideoItemId); Assert.Equal(MediaRelatedVideoKind.BehindTheScenes, relation.Kind);
        Assert.True(await db.MediaItems.Where(x => x.Id == owner.Id).Select(x => x.Revision).SingleAsync() > freshOwner);
        if (mode != 0) Assert.True(await db.MediaItems.Where(x => x.Id == video.Id).Select(x => x.Revision).SingleAsync() > freshVideo);
        if (outer is not null)
        {
            await outer.RollbackAsync(); db.ChangeTracker.Clear();
            Assert.Equal(initialOwner, await db.MediaItems.Where(x => x.Id == owner.Id).Select(x => x.Revision).SingleAsync());
            Assert.Equal(fileCount, await db.MediaFiles.CountAsync()); Assert.Empty(await db.MediaRelatedVideos.ToListAsync());
            Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id));
        }
    }

    [Fact]
    public async Task Missing_related_owner_does_not_match_another_same_name_movie()
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        db.Add(new Movie { Name = "Owner" }); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var result = await new MediaImportService(db).CommitPreparedAsync(new()
        {
            RelatedOwnerItemId = Guid.NewGuid(), ExpectedRelatedOwnerRevision = 1,
            Probe = new() { Media = new() { Kind = MediaItemKind.Video, Name = "Extra" },
                File = new() { Path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".mkv") } }
        });
        Assert.Equal("related-video.owner-missing", result.ErrorCode); Assert.False(result.HasChanges);
        Assert.Single(await db.MediaItems.ToListAsync()); Assert.Empty(await db.MediaFiles.ToListAsync());
        Assert.Empty(await db.MediaRelatedVideos.ToListAsync());
    }
}
