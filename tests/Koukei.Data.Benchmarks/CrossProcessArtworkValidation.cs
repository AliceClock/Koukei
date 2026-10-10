using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Koukei.Data;
using Koukei.Data.Dtos;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

internal static class CrossProcessArtworkValidation
{
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jZAAAAABJRU5ErkJggg==");

    public static async Task<int> RunAsync(string[] args)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token = deadline.Token;
        if (args[0] == "--artwork-writer")
        {
            if (args.Length != 4 || await File.ReadAllTextAsync(Path.Combine(args[1], "owner"), token) != args[3])
                throw new ArgumentException("Invalid isolated worker arguments.");
            var root = args[1];
            await using var db = Context(root, new PauseAfterSave(root));
            var path = await PublishAsync(root, Png, token);
            var workerRevision = await db.MediaItems.Where(x => x.Id == Guid.Parse(args[2])).Select(x => x.Revision).SingleAsync(token);
            await new MetadataStore(db).ApplyItemMetadataAsync(Update(Guid.Parse(args[2]), workerRevision, path, "Interrupted"), token);
            throw new InvalidOperationException("Worker passed the pre-commit pause unexpectedly.");
        }
        if (args.Length > 2) throw new ArgumentException("Only an output directory may be supplied.");
        var run = Path.Combine(Path.GetFullPath(args.ElementAtOrDefault(1) ?? ".benchmark/artwork-interruption"),
            DateTime.UtcNow.ToString("yyyyMMddTHHmmss") + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(run);
        var owner = Guid.NewGuid().ToString("N");
        await File.WriteAllTextAsync(Path.Combine(run, "owner"), owner, token);
        var originalBytes = Png.Concat(new byte[] { 0x0a }).ToArray();
        var originalPath = await PublishAsync(run, originalBytes, token);
        var sentinel = Path.Combine(run, "original-media.mkv");
        await File.WriteAllTextAsync(sentinel, "External media must remain untouched", token);
        var movie = new Movie { Name = "Original" };
        long revision;
        string before;
        await using (var db = Context(run))
        {
            await db.Database.MigrateAsync(token);
            await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;", token);
            db.Add(movie); await db.SaveChangesAsync(token);
            await new MetadataStore(db).ApplyItemMetadataAsync(Update(movie.Id, movie.Revision, originalPath, "Original"), token);
            revision = await db.MediaItems.Where(x => x.Id == movie.Id).Select(x => x.Revision).SingleAsync(token);
            before = await SnapshotAsync(db, token);
        }
        using var worker = Start(run, movie.Id, owner);
        try
        {
            var ready = Path.Combine(run, "uncommitted");
            while (!File.Exists(ready))
            {
                if (worker.HasExited) throw new InvalidOperationException("Worker exited before the uncommitted checkpoint.");
                await Task.Delay(25, token);
            }
            Require(!worker.HasExited, "Worker must still hold the transaction.");
            var newPath = AssetPath(run, Png);
            Require(File.Exists(newPath), "Prepared image was not physically published.");
            worker.Kill(entireProcessTree: true);
            await worker.WaitForExitAsync(token);
            await using var reopened = Context(run);
            Require(before == await SnapshotAsync(reopened, token), "Terminated save changed metadata or artwork references.");
            Require(File.Exists(originalPath) && (await File.ReadAllBytesAsync(originalPath, token)).SequenceEqual(originalBytes), "Original image changed.");
            Require((await new ArtworkMaintenanceService(reopened).CollectAsync(token)).OrphanFiles == 0 && File.Exists(newPath),
                "Recent orphan bypassed the grace period.");
            File.SetCreationTimeUtc(newPath, DateTime.UtcNow.AddDays(-8));
            File.SetLastWriteTimeUtc(newPath, DateTime.UtcNow.AddDays(-8));
            var cleanup = await new ArtworkMaintenanceService(reopened).CollectAsync(token);
            Require(cleanup.OrphanFiles == 1 && !File.Exists(newPath) && File.Exists(originalPath), "Orphan recovery removed the wrong image.");
            Require(before == await SnapshotAsync(reopened, token), "Orphan cleanup changed committed metadata.");
            Require(await File.ReadAllTextAsync(sentinel, token) == "External media must remain untouched", "External media changed.");
            // The exact request can be retried after publication and process recovery.
            newPath = await PublishAsync(run, Png, token);
            await new MetadataStore(reopened).ApplyItemMetadataAsync(Update(movie.Id, revision, newPath, "Retried"), token);
            Require(await reopened.MediaItems.Where(x => x.Id == movie.Id).Select(x => x.Name).SingleAsync(token) == "Retried", "Retry failed.");
            Require(await reopened.MediaItems.Where(x => x.Id == movie.Id).Select(x => x.Revision).SingleAsync(token) == revision + 1, "Retry revision is incorrect.");
            Require(await reopened.MediaArtwork.Select(x => x.Asset.ContentHash).SingleAsync(token) == Hash(Png), "Retry image reference is incorrect.");
            var afterRetryCleanup = await new ArtworkMaintenanceService(reopened).CollectAsync(token);
            Require(afterRetryCleanup.Removed == 0 && afterRetryCleanup.OrphanFiles == 0,
                "Retry cleanup bypassed the grace period or removed a referenced image.");
            Require(File.Exists(originalPath) && File.Exists(newPath), "Retry deleted a protected image.");
            var schema = await KoukeiSchemaVerifier.VerifySqliteAsync(Path.Combine(run, "validation.db"), token);
            Require(schema.IsValid, "Schema verification failed.");
            await reopened.Database.OpenConnectionAsync(token);
            await using var command = reopened.Database.GetDbConnection().CreateCommand();
            command.CommandText = "PRAGMA integrity_check";
            Require((string?)await command.ExecuteScalarAsync(token) == "ok", "Integrity check failed.");
            command.CommandText = "PRAGMA foreign_key_check";
            await using (var reader = await command.ExecuteReaderAsync(token))
                Require(!await reader.ReadAsync(token), "Foreign key check failed.");
            var report = new { Passed = true, UncommittedProcessTermination = true,
                SnapshotUnchanged = true, GracePeriodPreserved = true, OrphansRemoved = cleanup.OrphanFiles,
                RetryCommitted = true, OriginalImagePreserved = true, ExternalMediaPreserved = true,
                SchemaValid = true, IntegrityCheck = "ok", ForeignKeyViolations = 0, Run = run,
                Scope = "One isolated media save in a terminated child process. Fixture publication uses an atomic rename; MetadataStore preparation, asset registration, transaction, and maintenance are production paths. No provider download, image decoding, backup switch, power loss or scale pressure was tested." };
            await File.WriteAllTextAsync(Path.Combine(run, "results.json"), JsonSerializer.Serialize(report,
                new JsonSerializerOptions { WriteIndented = true }), token);
            Console.WriteLine(JsonSerializer.Serialize(report));
            return 0;
        }
        finally
        {
            if (!worker.HasExited) { worker.Kill(entireProcessTree: true); await worker.WaitForExitAsync(); }
        }
    }

    private static KoukeiDbContext Context(string root, SaveChangesInterceptor? interceptor = null)
    {
        var options = new DbContextOptionsBuilder<KoukeiDbContext>().UseSqlite(new SqliteConnectionStringBuilder
        { DataSource = Path.Combine(root, "validation.db"), ForeignKeys = true, DefaultTimeout = 15 }.ToString());
        if (interceptor is not null) options.AddInterceptors(interceptor);
        return new(options.Options);
    }
    private static MetadataItemUpdate Update(Guid id, long revision, string path, string name) => new()
    {
        ItemId = id, ExpectedRevision = revision, Name = MetadataValue<string?>.From(name),
        ImagesToUpsert = [new(LinkedImageType.Primary, 0, path, MetadataImageSourceKind.User,
            Width: 1, Height: 1, IsUserSelected: true, ContentType: "image/png")]
    };
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    private static string AssetPath(string root, byte[] bytes) => Path.Combine(root, "Assets", "Images", Hash(bytes) + ".png");
    private static async Task<string> PublishAsync(string root, byte[] bytes, CancellationToken token)
    {
        var path = AssetPath(root, bytes);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".tmp";
        await File.WriteAllBytesAsync(temporary, bytes, token);
        File.Move(temporary, path);
        return path;
    }
    private static async Task<string> SnapshotAsync(KoukeiDbContext db, CancellationToken token) => JsonSerializer.Serialize(new
    {
        Items = await db.MediaItems.IgnoreAutoIncludes().AsNoTracking().Select(x => new { x.Id, x.Name, x.Revision, x.DateLastSaved, x.DateLastRefreshed, x.MetadataStatus }).ToListAsync(token),
        Assets = await db.ArtworkAssets.AsNoTracking().OrderBy(x => x.Id).Select(x => new { x.Id, x.ContentHash, x.RelativePath, x.FileSize, x.UnreferencedSince }).ToListAsync(token),
        Images = await db.MediaArtwork.AsNoTracking().OrderBy(x => x.Id).Select(x => new { x.Id, x.ItemId, x.AssetId, x.ImageType, x.ImageIndex, x.IsUserSelected }).ToListAsync(token)
    });
    private static Process Start(string root, Guid id, string owner)
    {
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("Missing executable.");
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
        foreach (var value in new[] { "--artwork-writer", root, id.ToString(), owner }) start.ArgumentList.Add(value);
        return Process.Start(start) ?? throw new InvalidOperationException("Cannot start isolated worker.");
    }
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private sealed class PauseAfterSave(string root) : SaveChangesInterceptor
    {
        public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result,
            CancellationToken cancellationToken = default)
        {
            await File.WriteAllTextAsync(Path.Combine(root, "uncommitted"), "SQL completed before commit", cancellationToken);
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return result;
        }
    }
}
