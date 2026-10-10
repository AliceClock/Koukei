using Koukei.Data;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Application.Services;

public sealed record DatabaseRebuildResult(string SourceDatabase, string ArchiveDirectory,
    string DestinationDirectory, Guid OriginId);
public sealed record DatabaseRetirementInfo(string SourceDatabase, string ArchiveDirectory, bool SourceExists);

public interface IDatabaseArchiveBus
{
    Task<DatabaseRetirementInfo?> GetRetirementInfoAsync(CancellationToken cancellationToken = default);
    Task<string> RetireRebuiltSourceAsync(CancellationToken cancellationToken = default);
    Task<DatabaseRebuildResult> PrepareRebuildAsync(string archiveDirectory, string destinationDirectory,
        IReadOnlyList<string>? additionalArtworkDirectories = null, CancellationToken cancellationToken = default);
    Task<Guid> GetOriginIdAsync(CancellationToken cancellationToken = default);
    Task<string> CreateAsync(string archiveDirectory, IReadOnlyList<string>? additionalArtworkDirectories = null,
        CancellationToken cancellationToken = default);
    Task<string> RestoreToNewDirectoryAsync(string archiveDirectory, string destinationDirectory,
        CancellationToken cancellationToken = default);
}

internal sealed class DatabaseArchiveBus(DatabaseArchiveService archives, KoukeiDataOptions options, KoukeiDbContext context) : IDatabaseArchiveBus
{
    public Task<DatabaseRetirementInfo?> GetRetirementInfoAsync(CancellationToken cancellationToken = default) =>
        Task.Run(async () =>
        {
            var preparation = await archives.ReadRebuildPreparationAsync(options.DatabasePath, cancellationToken);
            return preparation is null ? null : new DatabaseRetirementInfo(preparation.SourceDatabase,
                preparation.ArchiveDirectory, File.Exists(preparation.SourceDatabase));
        }, cancellationToken);

    public Task<string> RetireRebuiltSourceAsync(CancellationToken cancellationToken = default) =>
        Task.Run(() => archives.RetirePreparedSourceAsync(options.DatabasePath, cancellationToken), cancellationToken);

    public Task<DatabaseRebuildResult> PrepareRebuildAsync(string archiveDirectory, string destinationDirectory,
        IReadOnlyList<string>? additionalArtworkDirectories = null, CancellationToken cancellationToken = default) =>
        Task.Run(async () =>
        {
            var database = Path.GetFullPath(options.DatabasePath);
            var roots = new[] { Path.Combine(Path.GetDirectoryName(database)!, "Assets") }
                .Concat(additionalArtworkDirectories ?? []).ToArray();
            var result = await archives.PrepareRebuildAsync(database, roots, archiveDirectory, destinationDirectory, cancellationToken);
            return new DatabaseRebuildResult(result.SourceDatabase, result.ArchiveDirectory, result.DestinationDirectory, result.OriginId);
        }, cancellationToken);

    public Task<Guid> GetOriginIdAsync(CancellationToken cancellationToken = default) =>
        context.DatabaseIdentities.AsNoTracking().Select(identity => identity.OriginId).SingleAsync(cancellationToken);
    public Task<string> CreateAsync(string archiveDirectory, IReadOnlyList<string>? additionalArtworkDirectories = null,
        CancellationToken cancellationToken = default)
    {
        var database = Path.GetFullPath(options.DatabasePath);
        var roots = new[] { Path.Combine(Path.GetDirectoryName(database)!, "Assets") }
            .Concat(additionalArtworkDirectories ?? []).ToArray();
        // SQLite's backup API is synchronous; do not run it on the UI dispatcher.
        return Task.Run(() => archives.CreateAsync(database, roots, archiveDirectory, cancellationToken), cancellationToken);
    }

    public Task<string> RestoreToNewDirectoryAsync(string archiveDirectory, string destinationDirectory,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => archives.RestoreAsync(archiveDirectory, destinationDirectory, cancellationToken), cancellationToken);
}
