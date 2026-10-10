using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

internal static class CrossProcessRebuildValidation
{
    private static readonly string[] Stages = ["SnapshotCompleted", "ArchivePublished", "BeforeAtomicReplacement", "AfterAtomicReplacement"];
    public static async Task<int> RunAsync(string[] args)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var token = deadline.Token;
        if (args[0] == "--rebuild-worker")
        {
            if (args.Length != 4 || !Stages.Contains(args[2]) ||
                await File.ReadAllTextAsync(Path.Combine(args[1], "owner"), token) != args[3])
                throw new ArgumentException("Invalid isolated worker arguments.");
            var root = args[1]; var stage = args[2];
            using var subscription = DiagnosticListener.AllListeners.Subscribe(new Observer<DiagnosticListener>(listener =>
            {
                if (listener.Name == DatabaseArchiveService.DiagnosticListenerName)
                    listener.Subscribe(new Observer<KeyValuePair<string, object?>>(value =>
                    {
                        if (value.Key != stage) return;
                        File.WriteAllText(Path.Combine(root, "checkpoint"), stage);
                        Thread.Sleep(Timeout.Infinite);
                    }));
            }));
            var service = new DatabaseArchiveService();
            var preparation = await service.PrepareRebuildAsync(Path.Combine(root, "active", "koukei.db"),
                [Path.Combine(root, "active", "Assets")], Path.Combine(root, "archive"), Path.Combine(root, "fresh"), token);
            await service.InstallPreparedInPlaceAsync(preparation, token);
            throw new InvalidOperationException("Worker passed its interruption checkpoint.");
        }
        if (args.Length > 2) throw new ArgumentException("Only an output directory may be supplied.");
        var run = Path.Combine(Path.GetFullPath(args.ElementAtOrDefault(1) ?? ".benchmark/rebuild-interruption"),
            DateTime.UtcNow.ToString("yyyyMMddTHHmmss") + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(run);
        var outcomes = new List<object>();
        foreach (var stage in Stages)
        {
            var root = Path.Combine(run, stage); Directory.CreateDirectory(root);
            var owner = Guid.NewGuid().ToString("N");
            await File.WriteAllTextAsync(Path.Combine(root, "owner"), owner, token);
            var source = Path.Combine(root, "active", "koukei.db");
            Directory.CreateDirectory(Path.GetDirectoryName(source)!);
            var assetPath = Path.Combine(root, "active", "Assets", "Images", "fixture.png");
            Directory.CreateDirectory(Path.GetDirectoryName(assetPath)!);
            byte[] bytes = [1, 2, 3, 4]; await File.WriteAllBytesAsync(assetPath, bytes, token);
            var external = Path.Combine(root, "original.mkv"); await File.WriteAllTextAsync(external, "Keep original", token);
            var movie = new Movie { Name = "Preserved" };
            Guid oldOrigin;
            await using (var db = Context(source))
            {
                await db.Database.MigrateAsync(token);
                using var prepared = await new ArtworkAssetStore(db).PrepareAsync(assetPath, "image/png", 1, 1, token);
                var asset = await new ArtworkAssetStore(db).ResolveAsync(prepared, token);
                movie.Artwork.Add(new MediaArtwork { Asset = asset }); db.Add(movie); await db.SaveChangesAsync(token);
                oldOrigin = await db.DatabaseIdentities.Select(x => x.OriginId).SingleAsync(token);
            }
            using var worker = Start(root, stage, owner);
            try
            {
                while (!File.Exists(Path.Combine(root, "checkpoint")))
                {
                    if (worker.HasExited) throw new InvalidOperationException("Worker exited before " + stage);
                    await Task.Delay(25, token);
                }
                Require(!worker.HasExited, "Worker must still hold checkpoint " + stage);
                worker.Kill(entireProcessTree: true); await worker.WaitForExitAsync(token);
            }
            finally
            {
                if (!worker.HasExited) { worker.Kill(entireProcessTree: true); await worker.WaitForExitAsync(); }
            }
            await using (var active = Context(source))
            {
                var initializer = new KoukeiDatabaseInitializer(active, new() { DatabasePath = source });
                await initializer.EnsureReadyAsync(token);
                Require((await initializer.VerifySchemaAsync(token)).IsValid, "Active schema invalid after " + stage);
                var origin = await active.DatabaseIdentities.Select(x => x.OriginId).SingleAsync(token);
                var count = await active.MediaItems.CountAsync(token);
                if (stage == "AfterAtomicReplacement")
                    Require(origin != oldOrigin && count == 0, "Replacement is not a complete fresh database.");
                else
                    Require(origin == oldOrigin && count == 1 && await active.MediaItems.AnyAsync(x => x.Id == movie.Id && x.Name == "Preserved", token),
                        "Source was modified before atomic replacement.");
            }
            var archive = Path.Combine(root, "archive");
            var service = new DatabaseArchiveService();
            if (stage == "SnapshotCompleted")
            {
                Require(!Directory.Exists(archive), "Incomplete archive was published.");
                Require(Directory.EnumerateDirectories(root, "archive.incomplete-*").Any(), "Interrupted snapshot missing.");
                await service.CreateAsync(source, [Path.Combine(root, "active", "Assets")], archive, token);
            }
            var restoredDirectory = Path.Combine(root, "restored");
            var restoredPath = await service.RestoreAsync(archive, restoredDirectory, token);
            await using (var restored = Context(Path.Combine(restoredPath, KoukeiDataOptions.DefaultDatabaseFileName)))
            {
                Require(await restored.DatabaseIdentities.Select(x => x.OriginId).SingleAsync(token) == oldOrigin,
                    "Archived source identity was not restored.");
                Require(await restored.MediaItems.AnyAsync(x => x.Id == movie.Id && x.Name == "Preserved", token), "Archived media missing.");
                var relative = await restored.ArtworkAssets.Select(x => x.RelativePath).SingleAsync(token);
                Require((await File.ReadAllBytesAsync(new ArtworkAssetStore(restored).ResolvePath(relative), token)).SequenceEqual(bytes),
                    "Restored artwork bytes changed.");
                await restored.Database.OpenConnectionAsync(token);
                await using var connection = restored.Database.GetDbConnection().CreateCommand();
                connection.CommandText = "PRAGMA integrity_check";
                Require((string?)await connection.ExecuteScalarAsync(token) == "ok", "Restored integrity failed.");
                connection.CommandText = "PRAGMA foreign_key_check";
                await using var reader = await connection.ExecuteReaderAsync(token);
                Require(!await reader.ReadAsync(token), "Restored foreign keys failed.");
            }
            Require((await File.ReadAllBytesAsync(assetPath, token)).SequenceEqual(bytes), "Original asset changed.");
            Require(await File.ReadAllTextAsync(external, token) == "Keep original", "Original media changed.");
            outcomes.Add(new { Stage = stage, Passed = true, SourceState = stage == "AfterAtomicReplacement" ? "fresh" : "original",
                ArchiveRestored = true, AssetsPreserved = true, OriginalMediaPreserved = true });
        }
        var report = new { Passed = true, Outcomes = outcomes, Run = run,
            Scope = "Four isolated child processes terminated at production diagnostic boundaries. Not a power-loss, interrupted operating-system atomic rename, settings-path switch, download or scale test." };
        await File.WriteAllTextAsync(Path.Combine(run, "results.json"), JsonSerializer.Serialize(report,
            new JsonSerializerOptions { WriteIndented = true }), token);
        Console.WriteLine(JsonSerializer.Serialize(report));
        return 0;
    }
    private static KoukeiDbContext Context(string path) => new(new DbContextOptionsBuilder<KoukeiDbContext>()
        .UseSqlite(new SqliteConnectionStringBuilder { DataSource = path, ForeignKeys = true, Pooling = false }.ToString()).Options);
    private static Process Start(string root, string stage, string owner)
    {
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("Missing executable.");
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
        foreach (var value in new[] { "--rebuild-worker", root, stage, owner }) start.ArgumentList.Add(value);
        return Process.Start(start) ?? throw new InvalidOperationException("Cannot start isolated worker.");
    }
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private sealed class Observer<T>(Action<T> next) : IObserver<T>
    {
        public void OnNext(T value) => next(value);
        public void OnError(Exception error) { }
        public void OnCompleted() { }
    }
}
