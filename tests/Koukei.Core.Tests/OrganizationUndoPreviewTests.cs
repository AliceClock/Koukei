using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Audio.Music;
using Koukei.Data.Entities.Video;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class OrganizationUndoPreviewTests
{
    [Theory]
    [InlineData("restoration-parent", false)] [InlineData("restoration-parent", true)]
    [InlineData("current-parent", false)] [InlineData("current-parent", true)]
    [InlineData("work", false)] [InlineData("work", true)]
    [InlineData("deleted-parent", false)] [InlineData("deleted-parent", true)]
    [InlineData("related-endpoint", false)] [InlineData("related-endpoint", true)]
    public async Task Changes_after_confirmation_reject_old_undo_and_preserve_outer_work(string changed, bool borrow)
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var oldAlbum = new MusicAlbum { Name = "Same" };
        var music = new Music { Name = "Song", AlbumTitle = "Same", Membership = MediaMembership.ForParent(oldAlbum) }
            .WithMediaFile(Path.GetFullPath("undo-token.flac"));
        var video = new MusicVideo { Name = "Video" }.WithMediaFile(Path.GetFullPath("undo-token.mp4"));
        db.AddRange(oldAlbum, music, video); await db.SaveChangesAsync();
        db.MediaRelations.Add(new() { SourceId = video.Id, TargetId = music.Id, Kind = MediaRelationKind.MusicVideo });
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var service = new MediaOrganizationService(db);
        var input = (await service.GetItemAsync(music.Id))!;
        var request = new MediaOrganizationPreviewRequest { Assignments = [new() { ItemId = music.Id,
            ExpectedRevision = input.Revision, TargetKind = MediaItemKind.Music, CollectionTarget = new() { DraftKey = "new" } }],
            DraftTargets = [new() { DraftKey = "new", Name = "Same", Kind = MediaItemKind.MusicAlbum }] };
        var organize = await service.PreviewAsync(request);
        var committed = await service.CommitAsync(new() { PreviewRequest = request, PreviewToken = organize.PreviewToken });
        var newAlbum = committed.CreatedTargets["new"];
        var operation = committed.OperationId!.Value;
        var preview = await service.PreviewUndoAsync(operation);
        Assert.Single(preview.SelectedItemIds); Assert.Single(preview.RevertibleItemIds);
        Assert.Equal(preview.PreviewToken, (await service.PreviewUndoAsync(operation)).PreviewToken);
        var sourceRevision = (await service.GetItemAsync(music.Id))!.Revision;
        var id = changed switch { "restoration-parent" or "deleted-parent" => oldAlbum.Id,
            "current-parent" => newAlbum, "related-endpoint" => video.Id, _ => music.Id };
        if (changed == "deleted-parent") await db.MediaItems.IgnoreAutoIncludes().Where(x => x.Id == id).ExecuteDeleteAsync();
        else await db.MediaItems.Where(x => x.Id == id).ExecuteUpdateAsync(x => x.SetProperty(y => y.Revision, y => y.Revision + 1));
        if (changed != "work") Assert.Equal(sourceRevision, (await service.GetItemAsync(music.Id))!.Revision);
        await using var outer = borrow ? await db.Database.BeginTransactionAsync() : null;
        var sentinel = new MediaLibrary { Name = "Previously saved" }; db.Add(sentinel); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.UndoAsync(new() { OperationId = operation,
            ItemIds = preview.SelectedItemIds, PreviewToken = preview.PreviewToken }));
        Assert.Same(outer, db.Database.CurrentTransaction); Assert.Empty(db.ChangeTracker.Entries());
        Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id));
        Assert.Equal(newAlbum, await db.MediaMemberships.Where(x => x.ChildId == music.Id).Select(x => x.ParentId).SingleAsync());
        Assert.Single(await db.MediaOrganizationOperations.ToListAsync()); Assert.Single(await db.MediaRelations.ToListAsync());
        var fresh = await service.PreviewUndoAsync(operation); Assert.NotEqual(preview.PreviewToken, fresh.PreviewToken);
        var undoRequest = new MediaOrganizationUndoRequest { OperationId = operation,
            ItemIds = fresh.SelectedItemIds, PreviewToken = fresh.PreviewToken };
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER reject_undo_token BEFORE INSERT ON MediaOrganizationOperations BEGIN SELECT RAISE(ABORT, 'failure'); END");
        await Assert.ThrowsAsync<DbUpdateException>(() => service.UndoAsync(undoRequest));
        Assert.Single(await db.MediaOrganizationOperations.ToListAsync());
        Assert.Equal(newAlbum, await db.MediaMemberships.Where(x => x.ChildId == music.Id).Select(x => x.ParentId).SingleAsync());
        Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id));
        Assert.Same(outer, db.Database.CurrentTransaction);
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER reject_undo_token");
        var undone = await service.UndoAsync(undoRequest);
        Assert.Equal(changed is "work" or "deleted-parent" ? 0 : 1, undone.CommittedCount);
        Assert.Equal(2, await db.MediaOrganizationOperations.CountAsync());
        if (outer is not null)
        {
            await outer.RollbackAsync(); db.ChangeTracker.Clear();
            Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id));
            Assert.Single(await db.MediaOrganizationOperations.ToListAsync());
            Assert.Equal(newAlbum, await db.MediaMemberships.Where(x => x.ChildId == music.Id).Select(x => x.ParentId).SingleAsync());
        }
    }

    [Fact]
    public async Task Missing_forged_and_changed_selection_tokens_are_rejected_without_history_writes()
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var first = new Movie { Name = "Same" }; var second = new Movie { Name = "Same" };
        db.AddRange(first, second); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var service = new MediaOrganizationService(db);
        var automatic = await service.AutoResolveAsync(new() { ItemIds = [first.Id, second.Id] });
        var preview = await service.PreviewUndoAsync(automatic.OperationId!.Value);
        Assert.Equal(2, preview.SelectedItemIds.Count);
        await Assert.ThrowsAsync<ArgumentException>(() => service.UndoAsync(new() { OperationId = preview.OperationId }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.UndoAsync(new() { OperationId = preview.OperationId, PreviewToken = "forged" }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.UndoAsync(new() { OperationId = preview.OperationId,
            ItemIds = [first.Id], PreviewToken = preview.PreviewToken }));
        Assert.Single(await db.MediaOrganizationOperations.ToListAsync());
        var partial = await service.PreviewUndoAsync(preview.OperationId, [first.Id]);
        Assert.Equal([first.Id], partial.SelectedItemIds);
        Assert.Equal(1, (await service.UndoAsync(new() { OperationId = partial.OperationId,
            ItemIds = partial.SelectedItemIds, PreviewToken = partial.PreviewToken })).CommittedCount);
    }
}
