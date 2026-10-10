using System.Security.Cryptography;
using System.Text.Json;
using System.Diagnostics;
using Microsoft.Data.Sqlite;

namespace Koukei.Data.Services;

/// <summary>Creates a verified, immutable archive without moving the active database.</summary>
internal sealed partial class DatabaseArchiveService
{
    internal const string DiagnosticListenerName = "Koukei.DatabaseArchive";
    private static readonly DiagnosticListener Diagnostics = new(DiagnosticListenerName);
    private static void ReportCheckpoint(string stage, string path)
    {
        if (Diagnostics.IsEnabled(stage)) Diagnostics.Write(stage, path);
    }

    public async Task<string> CreateAsync(string databasePath, IReadOnlyList<string> artworkDirectories,
        string archiveDirectory, CancellationToken cancellationToken = default)
    {
        var sourcePath = Path.GetFullPath(databasePath);
        var destination = Path.GetFullPath(archiveDirectory);
        if (!File.Exists(sourcePath)) throw new FileNotFoundException("Database does not exist.", sourcePath);
        if (Directory.Exists(destination) || File.Exists(destination))
            throw new IOException("Archive destination must not already exist.");
        var roots = artworkDirectories.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (var root in roots)
        {
            if (IsWithin(destination, root) || IsWithin(root, destination))
                throw new ArgumentException("Archive and artwork directories must not overlap.");
        }
        await using var lifecycle = await AssetLifecycleLease.AcquireAsync(Path.GetDirectoryName(sourcePath)!, cancellationToken);
        var staging = destination + ".incomplete-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(staging);
        // A failed archive remains visibly incomplete for diagnostics; never replace an existing archive.
        var snapshot = Path.Combine(staging, "koukei.db");
        await using (var source = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = sourcePath, Mode = SqliteOpenMode.ReadOnly, Pooling = false
        }.ToString()))
        await using (var target = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = snapshot, Pooling = false
        }.ToString()))
        {
            await source.OpenAsync(cancellationToken);
            await target.OpenAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            source.BackupDatabase(target);
            await VerifyAsync(target, cancellationToken);
        }
        ReportCheckpoint("SnapshotCompleted", snapshot);
        var entries = new List<ArchiveFile>();
        entries.Add(await DescribeAsync(snapshot, staging, cancellationToken));
        for (var index = 0; index < roots.Length; index++)
        {
            var root = roots[index];
            if (!Directory.Exists(root)) continue;
            RejectLink(root);
            foreach (var file in EnumerateFiles(root))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var relative = Path.Combine("artwork", index.ToString(), Path.GetRelativePath(root, file));
                var output = Path.Combine(staging, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                await using (var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
                await using (var copied = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    await input.CopyToAsync(copied, cancellationToken);
                entries.Add(await DescribeAsync(output, staging, cancellationToken));
            }
        }
        await CopyLegacyArtworkAsync(snapshot, staging, roots, entries, cancellationToken);
        await VerifyReferencedAssetsAsync(snapshot, roots, entries, sourcePath, cancellationToken);
        var manifest = new ArchiveManifest(2, DateTimeOffset.UtcNow, sourcePath, roots, entries);
        await File.WriteAllTextAsync(Path.Combine(staging, "manifest.json"),
            JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }), cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        await PublishDirectoryAsync(staging, destination, cancellationToken);
        ReportCheckpoint("ArchivePublished", destination);
        return destination;
    }

    internal static async Task PublishDirectoryAsync(string staging, string destination, CancellationToken token)
    {
        staging = Path.GetFullPath(staging);
        destination = Path.GetFullPath(destination);
        if (!staging.StartsWith(destination + ".incomplete-", StringComparison.OrdinalIgnoreCase) ||
            !Path.GetDirectoryName(staging)!.Equals(Path.GetDirectoryName(destination), StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Publication requires a sibling staging directory.");
        for (var attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try { Directory.Move(staging, destination); return; }
            catch (IOException error) when (OperatingSystem.IsWindows() && attempt < 4 &&
                (error.HResult & 0xffff) is 5 or 32 or 33 && Directory.Exists(staging) &&
                !Directory.Exists(destination) && !File.Exists(destination))
            {
                ReportCheckpoint("PublicationRetry", destination);
                await Task.Delay(50 << attempt, token);
            }
        }
    }

    private static async Task VerifyReferencedAssetsAsync(string snapshot, string[] roots, List<ArchiveFile> entries,
        string sourcePath, CancellationToken token)
    {
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = snapshot, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        await connection.OpenAsync(token);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='ArtworkAssets'";
        if (Convert.ToInt32(await command.ExecuteScalarAsync(token)) == 0) return; // Pre-asset schemas are archived as supplied.
        command.CommandText = """
            SELECT a.RelativePath, a.ContentHash, a.FileSize FROM ArtworkAssets a
            WHERE EXISTS (SELECT 1 FROM MediaArtwork p WHERE p.AssetId=a.Id)
               OR EXISTS (SELECT 1 FROM PersonArtwork p WHERE p.AssetId=a.Id)
               OR EXISTS (SELECT 1 FROM StudioArtwork p WHERE p.AssetId=a.Id)
            """;
        var assetRoot = Path.Combine(Path.GetDirectoryName(sourcePath)!, "Assets");
        var assetIndex = Array.FindIndex(roots, root => Path.TrimEndingDirectorySeparator(root)
            .Equals(assetRoot, StringComparison.OrdinalIgnoreCase));
        var copied = entries.ToDictionary(entry => entry.Path, StringComparer.OrdinalIgnoreCase);
        await using var reader = await command.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
        {
            var relative = reader.GetString(0);
            var assetPath = Path.GetFullPath(Path.Combine(assetRoot, relative));
            if (assetIndex < 0 || !IsWithin(assetPath, assetRoot))
                throw new InvalidDataException("The archive does not include the referenced persistent asset directory.");
            var archivedPath = Path.Combine("artwork", assetIndex.ToString(), Path.GetRelativePath(assetRoot, assetPath));
            if (!copied.TryGetValue(archivedPath, out var file) || file.Length != reader.GetInt64(2) ||
                !file.Sha256.Equals(reader.GetString(1), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("A referenced artwork asset is missing or damaged: " + relative);
        }
    }

    internal static async Task VerifyAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        SqliteQueryFunctions.Register(connection);
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA integrity_check";
        if (!string.Equals(await command.ExecuteScalarAsync(cancellationToken) as string, "ok", StringComparison.Ordinal))
            throw new InvalidDataException("Database integrity check failed.");
        command.CommandText = "PRAGMA foreign_key_check";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (await reader.ReadAsync(cancellationToken))
            throw new InvalidDataException("Database contains invalid foreign keys.");
    }

    private static bool IsWithin(string path, string root) =>
        path.Equals(root, StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static void RejectLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Artwork archives do not follow filesystem links: " + path);
    }

    private static IEnumerable<string> EnumerateFiles(string directory)
    {
        foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
        {
            RejectLink(entry);
            if (Directory.Exists(entry))
            {
                foreach (var file in EnumerateFiles(entry)) yield return file;
            }
            else yield return entry;
        }
    }

    private static async Task<ArchiveFile> DescribeAsync(string path, string root, CancellationToken token)
    {
        await using var stream = File.OpenRead(path);
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, token));
        return new(Path.GetRelativePath(root, path), stream.Length, hash);
    }

    private sealed record ArchiveFile(string Path, long Length, string Sha256, string? OriginalPath = null);
    private sealed record ArchiveManifest(int FormatVersion, DateTimeOffset CreatedUtc,
        string OriginalDatabasePath, string[] OriginalArtworkDirectories, List<ArchiveFile> Files);
}
