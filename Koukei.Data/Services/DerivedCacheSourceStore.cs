using Koukei.Data.Entities;
using Koukei.Data.Enums;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Data.Services;

internal sealed record DerivedCacheSource(Guid Id, long ContentRevision);

internal sealed class DerivedCacheSourceStore(KoukeiDbContext context)
{
    public async Task<DerivedCacheSource> ResolveFileAsync(string path, CancellationToken token = default)
    {
        if (context.Database.CurrentTransaction is not null || context.HasPendingChanges)
            throw new InvalidOperationException("Cache source registration requires an independent unit of work.");
        var fullPath = Path.GetFullPath(path);
        var facts = new FileInfo(fullPath);
        if (!facts.Exists) throw new FileNotFoundException("The cache source is missing.", fullPath);
        // Read physical facts before acquiring SQLite's write lock. Never probe or decode inside the transaction.
        var size = facts.Length;
        var modified = FileFactPrecision.Normalize(new DateTimeOffset(facts.LastWriteTimeUtc));
        var created = FileFactPrecision.Normalize(new DateTimeOffset(facts.CreationTimeUtc));
        var normalized = PathNormalizer.Normalize(fullPath);
        var current = await FileLocationLookup.Files(context, [normalized]).AsNoTracking()
            .Select(file => new { file.Id, file.ContentRevision, file.FileSize, file.FileModifiedAt, file.FileCreatedAt }).SingleOrDefaultAsync(token);
        if (current is not null && current.FileSize == size && current.FileModifiedAt == modified && current.FileCreatedAt == created)
            return new(current.Id, current.ContentRevision);
        await using var transaction = await context.Database.BeginTransactionAsync(token);
        try
        {
            var file = await FileLocationLookup.Files(context, [normalized]).SingleOrDefaultAsync(token);
            if (file is null)
            {
                file = new MediaFile { Path = fullPath, Availability = MediaFileAvailability.Unmanaged };
                context.Add(file);
            }
            else await context.Entry(file).ReloadAsync(token);
            file.FileSize = size; file.FileModifiedAt = modified; file.FileCreatedAt = created;
            await context.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
            return new(file.Id, file.ContentRevision);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            context.ChangeTracker.Clear();
            throw;
        }
    }
}
