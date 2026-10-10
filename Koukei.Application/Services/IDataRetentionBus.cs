namespace Koukei.Application.Services;

public sealed record DataRetentionResult(int ProviderCaches, int RefreshItems, int RefreshJobs,
    int SuggestionItems, int SuggestionTasks, int ScanIssues, int Scans, int ScanRuns);

public interface IDataRetentionBus
{
    Task<DataRetentionResult> CollectAsync(CancellationToken cancellationToken = default);
}

internal sealed class DataRetentionBus(Koukei.Data.Services.DataRetentionService retention) : IDataRetentionBus
{
    public async Task<DataRetentionResult> CollectAsync(CancellationToken cancellationToken = default)
    {
        var result = await retention.CollectAsync(DateTimeOffset.UtcNow, cancellationToken);
        return new(result.ProviderCaches, result.RefreshItems, result.RefreshJobs, result.SuggestionItems,
            result.SuggestionTasks, result.ScanIssues, result.Scans, result.ScanRuns);
    }
}
