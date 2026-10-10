using Koukei.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Data.Services;

internal sealed record StorageLocationState(Guid Id, string Path, long Revision, int FileCount, bool HasChanges = false)
{ internal StorageRelocationSource? Original { get; init; } }

/// <summary>Changes recorded locations only. Physical media and sidecars are never moved.</summary>
internal sealed class StorageLocationStore(KoukeiDbContext context)
{
    /// <param name="internalDirectory">The app's own derived-cache folder. Generated thumbnails are recorded as
    /// files, so locations holding only those are hidden and their files are not counted.</param>
    public async Task<List<StorageLocationState>> ReadAsync(string? afterPath, Guid? afterId, int take, CancellationToken token,
        string? internalDirectory = null)
    {
        await using var owned = context.Database.CurrentTransaction is null ? await context.Database.BeginTransactionAsync(token) : null;
        var query = context.StorageRoots.AsNoTracking();
        var internalPrefix = internalDirectory is null ? null : PathNormalizer.Normalize(internalDirectory) + Path.DirectorySeparatorChar;
        if (internalPrefix is not null)
            query = query.Where(root => !root.Files.Any() ||
                root.Files.Any(file => !(root.NormalizedPath + file.NormalizedRelativePath).StartsWith(internalPrefix)));
        if (afterPath is not null)
        {
            var id = afterId ?? throw new ArgumentException("Missing cursor ID.");
            query = query.Where(root => SqliteQueryFunctions.AfterText(root.Path, afterPath) ||
                root.Path == afterPath && SqliteQueryFunctions.AfterId(root.Id, id));
        }
        var rows = await query.OrderBy(root => root.Path).ThenBy(root => root.Id).Take(take + 1)
            .Select(root => new StorageLocationState(root.Id, root.Path, root.Revision, internalPrefix == null ? root.Files.Count :
                root.Files.Count(file => !(root.NormalizedPath + file.NormalizedRelativePath).StartsWith(internalPrefix)), false)).ToListAsync(token);
        for (var i = 0; i < rows.Count; i++) rows[i] = rows[i] with { Original = await ReadRelocationSourceAsync(rows[i].Id, rows[i].Revision, token) };
        if (owned is not null) await owned.CommitAsync(token);
        return rows;
    }

    internal Task<StorageRelocationSource> ReadRelocationSourceAsync(Guid id, long revision, CancellationToken token = default) =>
        new StorageRelocationConfirmationService(context).ReadAsync(id, revision, token);

    internal async Task<StorageRelocationConfirmation> ConfirmRelocationAsync(StorageRelocationSource original, string path, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(original);
        var canonical = ValidatePath(path);
        if (context.HasPendingChanges) throw new InvalidOperationException("Save pending edits before confirming relocation.");
        await using var owned = context.Database.CurrentTransaction is null ? await context.Database.BeginTransactionAsync(token) : null;
        var confirmations = new StorageRelocationConfirmationService(context);
        await confirmations.ValidateSourceAsync(original, token);
        var result = new StorageRelocationConfirmation(original, canonical, await confirmations.TargetFingerprintAsync(original, canonical, token));
        if (owned is not null) await owned.CommitAsync(token);
        return result;
    }

    public async Task<StorageLocationState> RegisterAsync(string path, CancellationToken token)
    {
        var canonical = ValidatePath(path);
        var key = Key(canonical);
        return await WriteAsync(async () =>
        {
            var existing = await context.StorageRoots.SingleOrDefaultAsync(root => root.NormalizedPath == key, token);
            if (existing is not null)
            {
                return await StateAsync(existing.Id, token);
            }
            var ancestors = (await context.StorageRoots.AsNoTracking().ToListAsync(token))
                .Where(root => key.StartsWith(root.NormalizedPath, StringComparison.Ordinal)).ToArray();
            var created = new StorageRoot { Path = canonical };
            context.Add(created); await context.SaveChangesAsync(token);
            // Rebase only files currently under an ancestor root. Nested roots remain independent.
            foreach (var ancestor in ancestors)
            {
                var prefix = key[ancestor.NormalizedPath.Length..];
                var prefixLength = prefix.EnumerateRunes().Count();
                var offset = prefixLength + 1;
                var count = await context.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE MediaFiles SET StorageRootId={created.Id}, RelativePath=substr(RelativePath,{offset}),
                        NormalizedRelativePath=substr(NormalizedRelativePath,{offset})
                    WHERE StorageRootId={ancestor.Id} AND substr(NormalizedRelativePath,1,{prefixLength})={prefix}
                    """, token);
                if (count > 0)
                    await context.StorageRoots.Where(root => root.Id == ancestor.Id)
                        .ExecuteUpdateAsync(set => set.SetProperty(root => root.Revision, root => root.Revision + 1), token);
            }
            return (await StateAsync(created.Id, token)) with { HasChanges = true };
        }, token);
    }

    public async Task<StorageLocationState> RelocateAsync(StorageRelocationConfirmation original, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(original);
        var id = original.Source.Id;
        var expectedRevision = original.Source.Revision;
        var canonical = original.TargetPath;
        return await WriteAsync(async () =>
        {
            var confirmations = new StorageRelocationConfirmationService(context);
            await confirmations.ValidateSourceAsync(original.Source, token);
            if (original.TargetFingerprint != await confirmations.TargetFingerprintAsync(original.Source, canonical, token))
                throw new DbUpdateConcurrencyException("The relocation destination inventory changed after confirmation.");
            var root = await context.StorageRoots.SingleOrDefaultAsync(root => root.Id == id, token)
                ?? throw new KeyNotFoundException("The storage root no longer exists.");
            if (root.Revision != expectedRevision) throw new DbUpdateConcurrencyException("The storage root changed.");
            var changed = root.Path != canonical;
            if (changed)
            {
                var previous = root.Path;
                var oldKey = root.NormalizedPath;
                var newKey = Key(canonical);
                if (oldKey != newKey && (oldKey.StartsWith(newKey, StringComparison.Ordinal) || newKey.StartsWith(oldKey, StringComparison.Ordinal)))
                    throw new ArgumentException("The source and destination must not contain one another.", nameof(original));
                var nested = (await context.StorageRoots.ToListAsync(token))
                    .Where(value => value.Id != id && value.NormalizedPath.StartsWith(oldKey, StringComparison.Ordinal)).ToArray();
                var libraryRoots = await context.MediaLibraryRoots.ToListAsync(token);
                var outside = libraryRoots.Where(library => !IsWithin(oldKey, library.Path)).Select(library => library.Id).ToArray();
                var affected = nested.Select(child => child.Id).Append(id).ToArray();
                if (await context.MediaFiles.AnyAsync(file => affected.Contains(file.StorageRootId) && file.Discovery!.RootId != null && outside.Contains(file.Discovery!.RootId.Value), token))
                    throw new InvalidOperationException("Move the complete library root instead of only part of a scanned library.");
                foreach (var library in libraryRoots.Where(library => IsWithin(oldKey, library.Path)))
                {
                    var relative = Path.GetRelativePath(previous, library.Path);
                    library.Path = relative == "." ? Path.TrimEndingDirectorySeparator(canonical) : Path.Combine(canonical, relative);
                    var owner = await context.MediaLibraries.SingleAsync(value => value.Id == library.MediaLibraryId, token);
                    context.Entry(owner).Property(value => value.Revision).IsModified = true;
                }
                foreach (var child in nested)
                    child.Path = Path.Combine(canonical, Path.GetRelativePath(previous, child.Path));
                root.Path = canonical;
                await context.SaveChangesAsync(token);
            }
            return (await StateAsync(id, token)) with { HasChanges = changed };
        }, token);
    }

    private async Task<StorageLocationState> WriteAsync(Func<Task<StorageLocationState>> action, CancellationToken token)
    {
        if (context.HasPendingChanges) throw new InvalidOperationException("Finish pending changes before managing storage roots.");
        context.ChangeTracker.Clear();
        await using var owned = context.Database.CurrentTransaction is null ? await context.Database.BeginTransactionAsync(token) : null;
        var transaction = owned ?? context.Database.CurrentTransaction!;
        var savepoint = "storage_" + Guid.NewGuid().ToString("N");
        if (owned is null) await transaction.CreateSavepointAsync(savepoint, token);
        try
        {
            var result = await action();
            if (owned is not null) await transaction.CommitAsync(token);
            else await transaction.ReleaseSavepointAsync(savepoint, token);
            return result;
        }
        catch
        {
            if (owned is not null) await transaction.RollbackAsync(CancellationToken.None);
            else
            {
                await transaction.RollbackToSavepointAsync(savepoint, CancellationToken.None);
                await transaction.ReleaseSavepointAsync(savepoint, CancellationToken.None);
            }
            throw;
        }
        finally { context.ChangeTracker.Clear(); }
    }

    private async Task<StorageLocationState> StateAsync(Guid id, CancellationToken token)
    {
        var state = await context.StorageRoots.AsNoTracking().Where(root => root.Id == id)
            .Select(root => new StorageLocationState(root.Id, root.Path, root.Revision, root.Files.Count, false)).SingleAsync(token);
        return state with { Original = await ReadRelocationSourceAsync(id, state.Revision, token) };
    }

    private static bool IsWithin(string rootKey, string path) => Key(FileLocationPreparation.RootPath(path)).StartsWith(rootKey, StringComparison.Ordinal);
    private static string Key(string path) => OperatingSystem.IsWindows() ? path.ToUpperInvariant() : path;
    private static string ValidatePath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("An absolute folder path is required.", nameof(path));
        return FileLocationPreparation.RootPath(path);
    }
}
