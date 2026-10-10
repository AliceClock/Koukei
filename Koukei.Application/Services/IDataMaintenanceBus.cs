using Microsoft.Extensions.DependencyInjection;

namespace Koukei.Application.Services;

public enum DataMaintenancePhase { DerivedCache, Artwork, Retention }
public sealed record DataMaintenancePhaseResult(DataMaintenancePhase Phase, int RemovedCount, Exception? Error = null);

public interface IDataMaintenanceBus
{
    Task<IReadOnlyList<DataMaintenancePhaseResult>> RunOnceAsync(CancellationToken cancellationToken = default);
    Task RunAsync(Action<DataMaintenancePhaseResult> report, CancellationToken cancellationToken);
}

internal sealed class DataMaintenanceBus(IServiceScopeFactory scopes) : IDataMaintenanceBus, IDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);

    public async Task<IReadOnlyList<DataMaintenancePhaseResult>> RunOnceAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            var results = new List<DataMaintenancePhaseResult>();
            foreach (var phase in Enum.GetValues<DataMaintenancePhase>())
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    // A failed asset/database operation must not leave tracked state in another phase.
                    using var scope = scopes.CreateScope();
                    var services = scope.ServiceProvider;
                    var removed = phase switch
                    {
                        DataMaintenancePhase.DerivedCache => (await services.GetRequiredService<IDerivedCacheMaintenanceBus>().TrimAsync(cancellationToken)).FileCount,
                        DataMaintenancePhase.Artwork => ArtworkCount(await services.GetRequiredService<IArtworkMaintenanceBus>().CollectAsync(cancellationToken)),
                        DataMaintenancePhase.Retention => RetentionCount(await services.GetRequiredService<IDataRetentionBus>().CollectAsync(cancellationToken)),
                        _ => throw new InvalidOperationException("Unknown maintenance phase.")
                    };
                    results.Add(new(phase, removed));
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch (Exception error) { results.Add(new(phase, 0, error)); }
            }
            return results;
        }
        finally { gate.Release(); }
    }

    public async Task RunAsync(Action<DataMaintenancePhaseResult> report, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        do
        {
            foreach (var result in await RunOnceAsync(cancellationToken)) report(result);
        } while (await timer.WaitForNextTickAsync(cancellationToken));
    }

    private static int ArtworkCount(ArtworkMaintenanceResult value) => value.RemovedAssetCount + value.OrphanFileCount;
    private static int RetentionCount(DataRetentionResult value) => value.ProviderCaches + value.RefreshItems + value.RefreshJobs +
        value.SuggestionItems + value.SuggestionTasks + value.ScanIssues + value.Scans + value.ScanRuns;
    public void Dispose() => gate.Dispose();
}
