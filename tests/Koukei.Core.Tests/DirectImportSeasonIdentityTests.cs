using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.TV;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class DirectImportSeasonIdentityTests
{
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Explicit_season_validates_series_number_and_identity_and_never_creates_a_replacement(bool borrow)
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        using var directory = new TempDirectory();
        var series = new TvSeries { Name = "Same" }; var other = new TvSeries { Name = "Same" };
        var first = new TvSeason { Name = "Same", IndexNumber = 2, Membership = MediaMembership.ForParent(series) };
        var second = new TvSeason { Name = "Same", IndexNumber = 1, Membership = MediaMembership.ForParent(series) };
        var foreign = new TvSeason { Name = "Same", IndexNumber = 1, Membership = MediaMembership.ForParent(other) };
        db.AddRange(series, other, first, second, foreign); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        DirectMediaImportRequest Request(Guid? season) => new()
        {
            ExistingCollectionId = series.Id, ExistingSeasonId = season, ParentIndexNumber = 1, IndexNumber = 1,
            Probe = new() { Media = new() { Name = "Episode", Kind = MediaItemKind.TvEpisode },
                File = new() { Path = directory.GetPath("episode.mkv"), Extension = ".mkv" } }
        };
        var service = new MediaImportService(db);
        await using var outer = borrow ? await db.Database.BeginTransactionAsync() : null;
        var sentinel = new MediaLibrary { Name = "Prior work" }; db.Add(sentinel); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        Assert.Equal("season.target-invalid", (await service.CommitPreparedAsync(Request(Guid.Empty))).ErrorCode);
        Assert.Equal("season.target-conflict", (await service.CommitPreparedAsync(Request(first.Id))).ErrorCode);
        Assert.Equal("season.target-conflict", (await service.CommitPreparedAsync(Request(foreign.Id))).ErrorCode);
        Assert.Equal("season.missing", (await service.CommitPreparedAsync(Request(Guid.NewGuid()))).ErrorCode);
        Assert.Empty(await db.MediaFiles.ToArrayAsync()); Assert.Empty(await db.TvEpisodes.ToArrayAsync());
        Assert.Equal(3, await db.TvSeasons.CountAsync()); Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id));
        Assert.Same(outer, db.Database.CurrentTransaction);
        var snapshot = await service.ReadTargetSnapshotAsync(Request(second.Id));
        Assert.Equal(new[] { series.Id, second.Id }.Order(), snapshot.Media.Select(x => x.Id));
        var request = Request(second.Id);
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectSeasonEpisode BEFORE INSERT ON MediaItems WHEN NEW.Name = 'Episode' BEGIN SELECT RAISE(ABORT, 'failure'); END");
        await Assert.ThrowsAsync<DbUpdateException>(() => service.CommitPreparedAsync(request));
        Assert.Empty(await db.MediaFiles.ToArrayAsync()); Assert.Empty(await db.TvEpisodes.ToArrayAsync());
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectSeasonEpisode");
        var result = await service.CommitPreparedAsync(request); Assert.Equal(DirectMediaImportCommitStatus.Imported, result.Status);
        Assert.Equal(second.Id, (await db.TvEpisodes.SingleAsync()).Membership!.ParentId);
        Assert.Equal(3, await db.TvSeasons.CountAsync());
        if (outer is not null)
        {
            await outer.RollbackAsync(); db.ChangeTracker.Clear();
            Assert.Empty(await db.TvEpisodes.ToArrayAsync()); Assert.Empty(await db.MediaFiles.ToArrayAsync());
            Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id));
        }
    }

    [Fact]
    public async Task Database_rejects_duplicate_season_numbers_without_merging_same_name_entities()
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var series = new TvSeries { Name = "Series" };
        var first = new TvSeason { Name = "Same", IndexNumber = 1, Membership = MediaMembership.ForParent(series) };
        db.AddRange(series, first); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        db.Add(new TvSeason { Name = "Same", IndexNumber = 1, Membership = MediaMembership.Create(series.Id) });
        var error = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Contains("Duplicate season number", error.InnerException!.Message); db.ChangeTracker.Clear();
        Assert.Equal(first.Id, (await db.TvSeasons.SingleAsync()).Id);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Unique_season_is_reused_and_absent_season_is_created_without_name_identity_guessing(bool exists)
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        using var directory = new TempDirectory();
        var series = new TvSeries { Name = "Series" }; db.Add(series);
        var season = new TvSeason { Name = "Season", IndexNumber = 1, Membership = MediaMembership.ForParent(series) };
        if (exists) db.Add(season); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var result = await new MediaImportService(db).CommitPreparedAsync(new()
        {
            ExistingCollectionId = series.Id, ParentIndexNumber = 1, IndexNumber = 1,
            Probe = new() { Media = new() { Name = "Episode", Kind = MediaItemKind.TvEpisode },
                File = new() { Path = directory.GetPath("episode.mkv"), Extension = ".mkv" } }
        });
        Assert.Equal(DirectMediaImportCommitStatus.Imported, result.Status);
        var selected = await db.TvSeasons.SingleAsync();
        Assert.Equal(selected.Id, (await db.TvEpisodes.SingleAsync()).Membership!.ParentId);
        Assert.Equal(exists, selected.Id == season.Id);
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Deleted_selected_season_is_not_replaced_by_same_name_and_number(bool borrow)
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        using var directory = new TempDirectory();
        var series = new TvSeries { Name = "Series" };
        var old = new TvSeason { Name = "Same", IndexNumber = 1, Membership = MediaMembership.ForParent(series) };
        db.AddRange(series, old); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var request = new DirectMediaImportRequest { ExistingCollectionId = series.Id, ExistingSeasonId = old.Id,
            ParentIndexNumber = 1, IndexNumber = 1,
            Probe = new() { Media = new() { Name = "Episode", Kind = MediaItemKind.TvEpisode },
                File = new() { Path = directory.GetPath("episode.mkv") } } };
        var service = new MediaImportService(db);
        Assert.Contains((await service.ReadTargetSnapshotAsync(request)).Media, x => x.Id == old.Id);
        db.Remove(await db.TvSeasons.SingleAsync()); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var replacement = new TvSeason { Name = "Same", IndexNumber = 1, Membership = MediaMembership.Create(series.Id) };
        db.Add(replacement); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        await using var outer = borrow ? await db.Database.BeginTransactionAsync() : null;
        var snapshot = await service.ReadTargetSnapshotAsync(request);
        Assert.Equal(old.Id, Assert.Single(snapshot.MissingExplicitMediaIds)); Assert.DoesNotContain(snapshot.Media, x => x.Id == replacement.Id);
        var result = await service.CommitPreparedAsync(request); Assert.Equal("season.missing", result.ErrorCode);
        Assert.False(result.HasChanges); Assert.Same(outer, db.Database.CurrentTransaction);
        Assert.Equal(replacement.Id, (await db.TvSeasons.SingleAsync()).Id);
        Assert.Empty(await db.TvEpisodes.ToArrayAsync()); Assert.Empty(await db.MediaFiles.ToArrayAsync());
    }
    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)]
    public async Task Reusing_existing_episode_does_not_ignore_selected_season_or_move_existing_membership(int mode)
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        using var directory = new TempDirectory(); var path = directory.GetPath("episode.mkv");
        var series = new TvSeries { Name = "Series" };
        var first = new TvSeason { Name = "Same", IndexNumber = 1, Membership = MediaMembership.ForParent(series) };
        var second = new TvSeason { Name = "Same", IndexNumber = 2, Membership = MediaMembership.ForParent(series) };
        var episode = new TvEpisode { Name = "Episode", Membership = MediaMembership.ForParent(first) }.WithMediaFile(path);
        db.AddRange(series, first, second, episode); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var revision = await db.MediaItems.Where(x => x.Id == episode.Id).Select(x => x.Revision).SingleAsync();
        var result = await new MediaImportService(db).CommitPreparedAsync(new()
        {
            ExistingCollectionId = series.Id, ExistingSeasonId = second.Id, ParentIndexNumber = 2, IndexNumber = 1,
            DuplicateResolution = mode switch { 1 => MediaImportDuplicateResolution.UseExisting, 2 => MediaImportDuplicateResolution.AttachAsVersion, _ => MediaImportDuplicateResolution.CreateNew },
            ExistingMediaItemId = episode.Id, ExpectedItemRevision = revision,
            Probe = new() { Media = new() { Name = "Episode", Kind = MediaItemKind.TvEpisode }, File = new() { Path = path } }
        });
        Assert.Equal("season.target-conflict", result.ErrorCode); Assert.False(result.HasChanges);
        Assert.Equal(first.Id, (await db.TvEpisodes.SingleAsync()).Membership!.ParentId);
        Assert.Equal(revision, await db.MediaItems.Where(x => x.Id == episode.Id).Select(x => x.Revision).SingleAsync());
        Assert.Single(await db.MediaFiles.ToArrayAsync()); Assert.Equal(2, await db.TvSeasons.CountAsync());
    }
}
