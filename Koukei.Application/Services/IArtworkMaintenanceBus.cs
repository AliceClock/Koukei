namespace Koukei.Application.Services;

public sealed record ArtworkMaintenanceResult(int RemovedAssetCount, int DeferredCount, int RecoveredFileCount, int OrphanFileCount);

public interface IArtworkMaintenanceBus
{
    Task<ArtworkMaintenanceResult> CollectAsync(CancellationToken cancellationToken = default);
}

internal sealed class ArtworkMaintenanceBus(Koukei.Data.Services.ArtworkMaintenanceService maintenance) : IArtworkMaintenanceBus
{
    public async Task<ArtworkMaintenanceResult> CollectAsync(CancellationToken cancellationToken = default)
    {
        var result = await maintenance.CollectAsync(cancellationToken);
        return new(result.Removed, result.Deferred, result.Recovered, result.OrphanFiles);
    }
}
