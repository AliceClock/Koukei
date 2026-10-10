using System.Data.Common;
using Koukei.Core.Tests.Infrastructure;
using Koukei.Data;
using Koukei.Data.Entities.Audio.Music;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using AudioItem = Koukei.Data.Entities.Audio.Audio;

namespace Koukei.Core.Tests;

public sealed class OrganizationAlbumPrefetchTests
{
    [Fact]
    public async Task Undo_excludes_tracks_whose_original_album_was_deleted_without_recreating_the_album()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var observer = new NameObserver();
        await using var db = new KoukeiDbContext(new DbContextOptionsBuilder<KoukeiDbContext>()
            .UseSqlite(connection).EnableServiceProviderCaching(false).AddInterceptors(observer).Options);
        await db.Database.MigrateAsync();
        var albums = new[] { new MusicAlbum { Name = "Same" }, new MusicAlbum { Name = "Same" } };
        var tracks = albums.Select((album, i) => new Music
        { Name = "Track", AlbumTitle = "Same", Membership = Koukei.Data.Entities.MediaMembership.ForParent(album) }
            .WithMediaFile(Path.GetFullPath("undo-missing-album-" + i + ".flac"))).ToArray();
        db.AddRange(albums); db.AddRange(tracks); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var service = new MediaOrganizationService(db);
        var inputs = (await service.GetSuggestionInputsAsync(new() { ItemIds = tracks.Select(x => x.Id).ToArray() }))
            .Items.ToDictionary(x => x.ItemId);
        var request = new Koukei.Data.Dtos.MediaOrganizationPreviewRequest
        {
            Assignments = tracks.Select(track => new Koukei.Data.Dtos.MediaOrganizationAssignment
            { ItemId = track.Id, ExpectedRevision = inputs[track.Id].Revision, TargetKind = MediaItemKind.AudioRecording }).ToArray()
        };
        var preview = await service.PreviewAsync(request);
        var committed = await service.CommitAsync(new() { PreviewRequest = request, PreviewToken = preview.PreviewToken });
        await db.MediaItems.IgnoreAutoIncludes().Where(x => x.Id == albums[0].Id).ExecuteDeleteAsync();
        var undoPreview = await service.PreviewUndoAsync(committed.OperationId!.Value);
        Assert.Equal(tracks[1].Id, Assert.Single(undoPreview.RevertibleItemIds));
        var conflict = Assert.Single(undoPreview.Conflicts);
        Assert.Equal(tracks[0].Id, conflict.ItemId);
        Assert.Equal(MediaOrganizationConflictKind.InvalidTarget, conflict.ConflictKind);
        observer.UndoAlbums = 0;
        var result = await service.UndoAsync(new() { OperationId = committed.OperationId.Value, PreviewToken = undoPreview.PreviewToken });
        Assert.Equal(1, result.CommittedCount); Assert.Equal(1, result.ExcludedCount);
        Assert.Equal(2, observer.UndoAlbums);
        Assert.Equal(tracks[0].Id, await db.AudioRecordings.Select(x => x.Id).SingleAsync());
        Assert.Equal(tracks[1].Id, await db.MusicTracks.Select(x => x.Id).SingleAsync());
        Assert.Equal(albums[1].Id, await db.MediaMemberships.Select(x => x.ParentId).SingleAsync());
        Assert.Equal(albums[1].Id, await db.MusicAlbums.Select(x => x.Id).SingleAsync());
    }

    [Fact]
    public async Task Undo_preview_batches_snapshots_and_album_checks_and_distinguishes_missing_changed_and_read_failure()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var observer = new NameObserver();
        await using var db = new KoukeiDbContext(new DbContextOptionsBuilder<KoukeiDbContext>()
            .UseSqlite(connection).EnableServiceProviderCaching(false).AddInterceptors(observer).Options);
        await db.Database.MigrateAsync();
        var albums = new[] { new MusicAlbum { Name = "Same" }, new MusicAlbum { Name = "Same" } };
        var tracks = Enumerable.Range(0, 401).Select(i => new Music
        { Name = "Track", AlbumTitle = "Same", Membership = Koukei.Data.Entities.MediaMembership.ForParent(albums[i % 2]) }
            .WithMediaFile(Path.GetFullPath("undo-batch-" + i + ".flac"))).ToArray();
        db.AddRange(albums); db.AddRange(tracks); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var service = new MediaOrganizationService(db);
        var inputs = (await service.GetSuggestionInputsAsync(new() { ItemIds = tracks.Select(x => x.Id).ToArray(), Take = 401 }))
            .Items.ToDictionary(x => x.ItemId);
        var request = new Koukei.Data.Dtos.MediaOrganizationPreviewRequest
        {
            Assignments = tracks.Select(track => new Koukei.Data.Dtos.MediaOrganizationAssignment
            { ItemId = track.Id, ExpectedRevision = inputs[track.Id].Revision, TargetKind = MediaItemKind.AudioRecording }).ToArray()
        };
        var preview = await service.PreviewAsync(request);
        Assert.Equal(401, preview.ValidCount);
        var committed = await service.CommitAsync(new() { PreviewRequest = request, PreviewToken = preview.PreviewToken });
        observer.SnapshotResolutions = 0; observer.FailSnapshotBatch = 2; observer.FailAsReadError = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.PreviewUndoAsync(committed.OperationId!.Value));
        observer.FailSnapshotBatch = null; observer.FailAsReadError = false;
        Assert.Empty(db.ChangeTracker.Entries());
        Assert.Equal(401, await db.AudioRecordings.CountAsync());
        Assert.Equal(1, await db.MediaOrganizationOperations.CountAsync());
        observer.SnapshotItems = 0; observer.SnapshotResolutions = 0; observer.UndoAlbums = 0;
        var undo = await service.PreviewUndoAsync(committed.OperationId!.Value);
        Assert.Empty(undo.Conflicts); Assert.Equal(401, undo.RevertibleItemIds.Count);
        Assert.Equal(6, observer.SnapshotItems); Assert.Equal(2, observer.SnapshotResolutions); Assert.Equal(1, observer.UndoAlbums);
        // Fail after all restore writes, while capturing the second final snapshot batch.
        observer.SnapshotResolutions = 0; observer.FailSnapshotBatch = 6;
        await Assert.ThrowsAsync<InjectedFailure>(() => service.UndoAsync(new() { OperationId = committed.OperationId.Value, PreviewToken = undo.PreviewToken }));
        observer.FailSnapshotBatch = null;
        Assert.Empty(db.ChangeTracker.Entries());
        Assert.Equal(401, await db.AudioRecordings.CountAsync());
        Assert.Equal(0, await db.MusicTracks.CountAsync());
        Assert.Equal(1, await db.MediaOrganizationOperations.CountAsync());
        await db.MediaItems.IgnoreAutoIncludes().Where(x => x.Id == tracks[0].Id).ExecuteDeleteAsync();
        await db.MediaItems.Where(x => x.Id == tracks[1].Id).ExecuteUpdateAsync(update =>
            update.SetProperty(x => x.Revision, x => x.Revision + 1).SetProperty(x => x.Name, "External edit"));
        var conflicted = await service.PreviewUndoAsync(committed.OperationId.Value);
        Assert.Equal(399, conflicted.RevertibleItemIds.Count);
        Assert.Equal(MediaOrganizationConflictKind.MissingItem, Assert.Single(conflicted.Conflicts, x => x.ItemId == tracks[0].Id).ConflictKind);
        Assert.Equal(MediaOrganizationConflictKind.StructureChanged, Assert.Single(conflicted.Conflicts, x => x.ItemId == tracks[1].Id).ConflictKind);
        observer.UndoAlbums = 0;
        var result = await service.UndoAsync(new() { OperationId = committed.OperationId.Value, PreviewToken = conflicted.PreviewToken });
        Assert.Equal(2, observer.UndoAlbums); // Preview and pre-write validation, independent of track count.
        Assert.Equal(399, result.CommittedCount); Assert.Equal(2, result.ExcludedCount);
        Assert.Equal(399, await db.MusicTracks.CountAsync());
        Assert.Equal("External edit", await db.AudioRecordings.Where(x => x.Id == tracks[1].Id).Select(x => x.Name).SingleAsync());
        Assert.False(await db.MediaItems.IgnoreAutoIncludes().AnyAsync(x => x.Id == tracks[0].Id));
        var parents = await db.MediaMemberships.ToDictionaryAsync(x => x.ChildId, x => x.ParentId);
        for (var i = 2; i < tracks.Length; i++) Assert.Equal(albums[i % 2].Id, parents[tracks[i].Id]);
    }

    [Theory]
    [InlineData(24)]
    [InlineData(401)]
    public async Task Organization_reads_names_once_preserves_same_name_targets_and_rolls_back_new_drafts(int count)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var observer = new NameObserver();
        await using var db = new KoukeiDbContext(new DbContextOptionsBuilder<KoukeiDbContext>()
            .UseSqlite(connection).EnableServiceProviderCaching(false).AddInterceptors(observer).Options);
        await db.Database.MigrateAsync();
        var first = new MusicAlbum { Name = "Same" };
        var second = new MusicAlbum { Name = "Same" };
        var tracks = Enumerable.Range(0, count).Select(i => new AudioItem { Name = "Track " + i }
            .WithMediaFile(Path.GetFullPath("prefetch-track-" + i + ".flac"))).ToArray();
        db.AddRange(first, second);
        db.AddRange(tracks);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var service = new MediaOrganizationService(db);
        var input = await service.GetSuggestionInputsAsync(new() { ItemIds = tracks.Select(track => track.Id).ToArray(), Take = count });
        var byId = input.Items.ToDictionary(item => item.ItemId);
        var request = new Koukei.Data.Dtos.MediaOrganizationPreviewRequest
        {
            Assignments = tracks.Select((track, i) => new Koukei.Data.Dtos.MediaOrganizationAssignment
            {
                ItemId = track.Id, ExpectedRevision = byId[track.Id].Revision, TargetKind = MediaItemKind.Music,
                CollectionTarget = i % 3 == 2 ? new() { DraftKey = "new" } : new() { ExistingId = i % 3 == 0 ? first.Id : second.Id },
                IndexNumber = i + 1
            }).ToArray(),
            DraftTargets = [new() { DraftKey = "new", Kind = MediaItemKind.MusicAlbum, Name = "Draft" }]
        };
        var preview = await service.PreviewAsync(request);
        Assert.Equal(count, preview.ValidCount);
        observer.Fail = true;
        await Assert.ThrowsAsync<InjectedFailure>(() => service.CommitAsync(new() { PreviewRequest = request, PreviewToken = preview.PreviewToken }));
        observer.Fail = false;
        Assert.Empty(db.ChangeTracker.Entries());
        Assert.Equal(2, await db.MusicAlbums.CountAsync());
        Assert.Equal(count, await db.AudioItems.CountAsync());
        Assert.Equal(0, await db.MediaMemberships.CountAsync());
        Assert.Equal(0, await db.MediaOrganizationOperations.CountAsync());
        observer.SnapshotResolutions = 0;
        observer.FailSnapshotBatch = (count + 399) / 400;
        await Assert.ThrowsAsync<InjectedFailure>(() => service.CommitAsync(new() { PreviewRequest = request, PreviewToken = preview.PreviewToken }));
        observer.FailSnapshotBatch = null;
        Assert.Empty(db.ChangeTracker.Entries());
        Assert.Equal(2, await db.MusicAlbums.CountAsync());
        Assert.Equal(count, await db.AudioItems.CountAsync());
        Assert.Equal(0, await db.MediaMemberships.CountAsync());
        Assert.Equal(0, await db.MediaOrganizationResolutions.CountAsync());
        Assert.Equal(0, await db.MediaOrganizationOperations.CountAsync());
        observer.Reads = 0;
        observer.SnapshotItems = 0; observer.SnapshotResolutions = 0;
        var committed = await service.CommitAsync(new() { PreviewRequest = request, PreviewToken = preview.PreviewToken });
        Assert.Equal(1, observer.Reads);
        Assert.Equal(3 * ((count + 399) / 400), observer.SnapshotItems);
        Assert.Equal((count + 399) / 400, observer.SnapshotResolutions);
        Assert.Equal(count, committed.CommittedCount);
        var newId = committed.CreatedTargets["new"];
        var saved = await db.MusicTracks.AsNoTracking().Select(track => new { track.Id, track.AlbumTitle, ParentId = track.Membership!.ParentId }).ToDictionaryAsync(track => track.Id);
        for (var i = 0; i < tracks.Length; i++)
        {
            Assert.Equal(i % 3 == 0 ? first.Id : i % 3 == 1 ? second.Id : newId, saved[tracks[i].Id].ParentId);
            Assert.Equal(i % 3 == 2 ? "Draft" : "Same", saved[tracks[i].Id].AlbumTitle);
        }
        var undo = await service.UndoPreparedAsync(new() { OperationId = committed.OperationId!.Value });
        Assert.Equal(count, undo.CommittedCount);
        Assert.Equal(count, await db.AudioItems.CountAsync());
        Assert.Equal(0, await db.MediaMemberships.CountAsync());
        Assert.Equal(2, await db.MusicAlbums.CountAsync());
        Assert.False(await db.MediaItems.IgnoreAutoIncludes().AnyAsync(item => item.Id == newId));
    }

    private sealed class InjectedFailure : Exception;
    private sealed class NameObserver : DbCommandInterceptor
    {
        public int Reads;
        public int SnapshotItems, SnapshotResolutions;
        public int UndoAlbums;
        public int? FailSnapshotBatch;
        public bool FailAsReadError;
        public bool Fail;
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("Koukei organization: undo album batch", StringComparison.Ordinal)) UndoAlbums++;
            if (command.CommandText.Contains("Koukei organization: snapshot item batch", StringComparison.Ordinal))
            {
                SnapshotItems++;
                Assert.DoesNotContain("MediaFiles", command.CommandText, StringComparison.Ordinal);
                Assert.DoesNotContain("ItemPeople", command.CommandText, StringComparison.Ordinal);
            }
            if (command.CommandText.Contains("Koukei organization: snapshot resolution batch", StringComparison.Ordinal) &&
                ++SnapshotResolutions == FailSnapshotBatch)
            {
                if (FailAsReadError) throw new InvalidOperationException("Injected read failure");
                throw new InjectedFailure();
            }
            if (command.CommandText.Contains("Koukei organization: album name batch", StringComparison.Ordinal))
            {
                Reads++;
                if (Fail) throw new InjectedFailure();
            }
            return ValueTask.FromResult(result);
        }
    }
}
