using Koukei.Core.Tests.Infrastructure;
using Koukei.Data;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Audio.AudioBook;
using Koukei.Data.Entities.Document.Book;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class MediaRelationStoreTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Joint_undo_restores_related_item_types_before_edges_regardless_of_selected_order(bool sourceFirst)
    {
        await using var database = await TestDatabase.CreateAsync();
        var db = database.Context;
        var album = new Koukei.Data.Entities.Audio.Music.MusicAlbum { Name = "Album" };
        var music = new Koukei.Data.Entities.Audio.Music.Music
        { Name = "Same", AlbumTitle = album.Name, Membership = MediaMembership.ForParent(album) }
            .WithMediaFile(Path.GetFullPath("joint-undo.flac"));
        var video = new Koukei.Data.Entities.Video.MusicVideo { Name = "Same" }
            .WithMediaFile(Path.GetFullPath("joint-undo.mp4"));
        db.AddRange(album, music, video); await db.SaveChangesAsync();
        var relations = new MediaRelationStore(db);
        var relation = new MediaRelationValue(Guid.NewGuid(), video.Id, music.Id, MediaRelationKind.MusicVideo, 0);
        await relations.SaveAsync(video.Id, [relation], await Revisions(db)); db.ChangeTracker.Clear();
        var originalDates = await db.MediaItems.Where(x => x.Id == video.Id || x.Id == music.Id)
            .Select(x => new { x.Id, x.DateLastSaved }).ToDictionaryAsync(x => x.Id, x => x.DateLastSaved);
        var service = new MediaOrganizationService(db);
        var revisions = (await service.GetSuggestionInputsAsync(new() { ItemIds = [video.Id, music.Id], Take = 2 }))
            .Items.ToDictionary(x => x.ItemId, x => x.Revision);
        var request = new MediaOrganizationPreviewRequest
        {
            Assignments = [
                new() { ItemId = video.Id, ExpectedRevision = revisions[video.Id], TargetKind = MediaItemKind.MusicVideo,
                    Resolution = MediaOrganizationResolutionKind.KeepCurrent },
                new() { ItemId = music.Id, ExpectedRevision = revisions[music.Id], TargetKind = MediaItemKind.AudioRecording }
            ]
        };
        var preview = await service.PreviewAsync(request);
        Assert.Equal(2, preview.ValidCount);
        var committed = await service.CommitAsync(new() { PreviewRequest = request, PreviewToken = preview.PreviewToken });
        Assert.Empty(await relations.ReadAsync(video.Id));
        var partial = await service.PreviewUndoAsync(committed.OperationId!.Value, [video.Id]);
        Assert.Empty(partial.RevertibleItemIds);
        Assert.Equal("organization.undo.related-types", Assert.Single(partial.Conflicts).ConflictMessage);
        var selected = sourceFirst ? new[] { video.Id, music.Id } : new[] { music.Id, video.Id };
        var undoPreview = await service.PreviewUndoAsync(committed.OperationId!.Value, selected);
        Assert.Empty(undoPreview.Conflicts);
        Assert.Equal(2, undoPreview.RevertibleItemIds.Count);
        var undone = await service.UndoPreparedAsync(new() { OperationId = committed.OperationId.Value, ItemIds = selected });
        Assert.Equal(2, undone.CommittedCount);
        Assert.Equal(relation, Assert.Single(await relations.ReadAsync(video.Id)));
        Assert.Equal(relation, Assert.Single(await relations.ReadAsync(music.Id)));
        Assert.Equal(album.Id, await db.MediaMemberships.Where(x => x.ChildId == music.Id).Select(x => x.ParentId).SingleAsync());
        Assert.True(await db.MusicTracks.AnyAsync(x => x.Id == music.Id));
        var dates = await db.MediaItems.Where(x => x.Id == video.Id || x.Id == music.Id)
            .Select(x => new { x.Id, x.DateLastSaved }).ToDictionaryAsync(x => x.Id, x => x.DateLastSaved);
        Assert.All(originalDates, entry => Assert.Equal(entry.Value, dates[entry.Key]));
        var redoPreview = await service.PreviewUndoAsync(undone.OperationId!.Value, selected);
        Assert.Empty(redoPreview.Conflicts);
        Assert.Equal(2, redoPreview.RevertibleItemIds.Count);
        var redo = await service.UndoPreparedAsync(new() { OperationId = undone.OperationId.Value, ItemIds = selected });
        Assert.Equal(2, redo.CommittedCount);
        Assert.Empty(await relations.ReadAsync(video.Id));
        Assert.True(await db.AudioRecordings.AnyAsync(x => x.Id == music.Id));
    }

    private static Task<Dictionary<Guid, long>> Revisions(KoukeiDbContext db) =>
        db.MediaItems.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Revision);

    [Fact]
    public async Task Namesakes_are_distinct_and_reordering_preserves_ids_with_bidirectional_reads()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("relations.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var audio = new AudioBook { Name = "Audio" };
        var first = new Book { Name = "Same" }; var second = new Book { Name = "Same" };
        db.AddRange(audio, first, second); await db.SaveChangesAsync();
        var store = new MediaRelationStore(db);
        MediaRelationValue[] values = [new(Guid.NewGuid(), audio.Id, first.Id, MediaRelationKind.AudioAdaptation, 0), new(Guid.NewGuid(), audio.Id, second.Id, MediaRelationKind.AudioAdaptation, 1)];
        await store.SaveAsync(audio.Id, values, await Revisions(db));
        Assert.Equal(values, await store.ReadAsync(audio.Id));
        Assert.Equal(values[0], Assert.Single(await store.ReadAsync(first.Id)));
        await store.SaveAsync(audio.Id, [values[0] with { SortOrder = 1 }, values[1] with { SortOrder = 0 }], await Revisions(db));
        Assert.Equal(new[] { values[1].Id, values[0].Id }, (await store.ReadAsync(audio.Id)).Select(x => x.Id));
        Assert.Empty(await db.MediaMemberships.ToListAsync());
    }

    [Fact]
    public async Task Stale_missing_and_incompatible_targets_never_partially_replace_relations()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("conflicts.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var audio = new AudioBook { Name = "Audio" }; var book = new Book { Name = "Book" };
        db.AddRange(audio, book); await db.SaveChangesAsync();
        var store = new MediaRelationStore(db); var revisions = await Revisions(db);
        var relation = new MediaRelationValue(Guid.NewGuid(), audio.Id, book.Id, MediaRelationKind.AudioAdaptation, 0);
        await store.SaveAsync(audio.Id, [relation], revisions);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => store.SaveAsync(audio.Id, [], revisions));
        await Assert.ThrowsAsync<KeyNotFoundException>(async () => await store.SaveAsync(audio.Id, [relation with { TargetId = Guid.NewGuid() }], await Revisions(db)));
        await Assert.ThrowsAsync<ArgumentException>(async () => await store.SaveAsync(audio.Id, [relation with { Kind = MediaRelationKind.MusicVideo }], await Revisions(db)));
        Assert.Equal(relation, Assert.Single(await store.ReadAsync(audio.Id)));
    }

    [Fact]
    public async Task Insert_failure_rolls_back_replaced_edges_and_owner_versions()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("rollback.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var audio = new AudioBook { Name = "Audio" }; var book = new Book { Name = "Book" };
        db.AddRange(audio, book); await db.SaveChangesAsync();
        var store = new MediaRelationStore(db);
        var relation = new MediaRelationValue(Guid.NewGuid(), audio.Id, book.Id, MediaRelationKind.AudioAdaptation, 0);
        await store.SaveAsync(audio.Id, [relation], await Revisions(db));
        var revisions = await Revisions(db);
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER FailRelation BEFORE INSERT ON MediaRelations BEGIN SELECT RAISE(ABORT, 'injected'); END");
        await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() => store.SaveAsync(audio.Id, [relation with { SortOrder = 1 }], revisions));
        Assert.Equal(relation, Assert.Single(await store.ReadAsync(audio.Id)));
        Assert.Equal(revisions.OrderBy(x => x.Key), (await Revisions(db)).OrderBy(x => x.Key));
    }

    [Fact]
    public async Task Organization_reclassification_and_undo_restore_relation_identity()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("undo.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var audio = new AudioBook { Name = "Audio" }.WithMediaFile(temp.GetPath("audio.mp3"));
        var book = new Book { Name = "Book" };
        db.AddRange(audio, book); await db.SaveChangesAsync();
        var store = new MediaRelationStore(db);
        var relation = new MediaRelationValue(Guid.NewGuid(), audio.Id, book.Id, MediaRelationKind.AudioAdaptation, 0);
        await store.SaveAsync(audio.Id, [relation], await Revisions(db)); db.ChangeTracker.Clear();
        var organization = new MediaOrganizationService(db);
        var input = Assert.Single((await organization.GetSuggestionInputsAsync(new() { ItemIds = [audio.Id], Take = 10 })).Items);
        var request = new MediaOrganizationPreviewRequest { Assignments = [new() { ItemId = audio.Id, ExpectedRevision = input.Revision, TargetKind = MediaItemKind.AudioRecording }] };
        var preview = await organization.PreviewAsync(request);
        Assert.Equal(1, preview.ValidCount);
        var result = await organization.CommitAsync(new() { PreviewToken = preview.PreviewToken, PreviewRequest = request });
        Assert.Empty(await store.ReadAsync(book.Id));
        await organization.UndoPreparedAsync(new() { OperationId = result.OperationId!.Value });
        Assert.Equal(relation, Assert.Single(await store.ReadAsync(book.Id)));
    }

    [Fact]
    public async Task Deleting_one_endpoint_removes_only_edges_and_database_rejects_duplicates()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("constraints.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var audio = new AudioBook { Name = "Audio" }; var book = new Book { Name = "Book" };
        db.AddRange(audio, book); await db.SaveChangesAsync();
        var store = new MediaRelationStore(db);
        await store.SaveAsync(audio.Id, [new(Guid.NewGuid(), audio.Id, book.Id, MediaRelationKind.AudioAdaptation, 0)], await Revisions(db));
        db.MediaRelations.Add(new() { SourceId = audio.Id, TargetId = book.Id, Kind = MediaRelationKind.AudioAdaptation });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync()); db.ChangeTracker.Clear();
        var before = (await Revisions(db))[audio.Id];
        Assert.True(await DeletionTestActions.DeleteAsync(db, book.Id));
        Assert.Empty(await store.ReadAsync(audio.Id));
        Assert.True(await db.MediaItems.AnyAsync(x => x.Id == audio.Id));
        Assert.True((await Revisions(db))[audio.Id] > before);
    }
}
