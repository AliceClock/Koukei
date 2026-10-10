using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Koukei.Data.Services;

internal sealed partial class DatabaseArchiveService
{
    internal async Task<DatabaseRebuildPreparation?> ReadRebuildPreparationAsync(string activeDatabasePath, CancellationToken token)
    {
        var receipt = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(activeDatabasePath))!, "rebuild-preparation.json");
        if (!File.Exists(receipt)) return null;
        RejectLink(receipt);
        await using var input = new FileStream(receipt, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length > 65536) throw new InvalidDataException("Invalid rebuild receipt.");
        var preparation = await JsonSerializer.DeserializeAsync<DatabaseRebuildPreparation>(input, cancellationToken: token)
            ?? throw new InvalidDataException("Missing rebuild receipt.");
        if (!Path.GetDirectoryName(Path.GetFullPath(activeDatabasePath))!.Equals(Path.GetFullPath(preparation.DestinationDirectory), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The rebuild receipt does not belong to the active directory.");
        return preparation;
    }

    public async Task<string> RetirePreparedSourceAsync(string activeDatabasePath, CancellationToken token = default)
    {
        var preparation = await ReadRebuildPreparationAsync(activeDatabasePath, token)
            ?? throw new InvalidDataException("Missing rebuild receipt.");
        await RetireSourceAsync(activeDatabasePath, preparation, token);
        return preparation.SourceDatabase;
    }

    /// <summary>Only call after the active directory has switched and all old services have closed.</summary>
    public Task RetireSourceAsync(string activeDatabasePath, DatabaseRebuildPreparation preparation,
        CancellationToken token = default) => RetireSourceCoreAsync(activeDatabasePath, preparation, false, token);

    /// <summary>Offline rebuild preserving the configured path. The verified archive remains the recovery copy.</summary>
    public async Task InstallPreparedInPlaceAsync(DatabaseRebuildPreparation preparation, CancellationToken token = default)
    {
        var fresh = Path.Combine(preparation.DestinationDirectory, KoukeiDataOptions.DefaultDatabaseFileName);
        if (!string.Equals(Path.GetPathRoot(Path.GetFullPath(fresh)), Path.GetPathRoot(Path.GetFullPath(preparation.SourceDatabase)), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Atomic replacement requires the same volume.");
        await using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = fresh, Mode = SqliteOpenMode.ReadWrite, Pooling = false }.ToString()))
        {
            await connection.OpenAsync(token);
            await using var empty = connection.CreateCommand();
            empty.CommandText = "SELECT (SELECT COUNT(*) FROM MediaItems) + (SELECT COUNT(*) FROM MediaFiles) + (SELECT COUNT(*) FROM ArtworkAssets)";
            if (Convert.ToInt64(await empty.ExecuteScalarAsync(token)) != 0)
                throw new InvalidOperationException("Only a fresh empty rebuild can be installed in place.");
            await using var journal = connection.CreateCommand();
            journal.CommandText = "PRAGMA journal_mode=DELETE";
            if (!string.Equals(await journal.ExecuteScalarAsync(token) as string, "delete", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The prepared database is in use.");
        }
        await RetireSourceCoreAsync(fresh, preparation, true, token);
    }

    private async Task RetireSourceCoreAsync(string activeDatabasePath, DatabaseRebuildPreparation preparation,
        bool replaceInPlace, CancellationToken token)
    {
        var active = Path.GetFullPath(activeDatabasePath);
        var source = Path.GetFullPath(preparation.SourceDatabase);
        var archive = Path.GetFullPath(preparation.ArchiveDirectory);
        var preparedFingerprint = replaceInPlace ? await DescribeAsync(active, Path.GetDirectoryName(active)!, token) : null;
        if (!Path.GetDirectoryName(active)!.Equals(Path.GetFullPath(preparation.DestinationDirectory), StringComparison.OrdinalIgnoreCase) ||
            source.Equals(active, StringComparison.OrdinalIgnoreCase) || IsWithin(source, archive) ||
            !Path.GetFileName(source).Equals(KoukeiDataOptions.DefaultDatabaseFileName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Retirement does not match the active rebuild directory.");
        if (!(await KoukeiSchemaVerifier.VerifySqliteAsync(active, token)).IsValid)
            throw new InvalidDataException("The active database has not passed schema validation.");
        await using (var current = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = active, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()))
        {
            await current.OpenAsync(token);
            await VerifyAsync(current, token);
            await using var identity = current.CreateCommand(); identity.CommandText = "SELECT OriginId FROM DatabaseIdentities WHERE Id=1";
            if (!Guid.TryParse(await identity.ExecuteScalarAsync(token) as string, out var id) || id != preparation.OriginId)
                throw new InvalidDataException("The active database identity has changed.");
        }
        var manifest = JsonSerializer.Deserialize<ArchiveManifest>(await File.ReadAllTextAsync(ResolveArchiveFile(archive, "manifest.json"), token))
            ?? throw new InvalidDataException("The retirement archive has no manifest.");
        if (manifest.FormatVersion != 2 || manifest.Files is null || manifest.Files.Count is < 1 or > 1_000_000 ||
            !Path.GetFullPath(manifest.OriginalDatabasePath).Equals(source, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The retirement archive does not match the source database.");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in manifest.Files)
        {
            if (!seen.Add(Path.Combine(ArchiveSegments(entry.Path)))) throw new InvalidDataException("Duplicate archive entry.");
            var actual = await DescribeAsync(ResolveArchiveFile(archive, entry.Path), archive, token);
            if (actual.Length != entry.Length || !actual.Sha256.Equals(entry.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The retirement archive has a missing or damaged file.");
        }
        if (!seen.Contains("koukei.db")) throw new InvalidDataException("The archived database is missing.");
        var archivedDatabase = ResolveArchiveFile(archive, "koukei.db");
        var archivedOriginals = manifest.Files.Where(entry => entry.OriginalPath is not null)
            .Select(entry => Path.GetFullPath(entry.OriginalPath!)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if ((await ReadLegacyArtworkPathsAsync(archivedDatabase, token)).Any(path => !archivedOriginals.Contains(path)))
            throw new InvalidDataException("A legacy artwork reference is missing from the retirement archive.");
        await VerifyReferencedAssetsAsync(archivedDatabase, manifest.OriginalArtworkDirectories, manifest.Files, source, token);
        await using (var archived = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = archivedDatabase, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()))
        { await archived.OpenAsync(token); await VerifyAsync(archived, token); }
        if (!File.Exists(source)) throw new FileNotFoundException("The source database is no longer available for retirement verification.", source);
        await using var lifecycle = await AssetLifecycleLease.AcquireAsync(Path.GetDirectoryName(source)!, token);
        using (var idleConnections = new SqliteConnection(KoukeiDatabase.CreateSqliteConnectionString(source)))
            SqliteConnection.ClearPool(idleConnections);
        var dataPaths = new[] { source, source + "-wal" };
        var before = new Dictionary<string, string?>();
        foreach (var path in dataPaths)
        {
            if (!File.Exists(path)) { before[path] = null; continue; }
            RejectLink(path);
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            before[path] = path.EndsWith("-wal", StringComparison.Ordinal) && stream.Length == 0
                ? null : Convert.ToHexString(await SHA256.HashDataAsync(stream, token));
        }
        // Compare a fresh SQLite snapshot, including committed WAL contents, with the archive.
        // Also compare physical fingerprints under exclusive handles afterwards to close the
        // interval between snapshot creation and file removal.
        var checkPath = Path.Combine(Path.GetDirectoryName(active)!, ".retirement-check-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            await using (var sourceConnection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = source, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()))
            await using (var copy = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = checkPath, Pooling = false }.ToString()))
            {
                await sourceConnection.OpenAsync(token); await copy.OpenAsync(token);
                sourceConnection.BackupDatabase(copy);
            }
            var check = await DescribeAsync(checkPath, Path.GetDirectoryName(checkPath)!, token);
            var archivedEntry = manifest.Files.Single(entry => entry.Path == "koukei.db");
            if (check.Length != archivedEntry.Length || !check.Sha256.Equals(archivedEntry.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The source database changed after archiving; create a new archive before retirement.");
            var handles = new Dictionary<string, FileStream>();
            try
            {
                foreach (var path in dataPaths.Append(source + "-shm"))
                {
                    if (!File.Exists(path)) continue;
                    RejectLink(path);
                    // Deny all readers and writers, but allow our own final File.Delete calls.
                    handles.Add(path, new FileStream(path, FileMode.Open, FileAccess.Read,
                        replaceInPlace ? FileShare.Read | FileShare.Delete : FileShare.Delete));
                }
                foreach (var path in dataPaths)
                {
                    var actual = handles.TryGetValue(path, out var handle) &&
                        !(path.EndsWith("-wal", StringComparison.Ordinal) && handle.Length == 0)
                        ? Convert.ToHexString(await SHA256.HashDataAsync(handle, token)) : null;
                    if (actual != before[path]) throw new InvalidOperationException("The source changed during retirement verification.");
                }
                token.ThrowIfCancellationRequested();
                // No cancellation once publication starts. A failed atomic replacement leaves the old database intact.
                if (replaceInPlace)
                {
                    if (handles.TryGetValue(source + "-wal", out var wal) && wal.Length != 0)
                        throw new InvalidOperationException("Close and checkpoint the source before in-place replacement.");
                    using var replacement = new FileStream(active, FileMode.Open, FileAccess.Read, FileShare.Delete);
                    if (File.Exists(source + "-journal") || File.Exists(active + "-wal") || File.Exists(active + "-journal"))
                        throw new InvalidOperationException("A database journal is still present; close all database users before replacement.");
                    if (!Convert.ToHexString(await SHA256.HashDataAsync(replacement, token)).Equals(preparedFingerprint!.Sha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("The prepared database changed during verification.");
                    token.ThrowIfCancellationRequested();
                    // ReplaceFile needs to open the private replacement for writing, while the
                    // old database stays held against writers throughout the atomic switch.
                    replacement.Dispose();
                    ReportCheckpoint("BeforeAtomicReplacement", source);
                    File.Replace(active, source, null);
                    ReportCheckpoint("AfterAtomicReplacement", source);
                    foreach (var path in handles.Keys.Where(path => path != source)) File.Delete(path);
                }
                else
                    foreach (var path in handles.Keys) File.Delete(path);
            }
            finally { foreach (var handle in handles.Values) await handle.DisposeAsync(); }
        }
        finally
        {
            if (File.Exists(checkPath)) File.Delete(checkPath);
        }

    }
}
