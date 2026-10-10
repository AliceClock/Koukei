using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class DatabaseRebuildTests
{
    [Theory]
    [InlineData("unchanged")]
    [InlineData("modified")]
    [InlineData("occupied")]
    [InlineData("damaged-archive")]
    public async Task In_place_rebuild_atomically_replaces_only_verified_offline_source(string condition)
    {
        using var temp = new TempDirectory();
        var source = temp.GetPath("old/koukei.db");
        Directory.CreateDirectory(Path.GetDirectoryName(source)!);
        await using (var old = new SqliteConnection($"Data Source={source};Pooling=False"))
        {
            await old.OpenAsync(); await using var create = old.CreateCommand();
            create.CommandText = "CREATE TABLE Legacy (Name TEXT); INSERT INTO Legacy VALUES ('Archived');";
            await create.ExecuteNonQueryAsync();
        }
        var history = temp.GetPath("old/koukei.legacy.db");
        await File.WriteAllTextAsync(history, "Keep historical backups");
        var service = new DatabaseArchiveService();
        var result = await service.PrepareRebuildAsync(source, [], temp.GetPath("archive"), temp.GetPath("fresh"));
        if (condition == "modified")
        {
            await using var old = new SqliteConnection($"Data Source={source};Pooling=False"); await old.OpenAsync();
            await using var update = old.CreateCommand(); update.CommandText = "INSERT INTO Legacy VALUES ('Changed')"; await update.ExecuteNonQueryAsync();
        }
        if (condition == "damaged-archive") await File.AppendAllTextAsync(temp.GetPath("archive/koukei.db"), "damage");
        var before = await File.ReadAllBytesAsync(source);
        using var occupied = condition == "occupied" ? new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite) : null;
        if (condition != "unchanged")
        {
            await Assert.ThrowsAnyAsync<Exception>(() => service.InstallPreparedInPlaceAsync(result));
            Assert.Equal(before, await File.ReadAllBytesAsync(source));
        }
        else
        {
            await service.InstallPreparedInPlaceAsync(result);
            Assert.True((await SqliteTestDatabase.VerifySchemaAsync(source)).IsValid);
            await using var fresh = SqliteTestDatabase.CreateContext(source);
            Assert.Equal(result.OriginId, await fresh.DatabaseIdentities.Select(identity => identity.OriginId).SingleAsync());
            Assert.Empty(await fresh.MediaItems.ToListAsync());
            Assert.False(File.Exists(temp.GetPath("fresh/koukei.db")));
        }
        Assert.Equal("Keep historical backups", await File.ReadAllTextAsync(history));
        Assert.True(File.Exists(temp.GetPath("archive/manifest.json")));
    }

    [Fact]
    public async Task Retirement_handles_a_closed_WAL_database_and_keeps_the_verified_archive()
    {
        using var temp = new TempDirectory(); var source = temp.GetPath("old/koukei.db");
        await SqliteTestDatabase.EnsureReadyAsync(source);
        await using (var old = SqliteTestDatabase.CreateContext(source))
        {
            old.Add(new Koukei.Data.Entities.Person { Name = "Saved in WAL" });
            await old.SaveChangesAsync();
        }
        var archives = new DatabaseArchiveService();
        var result = await archives.PrepareRebuildAsync(source, [temp.GetPath("old/Assets")], temp.GetPath("archive"), temp.GetPath("new"));
        Assert.Equal(Path.GetFullPath(source), await archives.RetirePreparedSourceAsync(temp.GetPath("new/koukei.db")));
        Assert.False(File.Exists(source));
        Assert.False(File.Exists(source + "-wal"));
        Assert.False(File.Exists(source + "-shm"));
        await using var archived = SqliteTestDatabase.CreateContext(temp.GetPath("archive/koukei.db"));
        Assert.Equal("Saved in WAL", (await archived.People.SingleAsync()).Name);
    }

    [Theory]
    [InlineData("unchanged")]
    [InlineData("modified")]
    [InlineData("damaged-archive")]
    [InlineData("occupied")]
    public async Task Retirement_requires_valid_archive_unchanged_source_and_exclusive_access(string condition)
    {
        using var temp = new TempDirectory();
        var source = temp.GetPath("old/koukei.db");
        Directory.CreateDirectory(Path.GetDirectoryName(source)!);
        await using (var old = new SqliteConnection($"Data Source={source};Pooling=False"))
        {
            await old.OpenAsync(); await using var create = old.CreateCommand();
            create.CommandText = "CREATE TABLE Legacy (Name TEXT); INSERT INTO Legacy VALUES ('Saved');";
            await create.ExecuteNonQueryAsync();
        }
        var original = temp.GetPath("old/original.mkv"); await File.WriteAllBytesAsync(original, [1, 2, 3]);
        var archives = new DatabaseArchiveService();
        var result = await archives.PrepareRebuildAsync(source, [], temp.GetPath("archive"), temp.GetPath("fresh"));
        if (condition == "modified")
        {
            await using var old = new SqliteConnection($"Data Source={source};Pooling=False"); await old.OpenAsync();
            await using var update = old.CreateCommand(); update.CommandText = "INSERT INTO Legacy VALUES ('Later write')"; await update.ExecuteNonQueryAsync();
        }
        if (condition == "damaged-archive") await File.AppendAllTextAsync(temp.GetPath("archive/koukei.db"), "damage");
        using var occupied = condition == "occupied" ? new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite) : null;
        var retire = archives.RetireSourceAsync(temp.GetPath("fresh/koukei.db"), result);
        if (condition == "unchanged")
        {
            await retire; Assert.False(File.Exists(source));
            Assert.True(File.Exists(temp.GetPath("archive/koukei.db")));
        }
        else
        {
            await Assert.ThrowsAnyAsync<Exception>(() => retire);
            Assert.True(File.Exists(source));
        }
        Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(original));
        Assert.True((await SqliteTestDatabase.VerifySchemaAsync(temp.GetPath("fresh/koukei.db"))).IsValid);
    }

    [Fact]
    public async Task Legacy_database_is_archived_and_fresh_schema_has_independent_identity_without_touching_sources()
    {
        using var temp = new TempDirectory();
        var source = temp.GetPath("old/koukei.db");
        Directory.CreateDirectory(Path.GetDirectoryName(source)!);
        var imageRoot = temp.GetPath("old/Pictures"); Directory.CreateDirectory(imageRoot);
        var picture = Path.Combine(imageRoot, "portrait.png"); await File.WriteAllBytesAsync(picture, [1, 2, 3]);
        var media = temp.GetPath("original.mkv"); await File.WriteAllBytesAsync(media, [4, 5, 6]);
        await using (var db = new SqliteConnection($"Data Source={source};Pooling=False"))
        {
            await db.OpenAsync();
            await using var command = db.CreateCommand();
            command.CommandText = "CREATE TABLE Legacy (Name TEXT); INSERT INTO Legacy VALUES ('Keep me');";
            await command.ExecuteNonQueryAsync();
        }
        var before = await File.ReadAllBytesAsync(source);
        var service = new DatabaseArchiveService();
        var result = await service.PrepareRebuildAsync(source, [imageRoot], temp.GetPath("archive"), temp.GetPath("fresh"));
        Assert.Equal(before, await File.ReadAllBytesAsync(source));
        Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(picture));
        Assert.Equal(new byte[] { 4, 5, 6 }, await File.ReadAllBytesAsync(media));
        Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(temp.GetPath("archive/artwork/0/portrait.png")));
        Assert.True(File.Exists(temp.GetPath("fresh/rebuild-preparation.json")));
        Assert.True((await SqliteTestDatabase.VerifySchemaAsync(temp.GetPath("fresh/koukei.db"))).IsValid);
        await using var fresh = SqliteTestDatabase.CreateContext(temp.GetPath("fresh/koukei.db"));
        Assert.Equal(result.OriginId, await fresh.DatabaseIdentities.Select(identity => identity.OriginId).SingleAsync());
        Assert.Empty(await fresh.MediaItems.ToListAsync());
        await using var archived = new SqliteConnection($"Data Source={temp.GetPath("archive/koukei.db")};Mode=ReadOnly;Pooling=False");
        await archived.OpenAsync();
        await using var read = archived.CreateCommand(); read.CommandText = "SELECT Name FROM Legacy";
        Assert.Equal("Keep me", await read.ExecuteScalarAsync());
        await Assert.ThrowsAsync<IOException>(() => service.PrepareRebuildAsync(source, [imageRoot], temp.GetPath("archive2"), result.DestinationDirectory));
        Assert.False(Directory.Exists(temp.GetPath("archive2")));
    }

    [Fact]
    public async Task Overlapping_destination_or_cancellation_does_not_archive_or_modify_source()
    {
        using var temp = new TempDirectory();
        var source = temp.GetPath("old/koukei.db");
        await SqliteTestDatabase.EnsureReadyAsync(source);
        var service = new DatabaseArchiveService();
        await Assert.ThrowsAsync<ArgumentException>(() => service.PrepareRebuildAsync(source, [], temp.GetPath("archive"), temp.GetPath("old/new")));
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.PrepareRebuildAsync(source, [], temp.GetPath("archive"), temp.GetPath("new"), cancellation.Token));
        Assert.False(Directory.Exists(temp.GetPath("archive")));
        Assert.False(Directory.Exists(temp.GetPath("new")));
        Assert.True((await SqliteTestDatabase.VerifySchemaAsync(source)).IsValid);
    }
}
