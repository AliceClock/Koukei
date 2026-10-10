using Microsoft.Data.Sqlite;

namespace Koukei.Data.Services;

internal sealed partial class DatabaseArchiveService
{
    private static async Task CopyLegacyArtworkAsync(string snapshot, string staging, string[] roots,
        List<ArchiveFile> entries, CancellationToken token)
    {
        var paths = await ReadLegacyArtworkPathsAsync(snapshot, token);
        await CopyLegacyFilesAsync(paths, staging, roots, entries, token);
    }

    private static async Task<HashSet<string>> ReadLegacyArtworkPathsAsync(string snapshot, CancellationToken token)
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = snapshot, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        await connection.OpenAsync(token);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='LinkedImages'";
        if (Convert.ToInt32(await command.ExecuteScalarAsync(token)) == 0) return paths;
        // Read exactly the referenced files, not the directories containing the original media.
        // A missing reference blocks retirement instead of silently discarding the user's image.
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='view' AND name='MediaFileLocations'";
        var locations = Convert.ToInt32(await command.ExecuteScalarAsync(token)) > 0 ? "MediaFileLocations" : "MediaFiles";
        command.CommandText = $"""
            SELECT DISTINCT f.Path FROM LinkedImages i LEFT JOIN {locations} f ON f.Id=i.MediaFileId
            WHERE i.MediaFileId IS NOT NULL
            """;
        await using (var reader = await command.ExecuteReaderAsync(token))
        {
            while (await reader.ReadAsync(token))
            {
                if (reader.IsDBNull(0) || !Path.IsPathFullyQualified(reader.GetString(0)))
                    throw new InvalidDataException("A legacy artwork reference has no absolute file location.");
                paths.Add(Path.GetFullPath(reader.GetString(0)));
            }
        }
        return paths;
    }

    private static async Task CopyLegacyFilesAsync(HashSet<string> paths, string staging, string[] roots, List<ArchiveFile> entries, CancellationToken token)
    {
        foreach (var path in paths.Order(StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            if (!File.Exists(path)) throw new FileNotFoundException("A referenced legacy artwork file is missing.", path);
            for (var ancestor = path; ancestor is not null; ancestor = Path.GetDirectoryName(ancestor)) RejectLink(ancestor);
            var rootIndex = Array.FindIndex(roots, root => IsWithin(path, root));
            if (rootIndex >= 0)
            {
                var relative = Path.Combine("artwork", rootIndex.ToString(), Path.GetRelativePath(roots[rootIndex], path));
                var index = entries.FindIndex(entry => entry.Path.Equals(relative, StringComparison.OrdinalIgnoreCase));
                if (index < 0) throw new InvalidDataException("A referenced legacy artwork file was not archived.");
                entries[index] = entries[index] with { OriginalPath = path };
                continue;
            }
            var output = Path.Combine(staging, "referenced-artwork", Guid.NewGuid().ToString("N") + Path.GetExtension(path));
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            await using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            await using (var target = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await input.CopyToAsync(target, token);
            entries.Add((await DescribeAsync(output, staging, token)) with { OriginalPath = path });
        }
    }
}
