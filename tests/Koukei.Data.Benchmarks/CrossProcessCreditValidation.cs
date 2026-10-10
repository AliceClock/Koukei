using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Koukei.Data;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

internal static class CrossProcessCreditValidation
{
    public static async Task<int> RunAsync(string[] args)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token = timeout.Token;
        if (args[0] == "--credit-writer")
        {
            // Workers receive only the freshly created parent validation directory.
            if (args.Length != 5) throw new ArgumentException("Invalid worker arguments.");
            var root = args[1];
            var marker = args[4];
            var options = new DbContextOptionsBuilder<KoukeiDbContext>().UseSqlite(Connection(root));
            if (marker == "crash") options.AddInterceptors(new PauseAfterSave(root));
            await using var db = new KoukeiDbContext(options.Options);
            var store = new MediaCreditAssociationStore(db);
            var itemId = Guid.Parse(args[2]);
            var personId = Guid.Parse(args[3]);
            var editor = await store.ReadAsync(itemId, token);
            await File.WriteAllTextAsync(Path.Combine(root, marker + ".ready"), editor.Revision.ToString(), token);
            await WaitForAsync(Path.Combine(root, "go"), token);
            if (marker != "crash" && File.Exists(Path.Combine(root, "preferred")))
            {
                var preferred = await File.ReadAllTextAsync(Path.Combine(root, "preferred"), token);
                if (preferred != marker) await WaitForAsync(Path.Combine(root, preferred + ".result"), token);
            }
            var watch = Stopwatch.StartNew();
            var saved = true;
            try
            {
                await store.SaveAsync(itemId, editor.Revision,
                    [new(personId, "Same name", RoleKind.Actor, "Lead", "Stage name"),
                     new(personId, "Same name", RoleKind.Director, "Direction")], token);
            }
            catch (CreditAssociationException error) when (error.Code == "Conflict") { saved = false; }
            await File.WriteAllTextAsync(Path.Combine(root, marker + ".result"),
                JsonSerializer.Serialize(new Outcome(personId, saved, watch.Elapsed.TotalMilliseconds)), token);
            return 0;
        }

        // Never use or replace an existing database, including a previous validation run.
        if (args.Length > 3 || args.ElementAtOrDefault(2) is { } order && order is not ("first" or "second"))
            throw new ArgumentException("Optional commit order must be first or second.");
        var preferredWriter = args.ElementAtOrDefault(2);
        var output = Path.GetFullPath(args.ElementAtOrDefault(1) ?? ".benchmark/credit-processes");
        var run = Path.Combine(output, DateTime.UtcNow.ToString("yyyyMMddTHHmmss") + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(run);
        if (preferredWriter is not null) await File.WriteAllTextAsync(Path.Combine(run, "preferred"), preferredWriter, token);
        var movie = new Movie { Name = "Cross-process validation" };
        await using (var db = new KoukeiDbContext(new DbContextOptionsBuilder<KoukeiDbContext>().UseSqlite(Connection(run)).Options))
        {
            await db.Database.MigrateAsync(token);
            await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;", token);
            db.Add(movie);
            await db.SaveChangesAsync(token);
        }
        var processes = new List<Process>();
        try
        {
            var firstId = Guid.NewGuid();
            var secondId = Guid.NewGuid();
            processes.Add(Start(run, movie.Id, firstId, "first"));
            processes.Add(Start(run, movie.Id, secondId, "second"));
            await Task.WhenAll(WaitForAsync(Path.Combine(run, "first.ready"), token),
                WaitForAsync(Path.Combine(run, "second.ready"), token));
            Require(await File.ReadAllTextAsync(Path.Combine(run, "first.ready"), token) == movie.Revision.ToString(), "First revision mismatch.");
            Require(await File.ReadAllTextAsync(Path.Combine(run, "second.ready"), token) == movie.Revision.ToString(), "Second revision mismatch.");
            await File.WriteAllTextAsync(Path.Combine(run, "go"), "go", token);
            await Task.WhenAll(processes.Select(process => process.WaitForExitAsync(token)));
            Require(processes.All(process => process.ExitCode == 0), "A writer failed unexpectedly.");
            var outcomes = new[] { "first", "second" }.Select(marker => JsonSerializer.Deserialize<Outcome>(
                File.ReadAllText(Path.Combine(run, marker + ".result")))!).ToArray();
            Require(outcomes.Count(outcome => outcome.Saved) == 1, "Expected exactly one commit and one conflict.");
            var winner = outcomes.Single(outcome => outcome.Saved);
            if (preferredWriter is not null)
                Require(winner.PersonId == (preferredWriter == "first" ? firstId : secondId), "Expected ordered writer did not commit.");
            await CheckAsync(run, movie.Id, movie.Revision + 1, winner.PersonId, token);
            var beforeCrash = await CaptureAsync(run, token);

            var crashId = Guid.NewGuid();
            var crash = Start(run, movie.Id, crashId, "crash");
            processes.Add(crash);
            // SavedChangesAsync runs after all INSERT/UPDATE statements, before the explicit transaction commit.
            await WaitForAsync(Path.Combine(run, "uncommitted"), token);
            Require(!crash.HasExited, "Crash worker exited before the uncommitted checkpoint.");
            crash.Kill(entireProcessTree: true);
            await crash.WaitForExitAsync(token);
            await CheckAsync(run, movie.Id, movie.Revision + 1, winner.PersonId, token);
            Require(beforeCrash == await CaptureAsync(run, token), "Terminated write changed persisted credit identities or protection fields.");
            var schema = await KoukeiSchemaVerifier.VerifySqliteAsync(Path.Combine(run, "validation.db"), token);
            Require(schema.IsValid, "Post-crash schema verification failed.");
            await using (var connection = new SqliteConnection(Connection(run)))
            {
                SqliteQueryFunctions.Register(connection);
                await connection.OpenAsync(token);
                await using var command = connection.CreateCommand();
                command.CommandText = "PRAGMA integrity_check;";
                Require((string?)await command.ExecuteScalarAsync(token) == "ok", "Post-crash integrity check failed.");
                command.CommandText = "PRAGMA foreign_key_check;";
                await using var reader = await command.ExecuteReaderAsync(token);
                Require(!await reader.ReadAsync(token), "Post-crash foreign key check failed.");
            }
            var report = new { Passed = true, CrossProcessConflict = true, UncommittedProcessTermination = true,
                OriginalRevision = movie.Revision, FinalRevision = movie.Revision + 1, Outcomes = outcomes,
                CommitOrder = preferredWriter ?? "simultaneous",
                KilledPersonId = crashId, SnapshotUnchangedAfterTermination = true,
                SchemaValid = true, IntegrityCheck = "ok", ForeignKeyViolations = 0,
                Scope = "Three independent child processes; one work, two competing drafts and one terminated transaction. Times include writer JIT, queries and transaction work, exclude process startup and barrier waits, and are not a scale or isolated lock-wait benchmark.", Run = run };
            await File.WriteAllTextAsync(Path.Combine(run, "results.json"), JsonSerializer.Serialize(report,
                new JsonSerializerOptions { WriteIndented = true }), token);
            Console.WriteLine(JsonSerializer.Serialize(report));
            return 0;
        }
        finally
        {
            foreach (var process in processes)
            {
                if (!process.HasExited) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(); }
                process.Dispose();
            }
        }
    }

    private static string Connection(string root) => new SqliteConnectionStringBuilder
        { DataSource = Path.Combine(root, "validation.db"), ForeignKeys = true, DefaultTimeout = 30 }.ToString();
    private static Process Start(string root, Guid itemId, Guid personId, string marker)
    {
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("Missing executable.");
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
        foreach (var value in new[] { "--credit-writer", root, itemId.ToString(), personId.ToString(), marker }) start.ArgumentList.Add(value);
        return Process.Start(start) ?? throw new InvalidOperationException("Cannot start writer.");
    }
    private static async Task WaitForAsync(string path, CancellationToken token)
    {
        while (!File.Exists(path)) await Task.Delay(25, token);
    }
    private static async Task CheckAsync(string run, Guid id, long revision, Guid winnerId, CancellationToken token)
    {
        await using var db = new KoukeiDbContext(new DbContextOptionsBuilder<KoukeiDbContext>().UseSqlite(Connection(run)).Options);
        var editor = await new MediaCreditAssociationStore(db).ReadAsync(id, token);
        Require(editor.Revision == revision && editor.Credits.Count == 2 && editor.Credits.All(credit => credit.PersonId == winnerId), "Partial or lost credits.");
        Require(editor.Credits.Single(credit => credit.Role == RoleKind.Actor).CreditedAs == "Stage name", "Signature lost.");
        Require(await db.People.CountAsync(token) == 1 && await db.People.AnyAsync(person => person.Id == winnerId, token), "A losing or terminated draft leaked.");
        Require(await db.MediaMetadataFieldLocks.CountAsync(token) == 1 && await db.MediaMetadataFieldSources.CountAsync(token) == 1, "Protection state leaked.");
    }
    private static async Task<string> CaptureAsync(string run, CancellationToken token)
    {
        await using var db = new KoukeiDbContext(new DbContextOptionsBuilder<KoukeiDbContext>().UseSqlite(Connection(run)).Options);
        return JsonSerializer.Serialize(new
        {
            Items = await db.MediaItems.IgnoreAutoIncludes().AsNoTracking().Select(item => new { item.Id, item.Revision, item.DateLastSaved }).ToListAsync(token),
            People = await db.People.AsNoTracking().Select(person => new { person.Id, person.Name }).ToListAsync(token),
            Credits = await db.ItemPeople.AsNoTracking().OrderBy(credit => credit.CreditId).Select(credit => new
                { credit.CreditId, credit.ItemId, credit.PersonId, credit.Role, credit.RoleName, credit.RoleNameKey, credit.CreditedAs, credit.GroupOrder, credit.SortOrder }).ToListAsync(token),
            Locks = await db.MediaMetadataFieldLocks.AsNoTracking().ToListAsync(token),
            Sources = await db.MediaMetadataFieldSources.AsNoTracking().ToListAsync(token)
        });
    }
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private sealed record Outcome(Guid PersonId, bool Saved, double ElapsedMilliseconds);
    private sealed class PauseAfterSave(string root) : SaveChangesInterceptor
    {
        public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            await File.WriteAllTextAsync(Path.Combine(root, "uncommitted"), "SQL completed before commit", cancellationToken);
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return result;
        }
    }
}
