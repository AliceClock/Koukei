using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Services;
using Koukei.UI.Helpers;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

internal static class CrossProcessLocationValidation
{
    private static readonly string[] Stages = ["CandidateReady", "RequestConsumed", "PointerWritten"];

    public static async Task<int> RunAsync(string[] args)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var token = deadline.Token;
        if (args[0] == "--location-worker")
        {
            if (args.Length != 4 || !Stages.Contains(args[2]) ||
                await File.ReadAllTextAsync(Path.Combine(args[1], "owner"), token) != args[3])
                throw new ArgumentException("Invalid isolated worker arguments.");
            var root = args[1];
            void Checkpoint(string stage)
            {
                if (stage != args[2]) return;
                File.WriteAllText(Path.Combine(root, "checkpoint"), stage);
                Thread.Sleep(Timeout.Infinite);
            }
            var settings = new DataLocationSettings(new PersistentSettings(Path.Combine(root, "settings.json"), Checkpoint),
                Path.Combine(root, "active"));
            var request = settings.Pending ?? throw new InvalidOperationException("Missing pending request.");
            var service = new DatabaseArchiveService();
            await ValidateAsync(request.SourceDirectory, request.ExpectedOrigin, token);
            await service.CreateAsync(Path.Combine(request.SourceDirectory, "koukei.db"),
                [Path.Combine(request.SourceDirectory, "Assets")], request.ArchiveDirectory, token);
            await service.RestoreAsync(request.ArchiveDirectory, request.DestinationDirectory, token);
            await ValidateAsync(request.DestinationDirectory, request.ExpectedOrigin, token);
            token.ThrowIfCancellationRequested();
            Checkpoint("CandidateReady");
            settings.Commit(request);
            throw new InvalidOperationException("Worker passed its interruption checkpoint.");
        }
        if (args.Length > 2) throw new ArgumentException("Only an output directory may be supplied.");
        var run = Path.Combine(Path.GetFullPath(args.ElementAtOrDefault(1) ?? ".benchmark/location-interruption"),
            DateTime.UtcNow.ToString("yyyyMMddTHHmmss") + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(run);
        var outcomes = new List<object>();
        foreach (var stage in Stages)
        {
            var root = Path.Combine(run, stage); Directory.CreateDirectory(root);
            var active = Path.Combine(root, "active"); Directory.CreateDirectory(active);
            var owner = Guid.NewGuid().ToString("N");
            await File.WriteAllTextAsync(Path.Combine(root, "owner"), owner, token);
            var external = Path.Combine(root, "original.mkv");
            await File.WriteAllTextAsync(external, "Keep original", token);
            var image = Path.Combine(active, "Assets", "Images", "fixture.png");
            Directory.CreateDirectory(Path.GetDirectoryName(image)!);
            byte[] bytes = [1, 2, 3, 4];
            await File.WriteAllBytesAsync(image, bytes, token);
            Guid origin;
            var movie = new Movie { Name = "Preserved" };
            await using (var db = Context(active))
            {
                await db.Database.MigrateAsync(token);
                using var prepared = await new ArtworkAssetStore(db).PrepareAsync(image, "image/png", 1, 1, token);
                movie.Artwork.Add(new MediaArtwork { Asset = await new ArtworkAssetStore(db).ResolveAsync(prepared, token) });
                db.Add(movie); await db.SaveChangesAsync(token);
                origin = await db.DatabaseIdentities.Select(x => x.OriginId).SingleAsync(token);
            }
            var settingsPath = Path.Combine(root, "settings.json");
            var values = new PersistentSettings(settingsPath);
            ((IDictionary<string, object>)values)["UserDataLocation"] = active;
            var settings = new DataLocationSettings(values, Path.Combine(root, "unused-fallback"));
            var request = settings.Queue(root, origin);
            using var worker = Start(root, stage, owner);
            try
            {
                while (!File.Exists(Path.Combine(root, "checkpoint")))
                {
                    Require(!worker.HasExited, "Worker exited before " + stage);
                    await Task.Delay(25, token);
                }
                Require(!worker.HasExited, "Worker must hold its checkpoint.");
                worker.Kill(entireProcessTree: true); await worker.WaitForExitAsync(token);
            }
            finally
            {
                if (!worker.HasExited) { worker.Kill(entireProcessTree: true); await worker.WaitForExitAsync(); }
            }
            var reopened = new DataLocationSettings(new PersistentSettings(settingsPath), active);
            Require(reopened.Current == (stage == "PointerWritten" ? request.DestinationDirectory : active), "Wrong authoritative pointer.");
            Require(stage == "CandidateReady" ? reopened.Pending == request : reopened.Pending is null, "Wrong pending state.");
            await ValidateAsync(active, origin, token);
            await ValidateAsync(request.DestinationDirectory, origin, token);
            var restored = Path.Combine(root, "restored");
            await new DatabaseArchiveService().RestoreAsync(request.ArchiveDirectory, restored, token);
            await ValidateAsync(restored, origin, token);
            foreach (var directory in new[] { active, request.DestinationDirectory, restored })
            {
                await using var db = Context(directory);
                Require(await db.MediaItems.AnyAsync(x => x.Id == movie.Id && x.Name == "Preserved", token), "Work identity lost.");
                var asset = await db.ArtworkAssets.SingleAsync(token);
                var stored = Path.Combine(directory, "Assets", asset.RelativePath);
                Require(File.Exists(stored) && (await File.ReadAllBytesAsync(stored, token)).SequenceEqual(bytes), "Referenced asset lost.");
            }
            Require(await File.ReadAllTextAsync(external, token) == "Keep original", "Original media changed.");
            outcomes.Add(new { Stage = stage, ActiveDirectory = reopened.Current, SourcePreserved = true,
                CandidateValidated = true, ArchiveRestored = true, AssetBytesPreserved = true, OriginalMediaPreserved = true });
        }
        var report = new { Passed = true, Run = run, Outcomes = outcomes,
            Scope = "Production settings source and archive/restore/initializer, with atomic file-backed settings adapter. Three owned child processes killed after candidate validation or settings writes. Does not validate Windows LocalSettings persistence, UI restart, power loss, media decoding, or interruption inside an OS atomic write." };
        await File.WriteAllTextAsync(Path.Combine(run, "results.json"), JsonSerializer.Serialize(report,
            new JsonSerializerOptions { WriteIndented = true }), token);
        Console.WriteLine(JsonSerializer.Serialize(report));
        return 0;
    }

    private static KoukeiDbContext Context(string directory) => new(new DbContextOptionsBuilder<KoukeiDbContext>()
        .UseSqlite(new SqliteConnectionStringBuilder { DataSource = Path.Combine(directory, "koukei.db"),
            ForeignKeys = true, Pooling = false }.ToString()).Options);

    private static async Task ValidateAsync(string directory, Guid origin, CancellationToken token)
    {
        await using var db = Context(directory);
        var initializer = new KoukeiDatabaseInitializer(db, new() { DatabasePath = Path.Combine(directory, "koukei.db") });
        await initializer.EnsureReadyAsync(token);
        Require((await initializer.VerifySchemaAsync(token)).IsValid, "Invalid schema.");
        Require(await db.DatabaseIdentities.Select(x => x.OriginId).SingleAsync(token) == origin, "Origin changed.");
        await db.Database.OpenConnectionAsync(token);
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = "PRAGMA integrity_check";
        Require((string?)await command.ExecuteScalarAsync(token) == "ok", "Integrity check failed.");
        command.CommandText = "PRAGMA foreign_key_check";
        Require(await command.ExecuteScalarAsync(token) is null, "Foreign key check failed.");
    }

    private static Process Start(string root, string stage, string owner)
    {
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("Missing executable.");
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
        foreach (var value in new[] { "--location-worker", root, stage, owner }) start.ArgumentList.Add(value);
        return Process.Start(start) ?? throw new InvalidOperationException("Cannot start worker.");
    }

    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

    // Storage adapter only; Queue/Commit/Cancel execute the same source as the application.
    private sealed class PersistentSettings : Dictionary<string, object>, IDictionary<string, object>
    {
        private readonly string _path;
        private readonly Action<string>? _checkpoint;
        public PersistentSettings(string path, Action<string>? checkpoint = null)
        {
            _path = path; _checkpoint = checkpoint;
            if (File.Exists(path))
                foreach (var pair in JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path))!) Add(pair.Key, pair.Value);
        }
        object IDictionary<string, object>.this[string key]
        {
            get => base[key];
            set { base[key] = value; Persist(); if (key == "UserDataLocation") _checkpoint?.Invoke("PointerWritten"); }
        }
        bool IDictionary<string, object>.Remove(string key)
        {
            var removed = base.Remove(key); Persist();
            if (key == "PendingUserDataLocation") _checkpoint?.Invoke("RequestConsumed");
            return removed;
        }
        private void Persist()
        {
            var temporary = _path + ".pending";
            using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, this.ToDictionary(x => x.Key, x => (string)x.Value));
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, _path, overwrite: true);
        }
    }
}
