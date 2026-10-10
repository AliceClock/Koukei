using Koukei.Application.Models;
using Koukei.Data.Services;
using Koukei.Data;
using StorageRelocationSource = Koukei.Application.Models.StorageRelocationSource;
using StorageRelocationConfirmation = Koukei.Application.Models.StorageRelocationConfirmation;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Application.Services;

internal sealed class StorageLocationBus(StorageLocationStore store, MediaContentChangeNotifier changes, KoukeiDbContext context,
    IServiceProvider services) : IStorageLocationBus
{
    // Generated thumbnails live in the derived cache; they are not locations the user manages.
    private readonly string? _cacheDirectory = (services.GetService(typeof(DerivedCacheMaintenanceService)) as DerivedCacheMaintenanceService)?.Root;

    public async Task<StorageLocationPage> GetAsync(StorageLocationCursor? cursor = null, CancellationToken cancellationToken = default)
    {
        if (cursor is { } value && (value.Id == Guid.Empty || string.IsNullOrWhiteSpace(value.Path))) throw new ArgumentException("Invalid cursor.", nameof(cursor));
        var rows = await store.ReadAsync(cursor?.Path, cursor?.Id, 60, cancellationToken, _cacheDirectory);
        var items = rows.Take(60).Select(Map).ToArray();
        return new(items, rows.Count > 60 ? new(items[^1].Path, items[^1].Id) : null);
    }

    public Task<StorageLocation> RegisterAsync(string path, CancellationToken cancellationToken = default) =>
        SaveAsync(() => store.RegisterAsync(path, cancellationToken));

    public async Task<StorageRelocationConfirmation> ConfirmRelocationAsync(StorageRelocationSource original,
        string path, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(original);
        if (original.Payload is not Koukei.Data.Services.StorageRelocationSource data || original.Id != data.Id || original.Revision != data.Revision)
            throw new ArgumentException("The relocation source is invalid.", nameof(original));
        try
        {
            var confirmed = await store.ConfirmRelocationAsync(data, path, cancellationToken);
            return new(original.Id, original.Revision, confirmed.TargetPath, confirmed);
        }
        catch (DbUpdateConcurrencyException) { throw new StorageLocationConflictException(); }
    }

    public Task<StorageLocation> RelocateAsync(StorageRelocationConfirmation original, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(original);
        if (original.Payload is not Koukei.Data.Services.StorageRelocationConfirmation data || original.Id != data.Source.Id)
            throw new ArgumentException("The relocation confirmation is invalid.", nameof(original));
        return SaveAsync(() => store.RelocateAsync(data, cancellationToken));
    }

    private async Task<StorageLocation> SaveAsync(Func<Task<StorageLocationState>> action)
    {
        var ownsCommit = context.Database.CurrentTransaction is null;
        StorageLocationState saved;
        try { saved = await action(); }
        catch (DbUpdateConcurrencyException) { throw new StorageLocationConflictException(); }
        catch (DbUpdateException error) when (error.InnerException is SqliteException { SqliteErrorCode: 19 }) { throw new StorageLocationConflictException(); }
        if (ownsCommit && saved.HasChanges) changes.Publish();
        return Map(saved);
    }
    private static StorageLocation Map(StorageLocationState state) => new(state.Id, state.Path, state.Revision, state.FileCount)
    { Original = state.Original is { } original ? new(original.Id, original.Revision, original) : null };
}
