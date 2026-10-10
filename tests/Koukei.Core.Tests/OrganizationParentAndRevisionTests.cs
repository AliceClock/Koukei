using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Audio.AudioBook;
using Koukei.Data.Entities.Audio.Radio;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Entities.Video.TV;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class OrganizationParentAndRevisionTests
{
    [Theory]
    [InlineData("book", false, false)] [InlineData("book", false, true)]
    [InlineData("book", true, false)] [InlineData("book", true, true)]
    [InlineData("radio", false, false)] [InlineData("radio", false, true)]
    [InlineData("radio", true, false)] [InlineData("radio", true, true)]
    [InlineData("movie", false, false)] [InlineData("movie", false, true)]
    [InlineData("movie", true, false)] [InlineData("movie", true, true)]
    [InlineData("tv", false, false)] [InlineData("tv", false, true)]
    [InlineData("tv", true, false)] [InlineData("tv", true, true)]
    public async Task Missing_or_incompatible_original_parent_is_a_preview_conflict(string kind, bool changeType, bool borrow)
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        MediaItem parent = kind switch { "book" => new AudioBookSeries(), "radio" => new Radio(),
            "movie" => new MovieSeries(), _ => new TvSeason() };
        parent.Name = "Same";
        if (parent is TvSeason season)
        {
            var series = new TvSeries { Name = "Series" }; season.IndexNumber = 1;
            season.Membership = MediaMembership.ForParent(series); db.Add(series);
        }
        MediaItem source = kind switch { "book" => new AudioBook(), "radio" => new RadioEpisode(),
            "movie" => new Movie(), _ => new TvEpisode() };
        source.Name = "Work"; source.Membership = MediaMembership.ForParent(parent);
        source.WithMediaFile(Path.GetFullPath("parent-" + kind + (kind is "book" or "radio" ? ".m4b" : ".mkv")));
        db.AddRange(parent, source); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var service = new MediaOrganizationService(db); var input = (await service.GetItemAsync(source.Id))!;
        var request = new MediaOrganizationPreviewRequest { Assignments = [new() { ItemId = source.Id,
            ExpectedRevision = input.Revision, TargetKind = kind is "book" or "radio" ? MediaItemKind.AudioRecording : MediaItemKind.VideoRecording }] };
        var preview = await service.PreviewAsync(request); Assert.Equal(1, preview.ValidCount);
        var committed = await service.CommitAsync(new() { PreviewRequest = request, PreviewToken = preview.PreviewToken });
        var original = await service.PreviewUndoAsync(committed.OperationId!.Value); Assert.Single(original.RevertibleItemIds);
        if (changeType)
            await db.MediaItems.Where(x => x.Id == parent.Id).ExecuteUpdateAsync(x => x.SetProperty(y => EF.Property<MediaItemKind>(y, "ItemKind"), MediaItemKind.MusicAlbum)
                .SetProperty(y => y.Revision, y => y.Revision + 1));
        else await db.MediaItems.IgnoreAutoIncludes().Where(x => x.Id == parent.Id).ExecuteDeleteAsync();
        var sameName = new AudioBookSeries { Name = "Same" }; db.Add(sameName); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        await using var outer = borrow ? await db.Database.BeginTransactionAsync() : null;
        var sentinel = new MediaLibrary { Name = "Previously saved" }; db.Add(sentinel); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.UndoAsync(new() { OperationId = original.OperationId,
            ItemIds = original.SelectedItemIds, PreviewToken = original.PreviewToken }));
        var fresh = await service.PreviewUndoAsync(original.OperationId);
        Assert.Empty(fresh.RevertibleItemIds); Assert.Equal(MediaOrganizationConflictKind.InvalidTarget, Assert.Single(fresh.Conflicts).ConflictKind);
        var currentRevision = await db.MediaItems.Where(x => x.Id == source.Id).Select(x => x.Revision).SingleAsync();
        var result = await service.UndoAsync(new() { OperationId = fresh.OperationId, ItemIds = fresh.SelectedItemIds, PreviewToken = fresh.PreviewToken });
        Assert.Equal(0, result.CommittedCount); Assert.Equal(1, result.ExcludedCount);
        Assert.Equal(currentRevision, await db.MediaItems.Where(x => x.Id == source.Id).Select(x => x.Revision).SingleAsync());
        Assert.False(await db.MediaMemberships.AnyAsync(x => x.ChildId == source.Id));
        Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id)); Assert.Same(outer, db.Database.CurrentTransaction);
        if (outer is not null)
        {
            await outer.RollbackAsync(); db.ChangeTracker.Clear();
            Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id)); Assert.Single(await db.MediaOrganizationOperations.ToListAsync());
        }
    }

    [Theory]
    [InlineData("type", false)] [InlineData("type", true)]
    [InlineData("index", false)] [InlineData("index", true)]
    [InlineData("resolution", false)] [InlineData("resolution", true)]
    [InlineData("automatic", false)] [InlineData("automatic", true)]
    public async Task Writes_without_parent_changes_invalidate_metadata_versions_and_rollback_atomically(string mode, bool borrow)
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        MediaItem item = mode == "index" ? new AudioBook { Name = "Book", VolumeNumber = 1 } : new Movie { Name = "Movie" };
        db.Add(item); await db.SaveChangesAsync(); db.ChangeTracker.Clear(); var originalRevision = item.Revision;
        var service = new MediaOrganizationService(db); var metadata = new MetadataStore(db);
        await using var outer = borrow ? await db.Database.BeginTransactionAsync() : null;
        var sentinel = new MediaLibrary { Name = "Earlier" }; db.Add(sentinel); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        Guid operation;
        if (mode == "automatic") operation = (await service.AutoResolveAsync(new() { ItemIds = [item.Id] })).OperationId!.Value;
        else
        {
            var input = (await service.GetItemAsync(item.Id))!;
            var request = new MediaOrganizationPreviewRequest { Assignments = [new() { ItemId = item.Id,
                ExpectedRevision = input.Revision, TargetKind = mode == "type" ? MediaItemKind.VideoRecording : item.Kind,
                IndexNumber = mode == "index" ? 3 : null,
                Resolution = mode == "resolution" ? MediaOrganizationResolutionKind.KeepIndependent : MediaOrganizationResolutionKind.None }] };
            var preview = await service.PreviewAsync(request); Assert.Equal(1, preview.ValidCount);
            var commitRequest = new MediaOrganizationCommitRequest { PreviewRequest = request, PreviewToken = preview.PreviewToken };
            await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER reject_revision BEFORE INSERT ON MediaOrganizationOperations BEGIN SELECT RAISE(ABORT, 'failure'); END");
            await Assert.ThrowsAsync<DbUpdateException>(() => service.CommitAsync(commitRequest));
            Assert.Equal(originalRevision, await db.MediaItems.Where(x => x.Id == item.Id).Select(x => x.Revision).SingleAsync());
            Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id));
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER reject_revision");
            operation = (await service.CommitAsync(commitRequest)).OperationId!.Value;
        }
        var committedRevision = await db.MediaItems.Where(x => x.Id == item.Id).Select(x => x.Revision).SingleAsync();
        Assert.True(committedRevision > originalRevision); Assert.False(await db.MediaMemberships.AnyAsync(x => x.ChildId == item.Id));
        await Assert.ThrowsAsync<MetadataConcurrencyException>(() => metadata.SetFieldLocksAsync(item.Id, originalRevision, []));
        var undo = await service.PreviewUndoAsync(operation); Assert.Single(undo.RevertibleItemIds);
        var undoRequest = new MediaOrganizationUndoRequest { OperationId = operation, ItemIds = undo.SelectedItemIds, PreviewToken = undo.PreviewToken };
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER reject_undo_revision BEFORE INSERT ON MediaOrganizationOperations BEGIN SELECT RAISE(ABORT, 'failure'); END");
        await Assert.ThrowsAsync<DbUpdateException>(() => service.UndoAsync(undoRequest));
        Assert.Equal(committedRevision, await db.MediaItems.Where(x => x.Id == item.Id).Select(x => x.Revision).SingleAsync());
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER reject_undo_revision");
        Assert.Equal(1, (await service.UndoAsync(undoRequest)).CommittedCount);
        Assert.True(await db.MediaItems.Where(x => x.Id == item.Id).Select(x => x.Revision).SingleAsync() > committedRevision);
        await Assert.ThrowsAsync<MetadataConcurrencyException>(() => metadata.SetFieldLocksAsync(item.Id, committedRevision, []));
        if (mode == "index") Assert.Equal(1, await db.AudioBooks.Where(x => x.Id == item.Id).Select(x => x.VolumeNumber).SingleAsync());
        Assert.Same(outer, db.Database.CurrentTransaction);
        if (outer is not null)
        {
            await outer.RollbackAsync(); db.ChangeTracker.Clear();
            Assert.Equal(originalRevision, await db.MediaItems.Where(x => x.Id == item.Id).Select(x => x.Revision).SingleAsync());
            Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id)); Assert.Empty(await db.MediaOrganizationOperations.ToListAsync());
        }
    }
}
