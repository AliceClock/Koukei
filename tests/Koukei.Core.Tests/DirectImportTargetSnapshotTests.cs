using System.Data.Common;
using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Audio.Music;
using Koukei.Data.Entities.Video.TV;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;

namespace Koukei.Core.Tests;

public sealed class DirectImportTargetSnapshotTests
{
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Snapshot_collects_existing_file_owner_old_and_new_ancestors_matching_season_and_explicit_missing_ids(bool borrow)
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        using var directory = new TempDirectory(); var path = directory.GetPath("episode.mkv");
        var oldSeries = new TvSeries { Name = "Same" }; var newSeries = new TvSeries { Name = "Same" };
        var oldSeason = new TvSeason { Name = "Season", IndexNumber = 1, Membership = MediaMembership.ForParent(oldSeries) };
        var newSeason = new TvSeason { Name = "Season", IndexNumber = 1, Membership = MediaMembership.ForParent(newSeries) };
        var episode = new TvEpisode { Name = "Episode", Membership = MediaMembership.ForParent(oldSeason) }.WithMediaFile(path);
        var library = new MediaLibrary { Name = "Library" }; var playlist = new Playlist { Name = "List" };
        db.AddRange(oldSeries, newSeries, oldSeason, newSeason, episode, library, playlist);
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var missing = Guid.NewGuid();
        var request = new DirectMediaImportRequest
        {
            LibraryId = library.Id, PlaylistId = playlist.Id, ExistingCollectionId = newSeries.Id,
            RelatedOwnerItemId = missing, ParentIndexNumber = 1,
            Probe = new() { Media = new() { Kind = MediaItemKind.TvEpisode, Name = "Episode" }, File = new() { Path = path } }
        };
        await using var outer = borrow ? await db.Database.BeginTransactionAsync() : null;
        var service = new MediaImportService(db); var snapshot = await service.ReadTargetSnapshotAsync(request);
        Assert.Same(outer, db.Database.CurrentTransaction); Assert.False(db.HasPendingChanges);
        Assert.Equal(new[] { oldSeries.Id, newSeries.Id, oldSeason.Id, newSeason.Id, episode.Id }.Order(), snapshot.Media.Select(x => x.Id));
        Assert.Equal(missing, Assert.Single(snapshot.MissingExplicitMediaIds));
        Assert.Equal(library.Revision, snapshot.LibraryRevision); Assert.Equal(playlist.Revision, snapshot.PlaylistRevision);
        Assert.Equal(oldSeason.Id, snapshot.Media.Single(x => x.Id == episode.Id).ParentId);
        Assert.Equal(newSeries.Id, snapshot.Media.Single(x => x.Id == newSeason.Id).ParentId);
        foreach (var target in snapshot.Media)
            Assert.Equal(target.Revision, await db.MediaItems.Where(x => x.Id == target.Id).Select(x => x.Revision).SingleAsync());
        var before = snapshot.Media.Single(x => x.Id == newSeries.Id).Revision;
        await db.MediaItems.Where(x => x.Id == newSeries.Id).ExecuteUpdateAsync(x => x.SetProperty(y => y.Revision, y => y.Revision + 1));
        var fresh = await service.ReadTargetSnapshotAsync(request);
        Assert.Equal(before, snapshot.Media.Single(x => x.Id == newSeries.Id).Revision);
        Assert.Equal(before + 1, fresh.Media.Single(x => x.Id == newSeries.Id).Revision);
        Assert.Empty(await db.MediaOrganizationOperations.ToArrayAsync());
    }

    [Fact]
    public async Task Snapshot_includes_reused_draft_identity_but_never_matches_unknown_draft_by_name()
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var album = new MusicAlbum { Name = "Same" }; db.Add(album); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        DirectMediaImportRequest Request(Guid draft) => new()
        {
            NewAlbumDraftId = draft, NewAlbumName = "Same",
            Probe = new() { Media = new() { Kind = MediaItemKind.Music, Name = "Song" },
                File = new() { Path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".flac") } }
        };
        var service = new MediaImportService(db);
        var same = await service.ReadTargetSnapshotAsync(Request(album.Id));
        Assert.Equal(album.Id, Assert.Single(same.Media).Id); Assert.Empty(same.MissingExplicitMediaIds);
        var independent = await service.ReadTargetSnapshotAsync(Request(Guid.NewGuid()));
        Assert.Empty(independent.Media); Assert.Empty(independent.MissingExplicitMediaIds);
        Assert.Single(await db.MediaItems.ToArrayAsync()); Assert.Empty(await db.MediaFiles.ToArrayAsync());
    }

    [Fact]
    public async Task Snapshot_queries_share_transaction_and_read_failure_preserves_outer_transaction_and_unsaved_draft()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        var observer = new Observer();
        await using var db = new KoukeiDbContext(new DbContextOptionsBuilder<KoukeiDbContext>().UseSqlite(connection)
            .EnableServiceProviderCaching(false).AddInterceptors(observer).Options);
        await db.Database.MigrateAsync();
        var library = new MediaLibrary { Name = "Library" }; db.Add(library); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var request = new DirectMediaImportRequest { LibraryId = library.Id,
            Probe = new() { Media = new() { Kind = MediaItemKind.Movie }, File = new() { Path = Path.GetFullPath("snapshot.mkv") } } };
        var service = new MediaImportService(db);
        observer.Reset(); await service.ReadTargetSnapshotAsync(request);
        Assert.True(observer.Transactions.Count > 1); Assert.Single(observer.Transactions.Distinct()); Assert.Null(db.Database.CurrentTransaction);
        var draft = new MediaLibrary { Name = "Unsaved" }; db.Add(draft);
        observer.Reset(2); await Assert.ThrowsAsync<ReadFailure>(() => service.ReadTargetSnapshotAsync(request));
        Assert.Null(db.Database.CurrentTransaction); Assert.Equal(EntityState.Added, db.Entry(draft).State);
        db.Entry(draft).State = EntityState.Detached; observer.Active = false;
        await using var outer = await db.Database.BeginTransactionAsync();
        db.Add(draft); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        observer.Reset(); await service.ReadTargetSnapshotAsync(request);
        Assert.All(observer.Transactions, x => Assert.Same(outer.GetDbTransaction(), x)); Assert.Same(outer, db.Database.CurrentTransaction);
        observer.Reset(2); await Assert.ThrowsAsync<ReadFailure>(() => service.ReadTargetSnapshotAsync(request));
        Assert.Same(outer, db.Database.CurrentTransaction); observer.Active = false;
        Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == draft.Id)); await outer.RollbackAsync();
    }

    private sealed class ReadFailure : Exception;
    private sealed class Observer : DbCommandInterceptor
    {
        public bool Active; private int? failAt;
        public List<DbTransaction> Transactions { get; } = [];
        public void Reset(int? failure = null) { Active = true; failAt = failure; Transactions.Clear(); }
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData data, InterceptionResult<DbDataReader> result, CancellationToken token = default)
        {
            if (Active) { Transactions.Add(Assert.IsAssignableFrom<DbTransaction>(command.Transaction));
                if (Transactions.Count == failAt) throw new ReadFailure(); }
            return ValueTask.FromResult(result);
        }
    }
}
