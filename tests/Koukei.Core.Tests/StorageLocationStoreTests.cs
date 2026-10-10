using Koukei.Core.Tests.Infrastructure;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace Koukei.Core.Tests;

public sealed class StorageLocationStoreTests
{
    [Fact]
    public async Task Pending_path_edits_cannot_be_discarded_by_another_operation()
    {
        using var temp = new TempDirectory();
        await using var database = await TestDatabase.CreateAsync();
        var db = database.Context;
        var file = new MediaFile { Path = temp.GetPath("original.mkv") };
        db.Add(file); await db.SaveChangesAsync();
        file.Path = temp.GetPath("edited.mkv");
        Assert.False(db.ChangeTracker.HasChanges()); Assert.True(db.HasPendingChanges);
        await Assert.ThrowsAsync<InvalidOperationException>(() => new StorageLocationStore(db).RegisterAsync(temp.Path, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => new DerivedCacheSourceStore(db).ResolveFileAsync(file.Path));
        Assert.Equal(temp.GetPath("edited.mkv"), file.Path);
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        Assert.Equal(temp.GetPath("edited.mkv"), (await db.MediaFiles.SingleAsync()).Path);
    }

    [Fact]
    public async Task Registering_a_folder_rebases_its_files_without_moving_files_or_changing_identity()
    {
        using var temp = new TempDirectory();
        await using var database = await TestDatabase.CreateAsync();
        var db = database.Context;
        var path = temp.GetPath(Path.Combine("作品🎵", "film.mkv"));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!); await File.WriteAllTextAsync(path, "unchanged");
        var inside = new MediaFile { Path = path }; var outside = new MediaFile { Path = temp.GetPath("outside.mkv") };
        db.AddRange(inside, outside); await db.SaveChangesAsync();
        var oldRoot = inside.StorageRootId;
        var store = new StorageLocationStore(db);
        var root = await store.RegisterAsync(Path.GetDirectoryName(path)!, default);
        Assert.Equal(1, root.FileCount);
        var saved = await db.MediaFiles.AsNoTracking().SingleAsync(file => file.Id == inside.Id);
        Assert.Equal(root.Id, saved.StorageRootId); Assert.Equal("film.mkv", saved.RelativePath);
        Assert.Equal(path, saved.Path); Assert.Equal(inside.ContentRevision, saved.ContentRevision);
        Assert.Equal(oldRoot, (await db.MediaFiles.AsNoTracking().SingleAsync(file => file.Id == outside.Id)).StorageRootId);
        Assert.Equal("unchanged", await File.ReadAllTextAsync(path));
        Assert.Equal(root.Id, (await store.RegisterAsync(root.Path, default)).Id);
    }

    [Fact]
    public async Task Locations_holding_only_derived_cache_files_are_hidden_and_cache_files_are_not_counted()
    {
        using var temp = new TempDirectory();
        await using var database = await TestDatabase.CreateAsync();
        var db = database.Context; var store = new StorageLocationStore(db);
        var cache = temp.GetPath("Cache");
        var media = await store.RegisterAsync(temp.GetPath("media"), default);
        var empty = await store.RegisterAsync(temp.GetPath("empty"), default);
        var drive = Path.GetPathRoot(temp.Path)!;
        // A thumbnail outside every registered folder lands in an implicit drive-root location.
        db.AddRange(
            new MediaFile { Path = Path.Combine(temp.Path, "media", "film.mkv") },
            new MediaFile { Path = Path.Combine(temp.Path, "media", "Cache", "nested.png") },
            new MediaFile { Path = Path.Combine(cache, "MediaThumbnails", "thumb.png") });
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        Assert.Contains(await store.ReadAsync(null, null, 60, default), row => row.Path == drive);

        var rows = await store.ReadAsync(null, null, 60, default, cache);
        Assert.DoesNotContain(rows, row => row.Path == drive);
        Assert.Equal(2, rows.Single(row => row.Id == media.Id).FileCount);
        Assert.Equal(0, rows.Single(row => row.Id == empty.Id).FileCount);
    }

    [Fact]
    public async Task Relocation_conflict_rolls_back_and_preserves_the_request_for_retry()
    {
        using var temp = new TempDirectory();
        await using var database = await TestDatabase.CreateAsync();
        var db = database.Context; var store = new StorageLocationStore(db);
        var root = await store.RegisterAsync(temp.GetPath("original"), default);
        var other = await store.RegisterAsync(temp.GetPath("other"), default);
        await Assert.ThrowsAsync<DbUpdateException>(() => store.RelocateFixtureAsync(root.Id, root.Revision, other.Path, default));
        Assert.Equal(root.Path, (await db.StorageRoots.AsNoTracking().SingleAsync(x => x.Id == root.Id)).Path);
        var moved = await store.RelocateFixtureAsync(root.Id, root.Revision, temp.GetPath("relocated"), default);
        Assert.Equal(root.Revision + 1, moved.Revision);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => store.RelocateFixtureAsync(root.Id, root.Revision, root.Path, default));
        Assert.Empty(db.ChangeTracker.Entries());
    }

    [Fact]
    public async Task Physical_path_collision_rolls_back_library_locations_and_revisions()
    {
        using var temp = new TempDirectory();
        await using var database = await TestDatabase.CreateAsync();
        var db = database.Context; var store = new StorageLocationStore(db);
        var source = temp.GetPath("source"); var target = temp.GetPath("target");
        var root = await store.RegisterAsync(source, default);
        var library = new MediaLibrary { Name = "Library" };
        var scan = new MediaLibraryRoot { MediaLibrary = library, Path = source };
        var file = new MediaFile { Path = Path.Combine(source, "film.mkv"), Discovery = new FileDiscoveryState { Root = scan, Library = library } };
        db.AddRange(file, new MediaFile { Path = Path.Combine(target, "film.mkv") });
        await db.SaveChangesAsync(); var revision = library.Revision;
        await Assert.ThrowsAsync<DbUpdateException>(() => store.RelocateFixtureAsync(root.Id, root.Revision, target, default));
        Assert.Equal(source, (await db.MediaLibraryRoots.SingleAsync()).Path);
        Assert.Equal(revision, (await db.MediaLibraries.SingleAsync()).Revision);
        Assert.Equal(root.Path, (await db.StorageRoots.SingleAsync(value => value.Id == root.Id)).Path);
        Assert.Equal(Path.Combine(source, "film.mkv"), (await db.MediaFiles.SingleAsync(value => value.Id == file.Id)).Path);
    }

    [Fact]
    public async Task Exact_and_batch_lookups_use_both_index_columns_and_preserve_unicode_and_literal_characters()
    {
        using var temp = new TempDirectory();
        await using var database = await TestDatabase.CreateAsync();
        var db = database.Context;
        var first = new MediaFile { Path = temp.GetPath("🎵_100%_中文.mkv") };
        var second = new MediaFile { Path = temp.GetPath("🎵_100x_中文.mkv") };
        db.AddRange(first, second); await db.SaveChangesAsync();
        Assert.Equal([first.Id], await FileLocationLookup.Match(db, [first.Path, first.Path, temp.GetPath("missing")]).ToArrayAsync());
        Assert.Empty(await FileLocationLookup.Match(db, []).ToArrayAsync());
        Assert.Equal(2, await FileLocationLookup.Files(db, [first.Path, second.Path]).CountAsync());
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = "EXPLAIN QUERY PLAN " + FileLocationLookup.Sql.Replace("{0}", "$paths");
        var parameter = command.CreateParameter(); parameter.ParameterName = "$paths";
        parameter.Value = JsonSerializer.Serialize(new[] { PathNormalizer.Normalize(first.Path) }); command.Parameters.Add(parameter);
        var plan = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync()) plan.Add(reader.GetString(3));
        Assert.Contains(plan, line => line.Contains("SEARCH f USING INDEX IX_MediaFiles_StorageRootId_NormalizedRelativePath (StorageRootId=? AND NormalizedRelativePath=?)", StringComparison.Ordinal));
        Assert.DoesNotContain(plan, line => line.StartsWith("SCAN f", StringComparison.Ordinal));
    }

    [Fact]
    public async Task All_version_lookup_has_an_unfiltered_owner_index()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var command = database.Context.Database.GetDbConnection().CreateCommand();
        command.CommandText = "EXPLAIN QUERY PLAN SELECT v.Id FROM MediaVersions v WHERE v.ItemId = '10000000-0000-0000-0000-000000000001' ORDER BY v.Id";
        var plan = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync()) plan.Add(reader.GetString(3));
        Assert.Contains(plan, line => line.Contains("IX_MediaVersions_ItemId_Id (ItemId=?)", StringComparison.Ordinal));
        Assert.DoesNotContain(plan, line => line.StartsWith("SCAN v", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Relocation_updates_nested_roots_and_library_scan_locations_in_the_same_transaction()
    {
        using var temp = new TempDirectory();
        await using var database = await TestDatabase.CreateAsync();
        var db = database.Context; var store = new StorageLocationStore(db);
        var sourcePath = temp.GetPath("source");
        var parent = await store.RegisterAsync(sourcePath, default);
        var nested = await store.RegisterAsync(Path.Combine(sourcePath, "nested"), default);
        var library = new MediaLibrary { Name = "Library" };
        var scanRoot = new MediaLibraryRoot { MediaLibrary = library, Path = sourcePath };
        var file = new MediaFile { Path = Path.Combine(sourcePath, "nested", "film.mkv"), Discovery = new FileDiscoveryState { Root = scanRoot, Library = library } };
        db.Add(file); await db.SaveChangesAsync();
        var revision = library.Revision;
        var destination = temp.GetPath("destination");
        await store.RelocateFixtureAsync(parent.Id, parent.Revision, destination, default);
        var saved = await db.MediaFiles.AsNoTracking().SingleAsync();
        Assert.Equal(file.Id, saved.Id); Assert.Equal(nested.Id, saved.StorageRootId);
        Assert.Equal(Path.Combine(destination, "nested", "film.mkv"), saved.Path);
        Assert.Equal(destination, (await db.MediaLibraryRoots.SingleAsync()).Path);
        Assert.Equal(revision + 1, (await db.MediaLibraries.SingleAsync()).Revision);
        Assert.Equal(nested.Revision + 1, (await db.StorageRoots.SingleAsync(root => root.Id == nested.Id)).Revision);
    }
}
