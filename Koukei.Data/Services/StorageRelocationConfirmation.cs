using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Data.Services;

internal sealed record StorageRelocationSource(Guid Id, long Revision, string Path, string DatabaseKey, Guid DatabaseId, string Fingerprint);
internal sealed record StorageRelocationConfirmation(StorageRelocationSource Source, string TargetPath, string TargetFingerprint);

internal sealed class StorageRelocationConfirmationService(KoukeiDbContext context)
{
    private string DatabaseKey => context.Database.GetDbConnection().DataSource is "" or ":memory:" ? ":memory:" : Path.GetFullPath(context.Database.GetDbConnection().DataSource);
    private static string Key(string path) => OperatingSystem.IsWindows() ? path.ToUpperInvariant() : path;
    private static bool Within(string root, string path) => Key(FileLocationPreparation.RootPath(path)).StartsWith(root, StringComparison.Ordinal);
    private static string Hash(object value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    internal async Task<StorageRelocationSource> ReadAsync(Guid id, long revision, CancellationToken token)
    {
        if (context.HasPendingChanges) throw new InvalidOperationException("Save pending edits before confirming storage relocation.");
        await using var owned = context.Database.CurrentTransaction is null ? await context.Database.BeginTransactionAsync(token) : null;
        var root = await context.StorageRoots.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, token)
            ?? throw new DbUpdateConcurrencyException("The selected storage root no longer exists.");
        if (root.Revision != revision) throw new DbUpdateConcurrencyException("The selected storage root changed.");
        var origin = await context.DatabaseIdentities.AsNoTracking().Select(x => x.OriginId).SingleAsync(token);
        var result = new StorageRelocationSource(id, revision, root.Path, DatabaseKey, origin, await SourceFingerprintAsync(root.NormalizedPath, token));
        if (owned is not null) await owned.CommitAsync(token);
        return result;
    }

    internal async Task ValidateSourceAsync(StorageRelocationSource original, CancellationToken token)
    {
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        if (!comparer.Equals(DatabaseKey, original.DatabaseKey) || original.DatabaseId != await context.DatabaseIdentities.AsNoTracking().Select(x => x.OriginId).SingleAsync(token))
            throw new InvalidOperationException("The relocation belongs to another database.");
        var current = await ReadAsync(original.Id, original.Revision, token);
        if (current.Path != original.Path || current.Fingerprint != original.Fingerprint)
            throw new DbUpdateConcurrencyException("The storage subtree, scan roots, libraries or file inventory changed after confirmation.");
    }

    internal async Task<string> TargetFingerprintAsync(StorageRelocationSource original, string destination, CancellationToken token)
    {
        var key = Key(destination);
        var roots = await context.StorageRoots.AsNoTracking().Where(x => x.NormalizedPath.StartsWith(key) || key.StartsWith(x.NormalizedPath))
            .OrderBy(x => x.Id).Select(x => new { x.Id, x.Path, x.Revision }).ToArrayAsync(token);
        var sourcePaths = await PathsAsync(Key(original.Path), token);
        var targetPaths = sourcePaths.Select(path => PathNormalizer.Normalize(Path.Combine(destination, Path.GetRelativePath(original.Path, path)))).ToArray();
        var scans = (await context.MediaLibraryRoots.AsNoTracking().OrderBy(x => x.Id)
            .Select(x => new { x.Id, x.MediaLibraryId, x.Path, x.SourceType, x.IsEnabled, x.IncludeSubdirectories, LibraryRevision = x.MediaLibrary.Revision }).ToArrayAsync(token))
            .Where(x => Within(key, x.Path) || Within(Key(FileLocationPreparation.RootPath(x.Path)), destination)).ToArray();
        return Hash(new { Roots = roots, Scans = scans, Inventory = await InventoryAsync(targetPaths, token) });
    }

    private async Task<string[]> PathsAsync(string key, CancellationToken token)
    {
        var rows = await context.MediaFiles.AsNoTracking().Where(x => x.StorageRoot.NormalizedPath.StartsWith(key))
            .Select(x => new { Root = x.StorageRoot.Path, x.RelativePath }).ToArrayAsync(token);
        return rows.Select(x => PathNormalizer.Normalize(Path.Combine(x.Root, x.RelativePath))).Order(StringComparer.Ordinal).ToArray();
    }

    // Runtime probing, playback and thumbnail state do not alter recorded file positions.
    private async Task<string> InventoryAsync(string[] paths, CancellationToken token)
    {
        var rows = new SortedDictionary<Guid, string>();
        foreach (var batch in paths.Chunk(400))
            foreach (var file in await FileLocationLookup.Files(context, batch).AsNoTracking()
                .Select(x => new { x.Id, x.StorageRootId, x.NormalizedRelativePath, x.ContentRevision,
                    DiscoveryRoot = x.Discovery == null ? (Guid?)null : x.Discovery.RootId,
                    DiscoveryLibrary = x.Discovery == null ? (Guid?)null : x.Discovery.LibraryId }).ToArrayAsync(token))
                rows[file.Id] = Hash(file);
        return Hash(rows);
    }

    private async Task<string> SourceFingerprintAsync(string key, CancellationToken token)
    {
        var roots = await context.StorageRoots.AsNoTracking().Where(x => x.NormalizedPath.StartsWith(key)).OrderBy(x => x.Id)
            .Select(x => new { x.Id, x.Path, x.Revision }).ToArrayAsync(token);
        var referenced = await context.MediaFiles.AsNoTracking().Where(x => x.StorageRoot.NormalizedPath.StartsWith(key) && x.Discovery != null && x.Discovery.RootId != null)
            .Select(x => x.Discovery!.RootId!.Value).Distinct().ToArrayAsync(token);
        var scans = (await context.MediaLibraryRoots.AsNoTracking().OrderBy(x => x.Id)
            .Select(x => new { x.Id, x.MediaLibraryId, x.Path, x.SourceType, x.IsEnabled, x.IncludeSubdirectories }).ToArrayAsync(token))
            .Where(x => Within(key, x.Path) || referenced.Contains(x.Id)).ToArray();
        var libraryIds = scans.Select(x => x.MediaLibraryId).Distinct().ToArray();
        var libraries = new SortedDictionary<Guid, long>();
        foreach (var batch in libraryIds.Chunk(400))
            foreach (var library in await context.MediaLibraries.AsNoTracking().Where(x => batch.Contains(x.Id)).Select(x => new { x.Id, x.Revision }).ToArrayAsync(token))
                libraries.Add(library.Id, library.Revision);
        return Hash(new { Roots = roots, Scans = scans, Libraries = libraries,
            Inventory = await InventoryAsync(await PathsAsync(key, token), token) });
    }
}
