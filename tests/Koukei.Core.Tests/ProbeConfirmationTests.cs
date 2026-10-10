using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class ProbeConfirmationTests
{
    [Theory]
    [InlineData("file")]
    [InlineData("owner")]
    [InlineData("parent")]
    [InlineData("library")]
    [InlineData("draft")]
    [InlineData("ownership")]
    [InlineData("inclusion")]
    [InlineData("hierarchy")]
    [InlineData("deleted")]
    public async Task Original_confirmation_rejects_changed_affected_state(string change)
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory();
        await using var database = await TestDatabase.CreateAsync();
        var db = database.Context;
        var files = new MediaFileService(db);
        var file = await files.UpsertAsync(new() { Path = temp.GetPath("movie.mkv") }, token);
        var library = new MediaLibrary { Name = "Movies" };
        var parent = new MovieSeries { Name = "Collection" };
        var owner = new Movie { Name = "Movie", LibraryMemberships = [new() { Library = library }] };
        owner.SetDefaultFileId(file.Id);
        owner.SetParentId(parent.Id);
        db.AddRange(parent, owner); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var selection = new ProbeTargetSelection(file.Id, owner.Id, NewAlbumDraftId: Guid.NewGuid());
        var confirmations = new ProbeConfirmationService(db);
        var original = await confirmations.ReadAsync(selection, token);
        switch (change)
        {
            case "file": await files.UpsertAsync(new() { Id = file.Id, Path = file.Path, FileSize = 42 }, token); break;
            case "owner":
            case "parent":
                var item = await db.MediaItems.SingleAsync(x => x.Id == (change == "owner" ? owner.Id : parent.Id), token);
                item.Name = "Changed"; await db.SaveChangesAsync(token); break;
            case "library":
                var lib = await db.MediaLibraries.SingleAsync(x => x.Id == library.Id, token);
                lib.Name = "Changed"; await db.SaveChangesAsync(token); break;
            case "draft":
                db.Add(new Koukei.Data.Entities.Audio.Music.MusicAlbum { Id = selection.NewAlbumDraftId!.Value, Name = "Appeared" });
                await db.SaveChangesAsync(token); break;
            case "ownership":
                await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM VersionParts WHERE FileId = {file.Id}", token);
                break;
            case "deleted":
                await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM VersionParts WHERE FileId = {file.Id}", token);
                await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM MediaFiles WHERE Id = {file.Id}", token);
                break;
            case "inclusion":
                await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM LibraryMembership WHERE ItemId = {owner.Id}", token);
                break;
            case "hierarchy":
                await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM MediaMembership WHERE ChildId = {owner.Id}", token);
                break;
        }
        db.ChangeTracker.Clear();
        await using var outer = await db.Database.BeginTransactionAsync(token);
        db.Add(new MediaLibrary { Name = "Prior outer work" }); await db.SaveChangesAsync(token);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => confirmations.ValidateAsync(original, selection, token));
        Assert.True(await db.MediaLibraries.AnyAsync(x => x.Name == "Prior outer work", token));
        await outer.RollbackAsync(token);
    }

    [Fact]
    public async Task Confirmation_is_database_bound_and_does_not_own_borrowed_transaction()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory();
        await using var database = await TestDatabase.CreateAsync();
        await using var other = await TestDatabase.CreateAsync();
        var db = database.Context;
        var file = await new MediaFileService(db).UpsertAsync(new() { Path = temp.GetPath("file.mkv") }, token);
        var selection = new ProbeTargetSelection(file.Id);
        var service = new ProbeConfirmationService(db);
        var original = await service.ReadAsync(selection, token);
        await using (var foreign = await other.Context.Database.BeginTransactionAsync(token))
            await Assert.ThrowsAsync<InvalidOperationException>(() => new ProbeConfirmationService(other.Context)
                .ValidateAsync(original, selection, token));
        await using var outer = await db.Database.BeginTransactionAsync(token);
        var sentinel = new MediaLibrary { Name = "Sentinel" };
        db.Add(sentinel); await db.SaveChangesAsync(token);
        await service.ValidateAsync(original, selection, token);
        var borrowed = await service.ReadAsync(selection, token);
        Assert.Equal(original, borrowed);
        Assert.Same(outer, db.Database.CurrentTransaction);
        await outer.RollbackAsync(token); db.ChangeTracker.Clear();
        Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
    }

    [Fact]
    public async Task Confirmation_read_preserves_pending_draft_and_validation_requires_transaction()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory();
        await using var database = await TestDatabase.CreateAsync();
        var db = database.Context;
        var file = await new MediaFileService(db).UpsertAsync(new() { Path = temp.GetPath("file.mkv") }, token);
        var selection = new ProbeTargetSelection(file.Id);
        var service = new ProbeConfirmationService(db);
        var original = await service.ReadAsync(selection, token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ValidateAsync(original, selection, token));
        var draft = new MediaLibrary { Name = "Unsaved" }; db.Add(draft);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ReadAsync(selection, token));
        await using var outer = await db.Database.BeginTransactionAsync(token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ValidateAsync(original, selection, token));
        Assert.Equal(EntityState.Added, db.Entry(draft).State);
        Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == draft.Id, token));
    }
}
