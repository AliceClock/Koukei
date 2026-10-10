using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Data.Services;

/// <summary>Identity choices made before probing. Names never select an existing entity.</summary>
internal sealed record ProbeTargetSelection(Guid FileId, Guid? ItemId = null,
    Guid? ExistingAlbumId = null, Guid? NewAlbumDraftId = null);

internal sealed record ProbeConfirmation(ProbeTargetSelection Selection, string DatabaseKey,
    Guid DatabaseId, string OriginalPath, string Fingerprint);

/// <summary>A path may not have a file identity yet; absence is part of the original confirmation.</summary>
internal sealed record ImportProbeTargetSelection(string Path, Guid? ItemId = null,
    Guid? ExistingAlbumId = null, Guid? NewAlbumDraftId = null);

internal sealed record ImportProbeConfirmation(ImportProbeTargetSelection Selection, Guid? FileId,
    string DatabaseKey, Guid DatabaseId, string Fingerprint);

/// <summary>Database-only original-state confirmation; capture before external probing.</summary>
internal sealed class ProbeConfirmationService(KoukeiDbContext context)
{
    private string DatabaseKey => context.Database.GetDbConnection().DataSource is "" or ":memory:"
        ? ":memory:" : Path.GetFullPath(context.Database.GetDbConnection().DataSource);

    internal async Task<ProbeConfirmation> ReadAsync(ProbeTargetSelection selection, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(selection);
        if (context.HasPendingChanges)
            throw new InvalidOperationException("Save pending edits before confirming a probe target.");
        await using var owned = context.Database.CurrentTransaction is null
            ? await context.Database.BeginTransactionAsync(token) : null;
        var origin = await context.DatabaseIdentities.AsNoTracking().Select(x => x.OriginId).SingleAsync(token);
        var path = await context.MediaFiles.AsNoTracking().Where(x => x.Id == selection.FileId)
            .Select(x => x.NormalizedPath).SingleOrDefaultAsync(token)
            ?? throw new DbUpdateConcurrencyException("The probe source file no longer exists.");
        var result = new ProbeConfirmation(selection, DatabaseKey, origin, path,
            await FingerprintAsync(selection, path, token));
        if (owned is not null) await owned.CommitAsync(token);
        return result;
    }

    internal async Task<ImportProbeConfirmation> ReadImportAsync(ImportProbeTargetSelection selection,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(selection);
        if (context.HasPendingChanges)
            throw new InvalidOperationException("Save pending edits before confirming an import path.");
        var normalized = selection with { Path = PathNormalizer.Normalize(selection.Path) };
        await using var owned = context.Database.CurrentTransaction is null
            ? await context.Database.BeginTransactionAsync(token) : null;
        var origin = await context.DatabaseIdentities.AsNoTracking().Select(x => x.OriginId).SingleAsync(token);
        var fileId = await FileLocationLookup.Files(context, [normalized.Path]).AsNoTracking()
            .Select(x => (Guid?)x.Id).SingleOrDefaultAsync(token);
        var result = new ImportProbeConfirmation(normalized, fileId, DatabaseKey, origin,
            await FingerprintAsync(fileId, normalized.ItemId, normalized.ExistingAlbumId,
                normalized.NewAlbumDraftId, normalized.Path, token));
        if (owned is not null) await owned.CommitAsync(token);
        return result;
    }

    internal async Task ValidateImportAsync(ImportProbeConfirmation original, ImportProbeTargetSelection selection,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(selection);
        if (context.HasPendingChanges)
            throw new InvalidOperationException("Save pending edits before validating an import path.");
        if (context.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Import confirmation validation requires a write transaction.");
        var normalized = selection with { Path = PathNormalizer.Normalize(selection.Path) };
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        if (original.Selection != normalized || !comparer.Equals(DatabaseKey, original.DatabaseKey) ||
            original.DatabaseId != await context.DatabaseIdentities.AsNoTracking().Select(x => x.OriginId).SingleAsync(token))
            throw new InvalidOperationException("The import confirmation belongs to another database or target selection.");
        if (!StringComparer.Ordinal.Equals(original.Fingerprint,
            await FingerprintAsync(original.FileId, normalized.ItemId, normalized.ExistingAlbumId,
                normalized.NewAlbumDraftId, normalized.Path, token)))
            throw new DbUpdateConcurrencyException("The import path, file identity, owners or selected targets changed after confirmation.");
    }

    internal async Task ValidateAsync(ProbeConfirmation original, ProbeTargetSelection selection,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(original);
        if (context.HasPendingChanges)
            throw new InvalidOperationException("Save pending edits before validating a probe target.");
        if (context.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Probe confirmation validation requires a write transaction.");
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        if (original.Selection != selection || !comparer.Equals(DatabaseKey, original.DatabaseKey) ||
            original.DatabaseId != await context.DatabaseIdentities.AsNoTracking().Select(x => x.OriginId).SingleAsync(token))
            throw new InvalidOperationException("The probe confirmation belongs to another database or target selection.");
        if (!StringComparer.Ordinal.Equals(original.Fingerprint,
            await FingerprintAsync(selection, original.OriginalPath, token)))
            throw new DbUpdateConcurrencyException("The probe file, owners, hierarchy or library state changed after confirmation.");
    }

    private Task<string> FingerprintAsync(ProbeTargetSelection selection, string originalPath, CancellationToken token) =>
        FingerprintAsync(selection.FileId, selection.ItemId, selection.ExistingAlbumId,
            selection.NewAlbumDraftId, originalPath, token);

    private async Task<string> FingerprintAsync(Guid? fileId, Guid? itemId, Guid? existingAlbumId,
        Guid? newAlbumDraftId, string originalPath, CancellationToken token)
    {
        var file = await context.MediaFiles.AsNoTracking().Where(x => x.Id == fileId)
            .Select(x => new { x.Id, x.NormalizedPath, x.ContentRevision }).SingleOrDefaultAsync(token);
        var inventory = await ImportInventorySnapshotReader.ReadAsync(context, [originalPath], [], [], token);
        // Even an absent file will be placed under the longest matching storage root.
        // Root creation, relocation or revision changes must invalidate that original choice.
        var locationRoots = await context.StorageRoots.AsNoTracking()
            .Where(root => originalPath.StartsWith(root.NormalizedPath))
            .OrderBy(root => root.Id).Select(root => new { root.Id, root.NormalizedPath, root.Revision }).ToListAsync(token);
        var ids = (await context.VersionParts.AsNoTracking().Where(x => x.FileId == fileId)
            .Select(x => x.Version.ItemId).Distinct().ToListAsync(token)).ToHashSet();
        foreach (var id in new[] { itemId, existingAlbumId, newAlbumDraftId })
            if (id is { } value) ids.Add(value);
        // Include every direct ancestor. Missing selected IDs remain in RequestedItems,
        // so a draft or previously absent target appearing invalidates the confirmation.
        var frontier = ids.ToArray();
        while (frontier.Length > 0)
        {
            var next = new List<Guid>();
            foreach (var batch in frontier.Chunk(400))
                foreach (var parent in await context.MediaMemberships.AsNoTracking().Where(x => batch.Contains(x.ChildId))
                    .Select(x => x.ParentId).ToListAsync(token))
                    if (ids.Add(parent)) next.Add(parent);
            frontier = next.ToArray();
        }
        var items = new SortedDictionary<Guid, string>();
        var inclusions = new SortedDictionary<Guid, string>();
        var libraryIds = new HashSet<Guid>();
        foreach (var batch in ids.Chunk(400))
        {
            var rows = await context.MediaItems.AsNoTracking().Where(x => batch.Contains(x.Id))
                .Select(x => new { x.Id, x.Revision, x.Kind,
                    Parent = x.Membership == null ? (Guid?)null : x.Membership.ParentId,
                    ParentOrder = x.Membership == null ? (int?)null : x.Membership.SortOrder }).ToListAsync(token);
            foreach (var row in rows) items.Add(row.Id, Hash(row));
            var memberships = await context.LibraryMemberships.AsNoTracking().Where(x => batch.Contains(x.ItemId))
                .OrderBy(x => x.ItemId).ThenBy(x => x.LibraryId)
                .Select(x => new { x.ItemId, x.LibraryId }).ToListAsync(token);
            foreach (var group in memberships.GroupBy(x => x.ItemId)) inclusions.Add(group.Key, Hash(group.ToArray()));
            foreach (var row in memberships) libraryIds.Add(row.LibraryId);
        }
        var libraries = new SortedDictionary<Guid, string>();
        foreach (var batch in libraryIds.Chunk(400))
            foreach (var row in await context.MediaLibraries.AsNoTracking().Where(x => batch.Contains(x.Id))
                .Select(x => new { x.Id, x.Revision, x.ItemKind }).ToListAsync(token)) libraries.Add(row.Id, Hash(row));
        return Hash(new { Selection = new { fileId, itemId, existingAlbumId, newAlbumDraftId }, File = file, Inventory = inventory, LocationRoots = locationRoots,
            RequestedItems = ids.Order().ToArray(), Items = items, Inclusions = inclusions, Libraries = libraries });
    }

    private static string Hash<T>(T value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
}
