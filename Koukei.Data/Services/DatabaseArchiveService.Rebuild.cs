using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Data.Services;

internal sealed record DatabaseRebuildPreparation(string SourceDatabase, string ArchiveDirectory,
    string DestinationDirectory, Guid OriginId);

internal sealed partial class DatabaseArchiveService
{
    /// <summary>Run before background writers start. Publishes a fresh validated database, never switches or deletes the source.</summary>
    public async Task<DatabaseRebuildPreparation> PrepareRebuildAsync(string databasePath,
        IReadOnlyList<string> artworkDirectories, string archiveDirectory, string destinationDirectory,
        CancellationToken token = default)
    {
        var source = Path.GetFullPath(databasePath);
        var sourceDirectory = Path.GetDirectoryName(source)!;
        var destination = Path.GetFullPath(destinationDirectory);
        var archive = Path.GetFullPath(archiveDirectory);
        if (IsWithin(destination, sourceDirectory) || IsWithin(sourceDirectory, destination) ||
            IsWithin(destination, archive) || IsWithin(archive, destination))
            throw new ArgumentException("The new data directory must be separate from the source and archive.");
        if (Directory.Exists(destination) || File.Exists(destination))
            throw new IOException("Rebuild destination must not already exist.");
        token.ThrowIfCancellationRequested();
        await CreateAsync(source, artworkDirectories, archive, token);
        // Preparation does not import old records or identities. Its archive remains usable
        // with the matching old application even if initialization of the new schema fails.
        var staging = destination + ".incomplete-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(staging);
        Directory.CreateDirectory(Path.Combine(staging, "Assets"));
        var freshDatabase = Path.Combine(staging, KoukeiDataOptions.DefaultDatabaseFileName);
        var connectionString = new SqliteConnectionStringBuilder
        { DataSource = freshDatabase, ForeignKeys = true, Pooling = false }.ToString();
        Guid origin;
        await using (var context = new KoukeiDbContext(new DbContextOptionsBuilder<KoukeiDbContext>()
            .UseSqlite(connectionString).Options))
        {
            var initializer = new KoukeiDatabaseInitializer(context, new() { DatabasePath = freshDatabase });
            await initializer.EnsureReadyAsync(token);
            if (!(await initializer.VerifySchemaAsync(token)).IsValid)
                throw new InvalidDataException("The rebuilt database schema failed validation.");
            origin = await context.DatabaseIdentities.Select(identity => identity.OriginId).SingleAsync(token);
            if (origin == Guid.Empty) throw new InvalidDataException("The rebuilt database has no identity.");
            if (await context.MediaItems.AnyAsync(token) || await context.MediaFiles.AnyAsync(token))
                throw new InvalidDataException("A fresh database must not contain old media records.");
            await context.Database.ExecuteSqlRawAsync("PRAGMA wal_checkpoint(TRUNCATE);", token);
        }
        await using (var inspection = new SqliteConnection(connectionString))
        {
            await inspection.OpenAsync(token);
            await VerifyAsync(inspection, token);
        }
        var preparation = new DatabaseRebuildPreparation(source, archive, destination, origin);
        await File.WriteAllTextAsync(Path.Combine(staging, "rebuild-preparation.json"),
            JsonSerializer.Serialize(preparation, new JsonSerializerOptions { WriteIndented = true }), token);
        token.ThrowIfCancellationRequested();
        await PublishDirectoryAsync(staging, destination, token);
        return preparation;
    }
}
