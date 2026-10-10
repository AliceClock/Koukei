using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Entities;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class StorageRelocationConfirmationTests
{
    [Fact]
    public async Task Destination_scan_reassignment_to_an_equal_revision_library_invalidates_original()
    {
        var token = TestContext.Current.CancellationToken; using var temp = new TempDirectory();
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context; var store = new StorageLocationStore(db);
        var root = await store.RegisterAsync(temp.GetPath("source"), token);
        var destination = temp.GetPath("target");
        var first = new MediaLibrary { Name = "First" }; var second = new MediaLibrary { Name = "Second" };
        var scan = new MediaLibraryRoot { Path = destination, MediaLibrary = first };
        db.AddRange(scan, second); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        Assert.Equal(first.Revision, second.Revision);
        var original = await store.ConfirmRelocationAsync(root.Original!, destination, token);
        await db.MediaLibraryRoots.Where(x => x.Id == scan.Id).ExecuteUpdateAsync(x => x.SetProperty(r => r.MediaLibraryId, second.Id), token);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => store.RelocateAsync(original, token));
        Assert.Equal(root.Path, await db.StorageRoots.Where(x => x.Id == root.Id).Select(x => x.Path).SingleAsync(token));
        Assert.False(db.HasPendingChanges);
    }

    [Theory]
    [InlineData("nested")] [InlineData("scan")] [InlineData("library")] [InlineData("file")]
    [InlineData("new-root")] [InlineData("target-file")] [InlineData("target-scan")]
    public async Task Original_scope_rejects_related_changes_before_any_root_update(string change)
    {
        var token = TestContext.Current.CancellationToken; using var temp = new TempDirectory();
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context; var store = new StorageLocationStore(db);
        var path = temp.GetPath("source"); var destination = temp.GetPath("destination");
        var root = await store.RegisterAsync(path, token); var child = await store.RegisterAsync(Path.Combine(path, "nested"), token);
        var library = new MediaLibrary { Name = "Library" }; var scan = new MediaLibraryRoot { MediaLibrary = library, Path = path };
        var file = new MediaFile { Path = Path.Combine(path, "nested", "movie.mkv"), Discovery = new FileDiscoveryState { Root = scan, Library = library } };
        db.Add(file); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var original = await store.ConfirmRelocationAsync(await store.ReadRelocationSourceAsync(root.Id, root.Revision, token), destination, token);
        switch (change)
        {
            case "nested": await db.StorageRoots.Where(x => x.Id == child.Id).ExecuteUpdateAsync(x => x.SetProperty(r => r.Revision, r => r.Revision + 1), token); break;
            case "scan": await db.MediaLibraryRoots.Where(x => x.Id == scan.Id).ExecuteUpdateAsync(x => x.SetProperty(r => r.IncludeSubdirectories, false), token); break;
            case "library": await db.MediaLibraries.Where(x => x.Id == library.Id).ExecuteUpdateAsync(x => x.SetProperty(r => r.Revision, r => r.Revision + 1), token); break;
            case "file": await db.MediaFiles.Where(x => x.Id == file.Id).ExecuteUpdateAsync(x => x.SetProperty(r => r.ContentRevision, r => r.ContentRevision + 1), token); break;
            case "new-root": await store.RegisterAsync(Path.Combine(path, "late"), token); break;
            case "target-file": db.Add(new MediaFile { Path = Path.Combine(destination, "nested", "movie.mkv") }); await db.SaveChangesAsync(token); break;
            case "target-scan": db.Add(new MediaLibraryRoot { MediaLibrary = new MediaLibrary { Name = "Target" }, Path = destination }); await db.SaveChangesAsync(token); break;
        }
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectUnexpectedRelocation BEFORE UPDATE ON StorageRoots BEGIN SELECT RAISE(ABORT, 'must reject original first'); END", token);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => store.RelocateAsync(original, token));
        Assert.Equal(root.Path, await db.StorageRoots.Where(x => x.Id == root.Id).Select(x => x.Path).SingleAsync(token));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => store.RelocateAsync(original, token));
        Assert.False(db.HasPendingChanges);
    }

    [Fact]
    public async Task Source_is_retained_before_target_confirmation_and_foreign_database_cannot_apply_it()
    {
        var token = TestContext.Current.CancellationToken; using var temp = new TempDirectory();
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context; var store = new StorageLocationStore(db);
        var root = await store.RegisterAsync(temp.GetPath("source"), token);
        var source = root.Original!;
        db.Add(new MediaLibraryRoot { MediaLibrary = new MediaLibrary { Name = "New scan" }, Path = root.Path }); await db.SaveChangesAsync(token);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => store.ConfirmRelocationAsync(source, temp.GetPath("target"), token));
        var current = await store.ReadRelocationSourceAsync(root.Id, root.Revision, token);
        var original = await store.ConfirmRelocationAsync(current, temp.GetPath("target"), token);
        await using var foreign = await TestDatabase.CreateAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => new StorageLocationStore(foreign.Context).RelocateAsync(original, token));
        Assert.Empty(await foreign.Context.StorageRoots.ToArrayAsync(token));
    }

    [Fact]
    public async Task Operational_probe_state_and_unrelated_roots_do_not_invalidate_relocation()
    {
        var token = TestContext.Current.CancellationToken; using var temp = new TempDirectory();
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context; var store = new StorageLocationStore(db);
        var root = await store.RegisterAsync(temp.GetPath("source"), token);
        var file = new MediaFile { Path = Path.Combine(root.Path, "movie.mkv") }; db.Add(file); await db.SaveChangesAsync(token);
        var original = await store.ConfirmRelocationAsync(await store.ReadRelocationSourceAsync(root.Id, root.Revision, token), temp.GetPath("target"), token);
        await db.MediaFiles.Where(x => x.Id == file.Id).ExecuteUpdateAsync(x => x.SetProperty(f => f.ProbeStatus, MediaFileProbeStatus.Failed), token);
        await store.RegisterAsync(temp.GetPath("unrelated"), token);
        Assert.True((await store.RelocateAsync(original, token)).HasChanges);
    }
}
