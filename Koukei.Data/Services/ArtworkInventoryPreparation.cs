using Microsoft.EntityFrameworkCore;

namespace Koukei.Data.Services;

internal sealed record PreparedArtworkInventory(string DatabaseKey, Guid DatabaseId,
    string InventoryFingerprint, ArtworkFileObservation Observation);

internal sealed record ArtworkInventoryConfirmation(string DatabaseKey, Guid DatabaseId, string Fingerprint, string Path)
{
    internal PreparedArtworkInventory Observe() => new(DatabaseKey, DatabaseId, Fingerprint, ArtworkFileObservation.Capture(Path));
}

internal sealed class ArtworkInventoryPreparation(KoukeiDbContext context)
{
    private string DatabaseKey => context.Database.GetDbConnection().DataSource is "" or ":memory:"
        ? ":memory:" : Path.GetFullPath(context.Database.GetDbConnection().DataSource);

    internal async Task<PreparedArtworkInventory> PrepareAsync(string path, CancellationToken token)
    {
        if (context.HasPendingChanges) throw new InvalidOperationException("Save pending edits before preparing artwork inventory.");
        if (context.Database.CurrentTransaction is not null)
            throw new InvalidOperationException("Prepare artwork file facts before opening the write transaction.");
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path.Trim());
        ArtworkInventoryConfirmation confirmation;
        await using (var snapshot = await context.Database.BeginTransactionAsync(token))
        {
            confirmation = await ReadConfirmationAsync(fullPath, token);
            await snapshot.CommitAsync(token);
        }
        token.ThrowIfCancellationRequested();
        return confirmation.Observe();
    }

    internal async Task<ArtworkInventoryConfirmation> ReadConfirmationAsync(string path, CancellationToken token)
    {
        if (context.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Artwork inventory confirmation requires a snapshot transaction.");
        var origin = await context.DatabaseIdentities.AsNoTracking().Select(x => x.OriginId).SingleAsync(token);
        var fingerprint = await ImportInventorySnapshotReader.ReadAsync(context, [PathNormalizer.Normalize(path)], [], [], token);
        return new(DatabaseKey, origin, fingerprint, path);
    }

    internal async Task ValidateAsync(PreparedArtworkInventory prepared, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        if (context.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Artwork inventory validation requires a write transaction.");
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        if (!comparer.Equals(DatabaseKey, prepared.DatabaseKey) || prepared.DatabaseId !=
            await context.DatabaseIdentities.AsNoTracking().Select(x => x.OriginId).SingleAsync(token))
            throw new InvalidOperationException("The artwork inventory request belongs to another database.");
        var current = await ImportInventorySnapshotReader.ReadAsync(context,
            [PathNormalizer.Normalize(prepared.Observation.Path)], [], [], token);
        if (!StringComparer.Ordinal.Equals(current, prepared.InventoryFingerprint))
            throw new DbUpdateConcurrencyException("The artwork file inventory changed after preparation.");
    }
}
