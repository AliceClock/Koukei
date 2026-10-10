using System.Data.Common;
using Koukei.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.TV;
using Koukei.Data.Entities.Audio.Music;
using Koukei.Data.Entities.Video;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class OrganizationPreviewRevisionTests
{
    [Theory]
    [InlineData("target", false)] [InlineData("target", true)]
    [InlineData("ancestor", false)] [InlineData("ancestor", true)]
    [InlineData("old-parent", false)] [InlineData("old-parent", true)]
    [InlineData("old-ancestor", false)] [InlineData("old-ancestor", true)]
    public async Task Organize_rejects_reference_changes_even_when_selected_work_is_unchanged(string changed, bool borrow)
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var oldSeries = new TvSeries { Name = "Old" }; var newSeries = new TvSeries { Name = "New" };
        var oldSeason = new TvSeason { Name = "Season", IndexNumber = 1, Membership = MediaMembership.ForParent(oldSeries) };
        var newSeason = new TvSeason { Name = "Season", IndexNumber = 1, Membership = MediaMembership.ForParent(newSeries) };
        var episode = new TvEpisode { Name = "Episode", IndexNumber = 1, Membership = MediaMembership.ForParent(oldSeason) }
            .WithMediaFile(Path.GetFullPath("reference-episode.mkv"));
        db.AddRange(oldSeries, newSeries, oldSeason, newSeason, episode); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var service = new MediaOrganizationService(db);
        var input = Assert.Single((await service.GetSuggestionInputsAsync(new() { ItemIds = [episode.Id] })).Items);
        var request = new MediaOrganizationPreviewRequest { Assignments = [new() { ItemId = episode.Id,
            ExpectedRevision = input.Revision, TargetKind = MediaItemKind.TvEpisode,
            CollectionTarget = new() { ExistingId = newSeries.Id }, SeasonTarget = new() { ExistingId = newSeason.Id },
            IndexNumber = 1, ParentIndexNumber = 1 }] };
        var preview = await service.PreviewAsync(request); Assert.Equal(1, preview.ValidCount);
        Assert.Null(db.Database.CurrentTransaction);
        var id = changed switch { "target" => newSeason.Id, "ancestor" => newSeries.Id,
            "old-parent" => oldSeason.Id, _ => oldSeries.Id };
        await db.MediaItems.Where(x => x.Id == id).ExecuteUpdateAsync(x => x.SetProperty(y => y.Revision, y => y.Revision + 1));
        Assert.Equal(input.Revision, (await service.GetItemAsync(episode.Id))!.Revision);
        await using var outer = borrow ? await db.Database.BeginTransactionAsync() : null;
        var sentinel = new MediaLibrary { Name = "Earlier" }; db.Add(sentinel); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CommitAsync(new() { PreviewRequest = request, PreviewToken = preview.PreviewToken }));
        Assert.Same(outer, db.Database.CurrentTransaction); Assert.Empty(db.ChangeTracker.Entries());
        Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id));
        Assert.Equal(oldSeason.Id, await db.MediaMemberships.Where(x => x.ChildId == episode.Id).Select(x => x.ParentId).SingleAsync());
        Assert.Empty(await db.MediaOrganizationOperations.ToListAsync());
        var fresh = await service.PreviewAsync(request); Assert.NotEqual(preview.PreviewToken, fresh.PreviewToken);
        Assert.Equal(1, (await service.CommitAsync(new() { PreviewRequest = request, PreviewToken = fresh.PreviewToken })).CommittedCount);
        if (outer is not null)
        {
            await outer.RollbackAsync(); db.ChangeTracker.Clear();
            Assert.Equal(oldSeason.Id, await db.MediaMemberships.Where(x => x.ChildId == episode.Id).Select(x => x.ParentId).SingleAsync());
            Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id));
            Assert.Empty(await db.MediaOrganizationOperations.ToListAsync());
        }
    }

    [Theory]
    [InlineData(false, false)] [InlineData(false, true)]
    [InlineData(true, false)] [InlineData(true, true)]
    public async Task Import_protects_existing_targets_and_new_season_parent(bool draftSeason, bool borrow)
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var series = new TvSeries { Name = "Series" };
        var season = new TvSeason { Name = "Season", IndexNumber = 1, Membership = MediaMembership.ForParent(series) };
        db.AddRange(series, season); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        using var directory = new TempDirectory();
        var video = new Koukei.Data.Entities.Video.Video { Name = "Episode" }.WithMediaFile(directory.GetPath("episode.mkv"));
        var request = new MediaOrganizationImportPreviewRequest
        {
            Items = [video.ToProbeRequest()], Organization = new()
            {
                Assignments = [new() { ItemId = video.Id, TargetKind = MediaItemKind.TvEpisode,
                    CollectionTarget = new() { ExistingId = series.Id },
                    SeasonTarget = draftSeason ? new() { DraftKey = "new-season" } : new() { ExistingId = season.Id },
                    IndexNumber = 1, ParentIndexNumber = draftSeason ? 2 : 1 }],
                DraftTargets = draftSeason ? [new() { DraftKey = "new-season", Kind = MediaItemKind.TvSeason,
                    Name = "Season 2", IndexNumber = 2, Parent = new() { ExistingId = series.Id } }] : []
            }
        };
        var service = new MediaOrganizationService(db); var preview = await service.PreviewImportAsync(request);
        Assert.Equal(1, preview.ValidCount); Assert.Null(db.Database.CurrentTransaction);
        await db.MediaItems.Where(x => x.Id == series.Id).ExecuteUpdateAsync(x => x.SetProperty(y => y.Revision, y => y.Revision + 1));
        await using var outer = borrow ? await db.Database.BeginTransactionAsync() : null;
        var sentinel = new MediaLibrary { Name = "Earlier" }; db.Add(sentinel); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CommitImportAsync(new() { PreviewRequest = request, PreviewToken = preview.PreviewToken }));
        Assert.Same(outer, db.Database.CurrentTransaction); Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id));
        Assert.False(await db.MediaItems.AnyAsync(x => x.Id == video.Id)); Assert.Empty(await db.MediaFiles.ToListAsync());
        Assert.Equal(1, await db.TvSeasons.CountAsync()); Assert.Empty(await db.MediaOrganizationOperations.ToListAsync());
        var fresh = await service.PreviewImportAsync(request); Assert.NotEqual(preview.PreviewToken, fresh.PreviewToken);
        Assert.Equal(1, (await service.CommitImportAsync(new() { PreviewRequest = request, PreviewToken = fresh.PreviewToken })).CommittedCount);
        if (outer is not null)
        {
            await outer.RollbackAsync(); db.ChangeTracker.Clear();
            Assert.False(await db.MediaItems.AnyAsync(x => x.Id == video.Id)); Assert.Empty(await db.MediaFiles.ToListAsync());
            Assert.Equal(1, await db.TvSeasons.CountAsync()); Assert.Empty(await db.MediaOrganizationOperations.ToListAsync());
        }
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)]
    public async Task Preview_queries_share_one_read_transaction_and_failures_release_only_owned_transactions(int mode)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        var observer = new PreviewObserver();
        await using var db = new KoukeiDbContext(new DbContextOptionsBuilder<KoukeiDbContext>()
            .UseSqlite(connection).EnableServiceProviderCaching(false).AddInterceptors(observer).Options);
        await db.Database.MigrateAsync();
        var movie = new Koukei.Data.Entities.Video.Movie.Movie { Name = "Movie" };
        db.Add(movie); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var service = new MediaOrganizationService(db);
        var input = Assert.Single((await service.GetSuggestionInputsAsync(new() { ItemIds = [movie.Id] })).Items);
        var request = new MediaOrganizationPreviewRequest { Assignments = [new() { ItemId = movie.Id,
            ExpectedRevision = input.Revision, TargetKind = MediaItemKind.Movie,
            Resolution = MediaOrganizationResolutionKind.KeepIndependent }] };
        using var directory = new TempDirectory();
        var video = new Koukei.Data.Entities.Video.Video { Name = "Imported" }.WithMediaFile(directory.GetPath("preview.mkv"));
        var importRequest = new MediaOrganizationImportPreviewRequest { Items = [video.ToProbeRequest()],
            Organization = new() { Assignments = [new() { ItemId = video.Id, TargetKind = MediaItemKind.VideoRecording }] } };
        Guid? operation = mode == 2 ? (await service.AutoResolveAsync(new() { ItemIds = [movie.Id] })).OperationId : null;
        async Task Read()
        {
            if (mode == 2) Assert.Single((await service.PreviewUndoAsync(operation!.Value)).RevertibleItemIds);
            else Assert.Equal(1, (mode == 1 ? await service.PreviewImportAsync(importRequest) : await service.PreviewAsync(request)).ValidCount);
        }
        observer.Reset(); await Read();
        Assert.True(observer.Transactions.Count > 1); Assert.Single(observer.Transactions.Distinct());
        Assert.Null(db.Database.CurrentTransaction);
        var draft = new MediaLibrary { Name = "Unsaved" }; db.Add(draft);
        observer.Reset(failAt: 2);
        await Assert.ThrowsAsync<PreviewReadFailure>(Read);
        Assert.Null(db.Database.CurrentTransaction); Assert.Equal(EntityState.Added, db.Entry(draft).State);
        db.Entry(draft).State = EntityState.Detached;
        observer.Active = false;
        await using (var outer = await db.Database.BeginTransactionAsync())
        {
            db.Add(draft); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
            observer.Reset(); await Read();
            Assert.Same(outer, db.Database.CurrentTransaction);
            Assert.All(observer.Transactions, transaction => Assert.Same(outer.GetDbTransaction(), transaction));
            observer.Reset(failAt: 2); await Assert.ThrowsAsync<PreviewReadFailure>(Read);
            Assert.Same(outer, db.Database.CurrentTransaction);
            observer.Active = false; await outer.RollbackAsync();
        }
        Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == draft.Id));
        observer.Reset(); await Read(); Assert.Null(db.Database.CurrentTransaction);
    }

    private sealed class PreviewReadFailure : Exception;
    private sealed class PreviewObserver : DbCommandInterceptor
    {
        public bool Active;
        private int? failAt;
        public List<DbTransaction> Transactions { get; } = [];
        public void Reset(int? failAt = null) { Active = true; this.failAt = failAt; Transactions.Clear(); }
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (Active)
            {
                Transactions.Add(Assert.IsAssignableFrom<DbTransaction>(command.Transaction));
                if (Transactions.Count == failAt) throw new PreviewReadFailure();
            }
            return ValueTask.FromResult(result);
        }
    }

    [Fact]
    public async Task Horizontal_endpoint_revision_invalidates_old_preview()
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var album = new MusicAlbum { Name = "Album" };
        var music = new Music { Name = "Song", Membership = MediaMembership.ForParent(album) }.WithMediaFile(Path.GetFullPath("song.flac"));
        var video = new MusicVideo { Name = "Video" }.WithMediaFile(Path.GetFullPath("song.mp4"));
        db.AddRange(album, music, video); await db.SaveChangesAsync();
        db.MediaRelations.Add(new() { SourceId = video.Id, TargetId = music.Id, Kind = MediaRelationKind.MusicVideo });
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var service = new MediaOrganizationService(db);
        var input = Assert.Single((await service.GetSuggestionInputsAsync(new() { ItemIds = [video.Id] })).Items);
        var request = new MediaOrganizationPreviewRequest { Assignments = [new() { ItemId = video.Id,
            ExpectedRevision = input.Revision, TargetKind = MediaItemKind.VideoRecording }] };
        var preview = await service.PreviewAsync(request); Assert.Equal(1, preview.ValidCount);
        await db.MediaItems.Where(x => x.Id == music.Id).ExecuteUpdateAsync(x => x.SetProperty(y => y.Revision, y => y.Revision + 1));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CommitAsync(new() { PreviewRequest = request, PreviewToken = preview.PreviewToken }));
        Assert.Single(await db.MediaRelations.ToListAsync()); Assert.Empty(await db.MediaOrganizationOperations.ToListAsync());
        var fresh = await service.PreviewAsync(request);
        Assert.Equal(1, (await service.CommitAsync(new() { PreviewRequest = request, PreviewToken = fresh.PreviewToken })).CommittedCount);
        Assert.Empty(await db.MediaRelations.ToListAsync());
    }
}
