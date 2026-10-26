using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Entities;
using Koukei.Data.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class DatabaseRestoreTests
{
    [Fact]
    public async Task Restore_preserves_identity_and_resolves_artwork_from_the_new_directory()
    {
        using var temp = new TempDirectory();
        var (database, archive, personId, origin) = await SeedAsync(temp);
        var destination = temp.GetPath("restored");
        var service = new DatabaseArchiveService();
        Assert.Equal(destination, await service.RestoreAsync(archive, destination));
        await using var restored = SqliteTestDatabase.CreateContext(Path.Combine(destination, "koukei.db"));
        Assert.Equal(origin, (await restored.DatabaseIdentities.SingleAsync()).OriginId);
        var person = await new MediaCreditsService(restored).GetAsync(true, personId);
        Assert.NotNull(person);
        Assert.Equal(Path.Combine(destination, "Assets", "Images", "portrait.png"), person.ImagePath);
        Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(person.ImagePath!));
        Assert.Equal("historical", await File.ReadAllTextAsync(Path.Combine(destination, "AdditionalArtwork", "0", "old.txt")));
        Assert.True(File.Exists(database)); Assert.True(File.Exists(Path.Combine(archive, "manifest.json")));
        await Assert.ThrowsAsync<IOException>(() => service.RestoreAsync(archive, destination));
    }

    [Theory]
    [InlineData("traversal")]
    [InlineData("duplicate")]
    [InlineData("version")]
    [InlineData("checksum")]
    [InlineData("size")]
    [InlineData("omitted-asset")]
    [InlineData("schema")]
    [InlineData("null-origin")]
    [InlineData("null-root")]
    public async Task Invalid_archive_never_publishes_a_restore_or_modifies_existing_data(string failure)
    {
        using var temp = new TempDirectory();
        var (database, archive, personId, _) = await SeedAsync(temp);
        var manifestPath = Path.Combine(archive, "manifest.json");
        var manifest = JsonNode.Parse(await File.ReadAllTextAsync(manifestPath))!.AsObject();
        var files = manifest["Files"]!.AsArray();
        var entry = files[0]!;
        switch (failure)
        {
            case "traversal": entry["Path"] = "../outside.txt"; break;
            case "duplicate": files.Add(entry.DeepClone()); break;
            case "version": manifest["FormatVersion"] = 99; break;
            case "null-origin": manifest["OriginalDatabasePath"] = null; break;
            case "null-root": manifest["OriginalArtworkDirectories"]!.AsArray()[0] = null; break;
            case "checksum": entry["Sha256"] = new string('0', 64); break;
            case "size": entry["Length"] = 1; break;
            case "omitted-asset": files.RemoveAt(files.Count - 1); break;
            case "schema":
                var archivedDatabase = Path.Combine(archive, "koukei.db");
                await using (var connection = new SqliteConnection($"Data Source={archivedDatabase};Pooling=False"))
                {
                    await connection.OpenAsync(); await using var command = connection.CreateCommand();
                    command.CommandText = "DROP INDEX IX_MetadataRefreshJobs_Status_CompletedAt_Id";
                    await command.ExecuteNonQueryAsync();
                }
                entry["Length"] = new FileInfo(archivedDatabase).Length;
                entry["Sha256"] = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(archivedDatabase)));
                break;
        }
        await File.WriteAllTextAsync(manifestPath, manifest.ToJsonString());
        var sentinel = temp.GetPath("outside.txt"); await File.WriteAllTextAsync(sentinel, "untouched");
        var destination = temp.GetPath("restored");
        await Assert.ThrowsAsync<InvalidDataException>(() => new DatabaseArchiveService().RestoreAsync(archive, destination));
        Assert.False(Directory.Exists(destination)); Assert.Equal("untouched", await File.ReadAllTextAsync(sentinel));
        await using var original = SqliteTestDatabase.CreateContext(database);
        Assert.True(await original.People.AnyAsync(person => person.Id == personId));
    }

    [Fact]
    public async Task Pre_classification_archive_is_rejected_and_the_archive_bytes_are_preserved()
    {
        using var temp = new TempDirectory();
        var (_, archive, _, _) = await SeedAsync(temp);
        var archivedDatabase = Path.Combine(archive, "koukei.db");
        await using (var connection = new SqliteConnection($"Data Source={archivedDatabase};Pooling=False"))
        {
            await connection.OpenAsync(); Koukei.Data.SqliteQueryFunctions.Register(connection);
            await using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM __EFMigrationsHistory WHERE MigrationId=$baseline";
            command.Parameters.AddWithValue("$baseline", Koukei.Data.DatabaseSchemaCompatibility.Baseline);
            await command.ExecuteNonQueryAsync();
        }
        var before = await File.ReadAllBytesAsync(archivedDatabase);
        var manifestPath = Path.Combine(archive, "manifest.json");
        var manifest = JsonNode.Parse(await File.ReadAllTextAsync(manifestPath))!.AsObject();
        var entry = manifest["Files"]!.AsArray().Single(e => e!["Path"]!.GetValue<string>() == "koukei.db")!;
        entry["Length"] = before.Length; entry["Sha256"] = Convert.ToHexString(SHA256.HashData(before));
        await File.WriteAllTextAsync(manifestPath, manifest.ToJsonString());
        var destination = temp.GetPath("restored-old");
        await Assert.ThrowsAsync<Koukei.Data.DatabaseRebuildRequiredException>(() => new DatabaseArchiveService().RestoreAsync(archive, destination));
        Assert.False(Directory.Exists(destination));
        Assert.Equal(before, await File.ReadAllBytesAsync(archivedDatabase));
    }

    [Fact]
    public async Task Canceled_restore_does_not_create_a_destination()
    {
        using var temp = new TempDirectory();
        var (_, archive, _, _) = await SeedAsync(temp);
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new DatabaseArchiveService()
            .RestoreAsync(archive, temp.GetPath("restored"), cancellation.Token));
        Assert.False(Directory.Exists(temp.GetPath("restored")));
    }

    private static async Task<(string Database, string Archive, Guid Person, Guid Origin)> SeedAsync(TempDirectory temp)
    {
        var database = temp.GetPath("live.db"); await SqliteTestDatabase.EnsureReadyAsync(database);
        await using var db = SqliteTestDatabase.CreateContext(database);
        var store = new ArtworkAssetStore(db);
        var image = store.ResolvePath("Images/portrait.png"); Directory.CreateDirectory(Path.GetDirectoryName(image)!);
        await File.WriteAllBytesAsync(image, [1, 2, 3]);
        var person = new Person { Name = "Person" };
        using (var prepared = await store.PrepareAsync(image, "image/png", null, null))
        {
            db.Add(new PersonArtwork { Person = person, Asset = await store.ResolveAsync(prepared) });
            await db.SaveChangesAsync();
        }
        var extra = temp.GetPath("old-artwork"); Directory.CreateDirectory(extra);
        await File.WriteAllTextAsync(Path.Combine(extra, "old.txt"), "historical");
        var archive = temp.GetPath("archive");
        await new DatabaseArchiveService().CreateAsync(database, [extra, store.Root], archive);
        return (database, archive, person.Id, (await db.DatabaseIdentities.SingleAsync()).OriginId);
    }
}
