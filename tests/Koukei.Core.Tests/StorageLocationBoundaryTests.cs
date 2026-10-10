﻿using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Entities;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class StorageLocationBoundaryTests
{
    [Theory]
    [InlineData(false, false)] [InlineData(false, true)] [InlineData(true, false)] [InlineData(true, true)]
    public async Task Storage_writes_preserve_outer_work_and_retry_after_late_failure(bool relocate, bool borrow)
    {
        var token = TestContext.Current.CancellationToken; using var temp = new TempDirectory();
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context; var store = new StorageLocationStore(db);
        var source = temp.GetPath("source"); var target = temp.GetPath("target");
        var parent = await store.RegisterAsync(source, token);
        var library = new MediaLibrary { Name = "Library" }; var scan = new MediaLibraryRoot { MediaLibrary = library, Path = source };
        var path = Path.Combine(source, "nested", "movie.mkv"); Directory.CreateDirectory(Path.GetDirectoryName(path)!); await File.WriteAllTextAsync(path, "original", token);
        var file = new MediaFile { Path = path, Discovery = new FileDiscoveryState { Root = scan, Library = library } }; db.Add(file); await db.SaveChangesAsync(token);
        var revision = await db.StorageRoots.Where(x => x.Id == parent.Id).Select(x => x.Revision).SingleAsync(token);
        var libraryRevision = library.Revision; var rootCount = await db.StorageRoots.CountAsync(token); var originalRoot = file.StorageRootId;
        var newPath = relocate ? target : Path.Combine(source, "nested");
        var original = relocate ? await store.ConfirmRelocationAsync(await store.ReadRelocationSourceAsync(parent.Id, revision, token), newPath, token) : null;
        await using var outer = borrow ? await db.Database.BeginTransactionAsync(token) : null;
        var sentinel = new MediaLibrary { Name = "Prior" }; db.Add(sentinel); await db.SaveChangesAsync(token);
        var sql = relocate
            ? "CREATE TRIGGER RejectStorage BEFORE UPDATE ON MediaLibraries BEGIN SELECT RAISE(ABORT, 'storage failure'); END"
            : "CREATE TRIGGER RejectStorage BEFORE UPDATE ON StorageRoots BEGIN SELECT RAISE(ABORT, 'storage failure'); END";
        await db.Database.ExecuteSqlRawAsync(sql, token);
        Func<Task<StorageLocationState>> save = () => relocate ? store.RelocateAsync(original!, token) : store.RegisterAsync(newPath, token);
        if (relocate) await Assert.ThrowsAsync<DbUpdateException>(() => save());
        else await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() => save());
        Assert.Equal(rootCount, await db.StorageRoots.CountAsync(token));
        Assert.Equal(originalRoot, await db.MediaFiles.Where(x => x.Id == file.Id).Select(x => x.StorageRootId).SingleAsync(token));
        Assert.Equal(revision, await db.StorageRoots.Where(x => x.Id == parent.Id).Select(x => x.Revision).SingleAsync(token));
        Assert.Equal(source, await db.MediaLibraryRoots.Select(x => x.Path).SingleAsync(token));
        Assert.Equal(libraryRevision, await db.MediaLibraries.Where(x => x.Id == library.Id).Select(x => x.Revision).SingleAsync(token));
        Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token)); Assert.False(db.HasPendingChanges); Assert.Same(outer, db.Database.CurrentTransaction);
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectStorage", token);
        var result = await save(); Assert.True(result.HasChanges);
        Assert.Equal(file.ContentRevision, await db.MediaFiles.Where(x => x.Id == file.Id).Select(x => x.ContentRevision).SingleAsync(token));
        var noOp = relocate ? await store.RelocateFixtureAsync(result.Id, result.Revision, newPath, token) : await store.RegisterAsync(newPath, token);
        Assert.False(noOp.HasChanges); Assert.Equal(result.Revision, noOp.Revision);
        Assert.Equal("original", await File.ReadAllTextAsync(path, token)); Assert.False(Directory.Exists(target));
        if (outer is not null)
        {
            await outer.RollbackAsync(token); db.ChangeTracker.Clear();
            Assert.Equal(rootCount, await db.StorageRoots.CountAsync(token));
            Assert.Equal(originalRoot, await db.MediaFiles.Where(x => x.Id == file.Id).Select(x => x.StorageRootId).SingleAsync(token));
            Assert.Equal(revision, await db.StorageRoots.Where(x => x.Id == parent.Id).Select(x => x.Revision).SingleAsync(token));
            Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
        }
    }

    [Fact]
    public async Task Drafts_are_retained_and_stale_no_op_relocation_is_rejected()
    {
        var token = TestContext.Current.CancellationToken; using var temp = new TempDirectory();
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context; var store = new StorageLocationStore(db);
        var root = await store.RegisterAsync(temp.Path, token); Assert.True(root.HasChanges);
        Assert.False((await store.RegisterAsync(temp.Path, token)).HasChanges);
        db.Add(new MediaLibrary { Name = "Draft" });
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.RegisterAsync(temp.Path, token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.RelocateFixtureAsync(root.Id, root.Revision, root.Path, token));
        Assert.True(db.HasPendingChanges); db.ChangeTracker.Clear();
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => store.RelocateFixtureAsync(root.Id, root.Revision - 1 == 0 ? root.Revision + 1 : root.Revision - 1, root.Path, token));
        Assert.False((await store.RelocateFixtureAsync(root.Id, root.Revision, root.Path, token)).HasChanges);
    }
}
