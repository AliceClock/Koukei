using System.Text.Json;
using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Services;
using Koukei.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;

namespace Koukei.Core.Tests;

public sealed class DatabaseArchiveTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Legacy_artwork_is_archived_by_reference_without_copying_neighboring_media(bool missing)
    {
        using var temp = new TempDirectory();
        var database = temp.GetPath("legacy.db");
        var image = temp.GetPath("external/portrait.jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(image)!);
        if (!missing) await File.WriteAllBytesAsync(image, [1, 2, 3]);
        await File.WriteAllBytesAsync(temp.GetPath("external/original.mkv"), [4, 5, 6]);
        await using (var connection = new SqliteConnection($"Data Source={database};Pooling=False"))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE MediaFiles (Id TEXT PRIMARY KEY, Path TEXT); CREATE TABLE LinkedImages (MediaFileId TEXT REFERENCES MediaFiles(Id)); INSERT INTO MediaFiles VALUES ('image', $path); INSERT INTO LinkedImages VALUES ('image');";
            command.Parameters.AddWithValue("$path", image); await command.ExecuteNonQueryAsync();
        }
        var archive = temp.GetPath("archive");
        var operation = new DatabaseArchiveService().CreateAsync(database, [], archive);
        if (missing)
        {
            await Assert.ThrowsAsync<FileNotFoundException>(() => operation);
            Assert.False(Directory.Exists(archive));
            Assert.True(File.Exists(database));
            return;
        }
        await operation;
        using var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(archive, "manifest.json")));
        var entry = Assert.Single(manifest.RootElement.GetProperty("Files").EnumerateArray(),
            value => value.GetProperty("OriginalPath").GetString() == Path.GetFullPath(image));
        Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(Path.Combine(archive, entry.GetProperty("Path").GetString()!)));
        Assert.Equal(2, manifest.RootElement.GetProperty("Files").GetArrayLength());
        Assert.True(File.Exists(temp.GetPath("external/original.mkv")));
    }

    [Fact]
    public async Task Archive_and_asset_collection_wait_on_the_same_filesystem_lease_and_cancel_without_changes()
    {
        using var temp = new TempDirectory(); var database = temp.GetPath("live.db");
        await SqliteTestDatabase.EnsureReadyAsync(database);
        await using var db = SqliteTestDatabase.CreateContext(database);
        var store = new ArtworkAssetStore(db);
        var file = store.ResolvePath("Images/old.png"); Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await File.WriteAllBytesAsync(file, [1, 2, 3]);
        using (var prepared = await store.PrepareAsync(file, "image/png", null, null))
        { await store.ResolveAsync(prepared); await db.SaveChangesAsync(); }
        var unreferencedSince = DateTimeOffset.UtcNow.AddDays(-8);
        await db.ArtworkAssets.ExecuteUpdateAsync(update => update.SetProperty(asset => asset.UnreferencedSince, unreferencedSince));
        db.ChangeTracker.Clear();
        using (var owner = new FileStream(temp.GetPath(AssetLifecycleLease.FileName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            using var cancellation = new CancellationTokenSource();
            var archive = new DatabaseArchiveService().CreateAsync(database, [store.Root], temp.GetPath("blocked"), cancellation.Token);
            var collection = new ArtworkMaintenanceService(db).CollectAsync(cancellation.Token);
            Assert.False(archive.IsCompleted); Assert.False(collection.IsCompleted);
            Assert.False(Directory.Exists(temp.GetPath("blocked")));
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => archive);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => collection);
            Assert.True(File.Exists(file)); Assert.Single(await db.ArtworkAssets.AsNoTracking().ToArrayAsync());
        }
        var completed = temp.GetPath("completed");
        await new DatabaseArchiveService().CreateAsync(database, [store.Root], completed);
        Assert.True(File.Exists(Path.Combine(completed, "artwork", "0", "Images", "old.png")));
        Assert.Equal(1, (await new ArtworkMaintenanceService(db).CollectAsync()).Removed);
        Assert.False(File.Exists(file));
        Assert.True(File.Exists(Path.Combine(completed, "artwork", "0", "Images", "old.png")));
    }

    [Theory]
    [InlineData("valid")]
    [InlineData("missing")]
    [InlineData("damaged")]
    [InlineData("omitted")]
    public async Task Referenced_assets_must_be_present_and_match_the_snapshot_before_archive_publication(string condition)
    {
        using var temp = new TempDirectory(); var database = temp.GetPath("live.db");
        await SqliteTestDatabase.EnsureReadyAsync(database);
        await using var db = SqliteTestDatabase.CreateContext(database);
        var store = new ArtworkAssetStore(db);
        var file = store.ResolvePath("Images/person.png"); Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await File.WriteAllBytesAsync(file, [1, 2, 3]);
        using (var prepared = await store.PrepareAsync(file, "image/png", null, null))
        {
            var asset = await store.ResolveAsync(prepared);
            db.Add(new PersonArtwork { Person = new Person { Name = "Person" }, Asset = asset });
            await db.SaveChangesAsync();
        }
        if (condition == "missing") File.Delete(file);
        if (condition == "damaged") await File.WriteAllBytesAsync(file, [3, 2, 1]);
        var destination = temp.GetPath("archive");
        var task = new DatabaseArchiveService().CreateAsync(database, condition == "omitted" ? [] : [store.Root], destination);
        if (condition == "valid")
        {
            await task;
            Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(Path.Combine(destination, "artwork", "0", "Images", "person.png")));
        }
        else
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => task);
            Assert.False(Directory.Exists(destination));
            Assert.Single(Directory.EnumerateDirectories(Path.GetDirectoryName(database)!, "archive.incomplete-*"));
        }
        Assert.Single(await db.PersonArtwork.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task Archive_includes_committed_wal_and_artwork_without_moving_sources()
    {
        using var directory = new TempDirectory();
        var database = directory.GetPath("live.db");
        await using var live = new SqliteConnection($"Data Source={database};Pooling=False");
        await live.OpenAsync();
        await using var command = live.CreateCommand();
        command.CommandText = "PRAGMA journal_mode=WAL; CREATE TABLE Items (Id INTEGER PRIMARY KEY, Name TEXT); INSERT INTO Items VALUES (1, 'Saved');";
        await command.ExecuteNonQueryAsync();
        var artwork = directory.GetPath("Assets");
        Directory.CreateDirectory(artwork);
        await File.WriteAllBytesAsync(Path.Combine(artwork, "image.bin"), [1, 2, 3, 4]);
        var archive = directory.GetPath("Archive");
        await new DatabaseArchiveService().CreateAsync(database, [artwork], archive);
        await using var restored = new SqliteConnection($"Data Source={Path.Combine(archive, "koukei.db")};Pooling=False");
        await restored.OpenAsync();
        await using var read = restored.CreateCommand();
        read.CommandText = "SELECT Name FROM Items WHERE Id=1";
        Assert.Equal("Saved", await read.ExecuteScalarAsync());
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, await File.ReadAllBytesAsync(Path.Combine(archive, "artwork", "0", "image.bin")));
        Assert.True(File.Exists(database));
        Assert.True(File.Exists(Path.Combine(artwork, "image.bin")));
        using var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(archive, "manifest.json")));
        Assert.Equal(2, manifest.RootElement.GetProperty("Files").GetArrayLength());
        await Assert.ThrowsAsync<IOException>(() => new DatabaseArchiveService().CreateAsync(database, [artwork], archive));
    }

    [Fact]
    public async Task Failed_integrity_check_never_publishes_a_completed_archive()
    {
        using var directory = new TempDirectory();
        var database = directory.GetPath("broken.db");
        await using var live = new SqliteConnection($"Data Source={database};Pooling=False");
        await live.OpenAsync();
        await using var command = live.CreateCommand();
        command.CommandText = "PRAGMA foreign_keys=OFF; CREATE TABLE Parent (Id INTEGER PRIMARY KEY); CREATE TABLE Child (ParentId INTEGER REFERENCES Parent(Id)); INSERT INTO Child VALUES (99);";
        await command.ExecuteNonQueryAsync();
        var archive = directory.GetPath("Archive");
        await Assert.ThrowsAsync<InvalidDataException>(() => new DatabaseArchiveService().CreateAsync(database, [], archive));
        Assert.False(Directory.Exists(archive));
        Assert.True(File.Exists(database));
    }
}
