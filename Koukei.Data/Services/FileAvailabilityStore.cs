using Koukei.Data.Enums;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Data.Services;

internal sealed record AvailabilityRoot(Guid Id, string Path, long Revision);
internal sealed record AvailabilityFile(Guid Id, Guid RootId, string RelativePath, long ContentRevision,
    MediaFileAvailability Availability, DateTimeOffset? MissingSince);
internal sealed record AvailabilitySnapshot(Guid RootId, IReadOnlyList<AvailabilityRoot> Roots, IReadOnlyList<AvailabilityFile> Files);
internal sealed record FileAvailabilityObservation(Guid Id, bool? Exists);
internal sealed record FileAvailabilityChanges(int Missing, int Restored);

/// <summary>Physical checks run outside transactions; their complete snapshot is validated before applying.</summary>
internal sealed class FileAvailabilityStore(KoukeiDbContext context)
{
    public async Task<AvailabilitySnapshot> ReadAsync(Guid rootId, long expectedRevision, CancellationToken token)
    {
        if (rootId == Guid.Empty || expectedRevision < 1) throw new ArgumentException("A saved root and revision are required.");
        RequireClean();
        await using var transaction = await context.Database.BeginTransactionAsync(token);
        var root = await context.StorageRoots.AsNoTracking().SingleOrDefaultAsync(r => r.Id == rootId, token)
            ?? throw new DbUpdateConcurrencyException("The storage root no longer exists.");
        if (root.Revision != expectedRevision) throw new DbUpdateConcurrencyException("The storage root changed.");
        var roots = await context.StorageRoots.AsNoTracking()
            .Where(r => r.Id == rootId || r.NormalizedPath.StartsWith(root.NormalizedPath))
            .OrderBy(r => r.Id).Select(r => new AvailabilityRoot(r.Id, r.Path, r.Revision)).ToListAsync(token);
        var files = await ReadFilesAsync(roots.Select(r => r.Id).ToArray(), token);
        await transaction.CommitAsync(token);
        return new(rootId, roots, files);
    }

    public async Task<FileAvailabilityChanges> ApplyAsync(AvailabilitySnapshot snapshot,
        IReadOnlyList<FileAvailabilityObservation> observations, CancellationToken token)
    {
        RequireClean();
        if (observations.Count != snapshot.Files.Count || observations.Select(o => o.Id).Distinct().Count() != observations.Count ||
            !observations.Select(o => o.Id).Order().SequenceEqual(snapshot.Files.Select(f => f.Id).Order()))
            throw new ArgumentException("Every snapshotted file must have exactly one observation.");
        await using var transaction = await context.Database.BeginTransactionAsync(token);
        try
        {
            var rootIds = snapshot.Roots.Select(r => r.Id).ToArray();
            var owner = await context.StorageRoots.AsNoTracking().SingleOrDefaultAsync(r => r.Id == snapshot.RootId, token)
                ?? throw new DbUpdateConcurrencyException("The storage root no longer exists.");
            var roots = await context.StorageRoots.AsNoTracking().Where(r => r.Id == owner.Id || r.NormalizedPath.StartsWith(owner.NormalizedPath))
                .OrderBy(r => r.Id).Select(r => new AvailabilityRoot(r.Id, r.Path, r.Revision)).ToListAsync(token);
            var current = await ReadFilesAsync(rootIds, token);
            if (!roots.SequenceEqual(snapshot.Roots) || !current.SequenceEqual(snapshot.Files))
                throw new DbUpdateConcurrencyException("The recorded files or their locations changed during the check.");
            var observed = observations.ToDictionary(o => o.Id);
            var missing = 0; var restored = 0; var now = DateTimeOffset.UtcNow;
            foreach (var file in current)
            {
                var exists = observed[file.Id].Exists;
                if (exists is null || file.Availability == MediaFileAvailability.Excluded) continue;
                if (exists == false && file.Availability != MediaFileAvailability.Missing)
                {
                    await context.MediaFiles.Where(f => f.Id == file.Id).ExecuteUpdateAsync(set => set
                        .SetProperty(f => f.Availability, MediaFileAvailability.Missing)
                        .SetProperty(f => f.MissingSince, file.MissingSince ?? now), token);
                    missing++;
                }
                else if (exists == true && file.Availability == MediaFileAvailability.Missing)
                {
                    await context.MediaFiles.Where(f => f.Id == file.Id).ExecuteUpdateAsync(set => set
                        .SetProperty(f => f.Availability, MediaFileAvailability.Available)
                        .SetProperty(f => f.MissingSince, (DateTimeOffset?)null), token);
                    restored++;
                }
            }
            await transaction.CommitAsync(token);
            return new(missing, restored);
        }
        catch { await transaction.RollbackAsync(CancellationToken.None); throw; }
    }

    private Task<List<AvailabilityFile>> ReadFilesAsync(Guid[] roots, CancellationToken token) =>
        context.MediaFiles.IgnoreAutoIncludes().AsNoTracking().Where(f => roots.Contains(f.StorageRootId))
            .OrderBy(f => f.Id).Select(f => new AvailabilityFile(f.Id, f.StorageRootId, f.RelativePath,
                f.ContentRevision, f.Availability, f.MissingSince)).ToListAsync(token);

    private void RequireClean()
    {
        if (context.Database.CurrentTransaction is not null || context.HasPendingChanges)
            throw new InvalidOperationException("Finish pending edits before checking physical files.");
        context.ChangeTracker.Clear();
    }
}
