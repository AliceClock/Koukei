using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Audio.Music;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Entities.Video.TV;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class DirectImportConfirmedSnapshotTests
{
    [Theory]
    [InlineData("album", false)] [InlineData("album", true)]
    [InlineData("collection", false)] [InlineData("collection", true)]
    [InlineData("series", false)] [InlineData("series", true)]
    [InlineData("season", false)] [InlineData("season", true)]
    [InlineData("source", false)] [InlineData("source", true)]
    [InlineData("draft", false)] [InlineData("draft", true)]
    public async Task Original_snapshot_rejects_changed_targets_and_fresh_snapshot_retries_atomic_save(string changed, bool borrow)
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        using var directory = new TempDirectory(); var path = directory.GetPath("import.media");
        MediaItem target; DirectMediaImportRequest request; Guid changedId;
        if (changed is "album" or "source" or "draft")
        {
            var album = new MusicAlbum { Name = "New album" }; target = album; changedId = album.Id;
            if (changed != "draft") db.Add(album);
            if (changed == "source")
            {
                var old = new MusicAlbum { Name = "Old album" };
                var source = new Music { Name = "Existing", Membership = MediaMembership.ForParent(old) }.WithMediaFile(path);
                db.AddRange(old, source); changedId = old.Id;
            }
            request = new() { ExistingAlbumId = changed == "draft" ? null : album.Id,
                NewAlbumDraftId = changed == "draft" ? album.Id : null, NewAlbumName = "New album",
                Probe = new() { Media = new() { Name = "Imported", Kind = MediaItemKind.Music }, File = new() { Path = path } } };
        }
        else if (changed == "collection")
        {
            var collection = new MovieSeries { Name = "Collection" }; db.Add(collection); target = collection; changedId = collection.Id;
            request = new() { ExistingCollectionId = collection.Id,
                Probe = new() { Media = new() { Name = "Imported", Kind = MediaItemKind.Movie }, File = new() { Path = path } } };
        }
        else
        {
            var series = new TvSeries { Name = "Series" };
            var season = new TvSeason { Name = "Season", IndexNumber = 1, Membership = MediaMembership.ForParent(series) };
            db.AddRange(series, season); target = season; changedId = changed == "series" ? series.Id : season.Id;
            request = new() { ExistingCollectionId = series.Id, ExistingSeasonId = season.Id, ParentIndexNumber = 1, IndexNumber = 1,
                Probe = new() { Media = new() { Name = "Imported", Kind = MediaItemKind.TvEpisode }, File = new() { Path = path } } };
        }
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var service = new MediaImportService(db);
        var confirmed = request with { ExpectedTargets = await service.ReadTargetSnapshotAsync(request) };
        if (changed == "draft") { db.Add(target); await db.SaveChangesAsync(); db.ChangeTracker.Clear(); }
        else await db.MediaItems.Where(x => x.Id == changedId).ExecuteUpdateAsync(x => x.SetProperty(y => y.Revision, y => y.Revision + 1));
        var itemCount = await db.MediaItems.CountAsync(); var fileCount = await db.MediaFiles.CountAsync();
        await using var outer = borrow ? await db.Database.BeginTransactionAsync() : null;
        var sentinel = new MediaLibrary { Name = "Prior work" }; db.Add(sentinel); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var refused = await service.CommitDirectAsync(confirmed);
        Assert.Equal("import.targets-conflict", refused.ErrorCode); Assert.False(refused.HasChanges);
        Assert.Same(outer, db.Database.CurrentTransaction); Assert.Empty(db.ChangeTracker.Entries());
        Assert.Equal(itemCount, await db.MediaItems.CountAsync()); Assert.Equal(fileCount, await db.MediaFiles.CountAsync());
        Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id));
        var fresh = request with { ExpectedTargets = await service.ReadTargetSnapshotAsync(request) };
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectConfirmedInsert BEFORE INSERT ON MediaMembership BEGIN SELECT RAISE(ABORT, 'failure'); END");
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectConfirmedUpdate BEFORE UPDATE ON MediaMembership BEGIN SELECT RAISE(ABORT, 'failure'); END");
        await Assert.ThrowsAsync<DbUpdateException>(() => service.CommitDirectAsync(fresh));
        Assert.Equal(itemCount, await db.MediaItems.CountAsync()); Assert.Equal(fileCount, await db.MediaFiles.CountAsync());
        Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id));
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectConfirmedInsert");
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectConfirmedUpdate");
        var saved = await service.CommitDirectAsync(fresh); Assert.True(saved.HasChanges);
        Assert.Equal(changed == "source" ? DirectMediaImportCommitStatus.Existing : DirectMediaImportCommitStatus.Imported, saved.Status);
        Assert.Equal(target.Id, (await db.MediaMemberships.SingleAsync(x => x.ChildId == saved.MediaItemId)).ParentId);
        if (outer is not null)
        {
            await outer.RollbackAsync(); db.ChangeTracker.Clear();
            Assert.Equal(itemCount, await db.MediaItems.CountAsync()); Assert.Equal(fileCount, await db.MediaFiles.CountAsync());
            Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id));
        }
    }

    [Fact]
    public async Task Missing_forged_and_incomplete_snapshots_are_rejected_and_skip_does_not_write()
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var collection = new MovieSeries { Name = "Collection" }; db.Add(collection); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var service = new MediaImportService(db);
        var request = new DirectMediaImportRequest { ExistingCollectionId = collection.Id,
            Probe = new() { Media = new() { Name = "Imported", Kind = MediaItemKind.Movie },
                File = new() { Path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".mkv") } } };
        Assert.Equal("import.targets-required", (await service.CommitDirectAsync(request)).ErrorCode); Assert.Null(request.ExpectedTargets);
        var snapshot = await service.ReadTargetSnapshotAsync(request);
        Assert.Equal("import.targets-conflict", (await service.CommitDirectAsync(request with { ExpectedTargets = new() })).ErrorCode);
        Assert.Equal("import.targets-conflict", (await service.CommitDirectAsync(request with
            { ExpectedTargets = new() { Media = [snapshot.Media.Single() with { Revision = snapshot.Media.Single().Revision + 1 }] } })).ErrorCode);
        Assert.Equal(DirectMediaImportCommitStatus.Skipped,
            (await service.CommitDirectAsync(request with { DuplicateResolution = MediaImportDuplicateResolution.Skip })).Status);
        Assert.Single(await db.MediaItems.ToArrayAsync()); Assert.Empty(await db.MediaFiles.ToArrayAsync());
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task New_matching_season_or_deleted_target_changes_the_confirmed_identity_set(bool deleted)
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        using var directory = new TempDirectory();
        var series = new TvSeries { Name = "Series" }; db.Add(series); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var service = new MediaImportService(db);
        var request = new DirectMediaImportRequest { ExistingCollectionId = series.Id, ParentIndexNumber = 1, IndexNumber = 1,
            Probe = new() { Media = new() { Name = "Imported", Kind = MediaItemKind.TvEpisode }, File = new() { Path = directory.GetPath("episode.mkv") } } };
        var confirmed = request with { ExpectedTargets = await service.ReadTargetSnapshotAsync(request) };
        if (deleted) { db.Remove(await db.TvSeries.SingleAsync()); await db.SaveChangesAsync(); db.ChangeTracker.Clear(); }
        else { db.Add(new TvSeason { Name = "Season", IndexNumber = 1, Membership = MediaMembership.Create(series.Id) }); await db.SaveChangesAsync(); db.ChangeTracker.Clear(); }
        Assert.Equal("import.targets-conflict", (await service.CommitDirectAsync(confirmed)).ErrorCode);
        Assert.Empty(await db.MediaFiles.ToArrayAsync()); Assert.Empty(await db.TvEpisodes.ToArrayAsync());
    }
}
