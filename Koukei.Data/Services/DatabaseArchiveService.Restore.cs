using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Koukei.Data.Services;

internal sealed partial class DatabaseArchiveService
{
    /// <summary>Restores a compatible snapshot into a new directory; never replaces an active data directory.</summary>
    public async Task<string> RestoreAsync(string archiveDirectory, string destinationDirectory, CancellationToken token = default)
    {
        var archive = Path.GetFullPath(archiveDirectory);
        var destination = Path.GetFullPath(destinationDirectory);
        token.ThrowIfCancellationRequested();
        if (Directory.Exists(destination) || File.Exists(destination))
            throw new IOException("Restore destination must not already exist.");
        if (IsWithin(destination, archive) || IsWithin(archive, destination))
            throw new ArgumentException("Archive and restore directories must not overlap.");
        RejectLink(archive);
        ArchiveManifest manifest;
        var manifestPath = ResolveArchiveFile(archive, "manifest.json");
        await using (var input = new FileStream(manifestPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            if (input.Length > 256L * 1024 * 1024) throw new InvalidDataException("Archive manifest is too large.");
            manifest = await JsonSerializer.DeserializeAsync<ArchiveManifest>(input, cancellationToken: token)
                ?? throw new InvalidDataException("Archive manifest is missing.");
        }
        if (manifest.FormatVersion is not (1 or 2) || manifest.Files is null || manifest.Files.Count is < 1 or > 1_000_000 ||
            manifest.OriginalArtworkDirectories is null || string.IsNullOrWhiteSpace(manifest.OriginalDatabasePath) ||
            !Path.IsPathFullyQualified(manifest.OriginalDatabasePath))
            throw new InvalidDataException("Unsupported archive manifest.");
        var assetRoot = Path.Combine(Path.GetDirectoryName(manifest.OriginalDatabasePath)!, "Assets");
        var roots = manifest.OriginalArtworkDirectories;
        if (roots.Any(root => string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root)))
            throw new InvalidDataException("Invalid original artwork directory.");
        var assetIndex = Array.FindIndex(roots, root => Path.TrimEndingDirectorySeparator(Path.GetFullPath(root))
            .Equals(assetRoot, StringComparison.OrdinalIgnoreCase));
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var outputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new List<(ArchiveFile Entry, string Source, string RelativeOutput)>();
        foreach (var entry in manifest.Files)
        {
            if (entry is null || entry.Length < 0 || entry.Sha256 is not { Length: 64 } || !entry.Sha256.All(char.IsAsciiHexDigit))
                throw new InvalidDataException("Invalid archive file checksum or size.");
            var parts = ArchiveSegments(entry.Path);
            var canonical = Path.Combine(parts);
            if (!seen.Add(canonical)) throw new InvalidDataException("Duplicate archive file path.");
            string output;
            if (parts.Length == 1 && parts[0] == "koukei.db") output = "koukei.db";
            else if (manifest.FormatVersion == 2 && parts.Length == 2 && parts[0] == "referenced-artwork" &&
                entry.OriginalPath is { } original && Path.IsPathFullyQualified(original))
                output = Path.Combine("AdditionalArtwork", "References", parts[1]);
            else if (parts.Length >= 3 && parts[0] == "artwork" && int.TryParse(parts[1], out var index) && index >= 0 && index < roots.Length &&
                parts[1] == index.ToString(System.Globalization.CultureInfo.InvariantCulture))
                output = Path.Combine(index == assetIndex ? "Assets" : Path.Combine("AdditionalArtwork", parts[1]), Path.Combine(parts[2..]));
            else throw new InvalidDataException("Unexpected archive file location.");
            if (!outputs.Add(output)) throw new InvalidDataException("Duplicate restore file path.");
            files.Add((entry, ResolveArchiveFile(archive, entry.Path), output));
        }
        if (!outputs.Contains("koukei.db")) throw new InvalidDataException("Archive database is missing.");
        var staging = destination + ".incomplete-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(staging);
        var copied = new List<ArchiveFile>();
        foreach (var (entry, source, relative) in files)
        {
            token.ThrowIfCancellationRequested();
            var output = Path.Combine(staging, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
            await using (var target = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                if (input.Length != entry.Length) throw new InvalidDataException("Archive file size differs from its manifest.");
                await input.CopyToAsync(target, token);
            }
            var actual = await DescribeAsync(output, staging, token);
            if (actual.Length != entry.Length || !actual.Sha256.Equals(entry.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Archive file checksum differs from its manifest: " + entry.Path);
            copied.Add(actual with { Path = Path.Combine(ArchiveSegments(entry.Path)) });
        }
        var database = Path.Combine(staging, "koukei.db");
        await DatabaseSchemaCompatibility.EnsureAsync(database, token);
        await using (var inspection = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = database, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()))
        {
            await inspection.OpenAsync(token);
            SqliteQueryFunctions.Register(inspection);
            var differences = await SchemaDefinitionVerifier.CompareAsync(inspection, token);
            if (differences.Count != 0)
                throw new InvalidDataException("This archive requires an application compatible with its database schema: " + string.Join("; ", differences.Take(8)));
        }
        await VerifyReferencedAssetsAsync(database, roots, copied, manifest.OriginalDatabasePath, token);
        // Preserve mapping information for any additional historical artwork directories.
        await File.WriteAllTextAsync(Path.Combine(staging, "archive-manifest.json"), JsonSerializer.Serialize(manifest), token);
        token.ThrowIfCancellationRequested();
        await PublishDirectoryAsync(staging, destination, token);
        return destination;
    }

    private static string[] ArchiveSegments(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path)) throw new InvalidDataException("Invalid archive path.");
        var parts = path.Replace('\\', '/').Split('/');
        if (parts.Any(part => string.IsNullOrWhiteSpace(part) || part is "." or ".." || part.EndsWith('.') || part.EndsWith(' ') ||
            part.Contains(':') || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw new InvalidDataException("Invalid archive path.");
        return parts;
    }

    private static string ResolveArchiveFile(string root, string relative)
    {
        var path = root;
        foreach (var part in ArchiveSegments(relative))
        {
            path = Path.Combine(path, part);
            RejectLink(path);
        }
        if (!File.Exists(path)) throw new InvalidDataException("Archive file is missing: " + relative);
        return path;
    }
}
