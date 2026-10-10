using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Audio.Music;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class ImportProbeConfirmationTests
{
    [Theory]
    [InlineData("appeared")] [InlineData("deleted")] [InlineData("replaced")]
    [InlineData("album")] [InlineData("draft")] [InlineData("owner")]
    [InlineData("inclusion")] [InlineData("root")] [InlineData("new-root")]
    public async Task Path_confirmation_rejects_identity_or_selected_state_changes(string change)
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory();
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var path = temp.GetPath(Path.Combine("sub", "song.flac")); var files = new MediaFileService(db);
        var album = new MusicAlbum { Name = "Album" }; var library = new MediaLibrary { Name = "Music" };
        db.AddRange(album, library); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var existing = change is "deleted" or "replaced" or "owner"
            ? await files.UpsertAsync(new() { Path = path }, token) : null;
        var root = change == "root" ? await new StorageLocationStore(db).RegisterAsync(temp.Path, token) : null;
        var draftId = Guid.NewGuid();
        var selection = new ImportProbeTargetSelection(path,
            ExistingAlbumId: change == "draft" ? null : album.Id,
            NewAlbumDraftId: change == "draft" ? draftId : null);
        var service = new ProbeConfirmationService(db);
        var original = await service.ReadImportAsync(selection, token);
        Assert.Equal(existing?.Id, original.FileId);
        Assert.False(File.Exists(path));
        switch (change)
        {
            case "root":
                await new StorageLocationStore(db).RelocateFixtureAsync(root!.Id, root.Revision, temp.Path + "-relocated", token); break;
            case "new-root":
                await new StorageLocationStore(db).RegisterAsync(temp.GetPath("sub"), token); break;
            case "appeared": await files.UpsertAsync(new() { Path = path }, token); break;
            case "deleted":
            case "replaced":
                await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM MediaFiles WHERE Id = {existing!.Id}", token);
                if (change == "replaced")
                {
                    var replacement = await files.UpsertAsync(new() { Path = path }, token);
                    Assert.NotEqual(existing.Id, replacement.Id);
                }
                break;
            case "album":
                var edited = await db.MusicAlbums.SingleAsync(x => x.Id == album.Id, token);
                edited.Name = "Edited"; await db.SaveChangesAsync(token); break;
            case "draft":
                db.Add(new MusicAlbum { Id = draftId, Name = "Appeared" }); await db.SaveChangesAsync(token); break;
            case "owner":
                var owner = new Movie { Name = "New owner" }; owner.SetDefaultFileId(existing!.Id);
                db.Add(owner); await db.SaveChangesAsync(token); break;
            case "inclusion":
                db.Add(new LibraryMembership { ItemId = album.Id, LibraryId = library.Id });
                await db.SaveChangesAsync(token); break;
        }
        db.ChangeTracker.Clear();
        await using var outer = await db.Database.BeginTransactionAsync(token);
        var sentinel = new MediaLibrary { Name = "Prior" }; db.Add(sentinel); await db.SaveChangesAsync(token);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.ValidateImportAsync(original, selection, token));
        // A stale request remains stale. Validation cannot silently recapture the current path.
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.ValidateImportAsync(original, selection, token));
        Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
        Assert.False(db.HasPendingChanges); Assert.Same(outer, db.Database.CurrentTransaction);
        await outer.RollbackAsync(token);
    }

    [Fact]
    public async Task Undiscovered_path_is_normalized_database_bound_and_does_not_register_files()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory();
        await using var database = await TestDatabase.CreateAsync(); await using var other = await TestDatabase.CreateAsync();
        var db = database.Context; var service = new ProbeConfirmationService(db);
        var selection = new ImportProbeTargetSelection(temp.GetPath("movie.mkv"));
        var original = await service.ReadImportAsync(selection, token);
        Assert.Null(original.FileId); Assert.Empty(await db.MediaFiles.ToListAsync(token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ValidateImportAsync(original, selection, token));
        await using (var foreign = await other.Context.Database.BeginTransactionAsync(token))
            await Assert.ThrowsAsync<InvalidOperationException>(() => new ProbeConfirmationService(other.Context)
                .ValidateImportAsync(original, selection, token));
        await using var outer = await db.Database.BeginTransactionAsync(token);
        await service.ValidateImportAsync(original, selection with { Path = Path.Combine(temp.Path, ".", "movie.mkv") }, token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ValidateImportAsync(original,
            selection with { Path = temp.GetPath("other.mkv") }, token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ValidateImportAsync(original,
            selection with { NewAlbumDraftId = Guid.NewGuid() }, token));
        Assert.Equal(original, await service.ReadImportAsync(selection, token));
        Assert.Same(outer, db.Database.CurrentTransaction); Assert.Empty(await db.MediaFiles.ToListAsync(token));
    }

    [Fact]
    public async Task Import_confirmation_preserves_unsaved_drafts()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory(); await using var database = await TestDatabase.CreateAsync();
        var db = database.Context; var service = new ProbeConfirmationService(db);
        var selection = new ImportProbeTargetSelection(temp.GetPath("movie.mkv"));
        var original = await service.ReadImportAsync(selection, token);
        var draft = new MediaLibrary { Name = "Unsaved" }; db.Add(draft);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ReadImportAsync(selection, token));
        await using var outer = await db.Database.BeginTransactionAsync(token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ValidateImportAsync(original, selection, token));
        Assert.Equal(EntityState.Added, db.Entry(draft).State);
        Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == draft.Id, token));
    }
}
