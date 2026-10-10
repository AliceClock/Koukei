namespace Koukei.Application.Services;

public sealed record DerivedCacheCleanupResult(bool Existed, int FileCount, int InUseCount);
public sealed record DerivedCacheTrimResult(long RemainingBytes, int FileCount, int InUseCount);

public interface IDerivedCacheMaintenanceBus
{
    Task<DerivedCacheCleanupResult> ClearAsync(CancellationToken cancellationToken = default);
    Task<DerivedCacheTrimResult> TrimAsync(CancellationToken cancellationToken = default);
    Task RecordAccessAsync(string path, CancellationToken cancellationToken = default);
    Task PublishAsync(string path, ReadOnlyMemory<byte> content, CancellationToken cancellationToken = default);
    Task<string?> GenerateAsync(string path, Func<string, CancellationToken, Task<string?>> generate, CancellationToken cancellationToken = default);
}

internal sealed class DerivedCacheMaintenanceBus(Koukei.Data.Services.DerivedCacheMaintenanceService cache) : IDerivedCacheMaintenanceBus
{
    public Task<string?> GenerateAsync(string path, Func<string, CancellationToken, Task<string?>> generate, CancellationToken cancellationToken = default) =>
        cache.GenerateAsync(path, generate, cancellationToken);

    public Task PublishAsync(string path, ReadOnlyMemory<byte> content, CancellationToken cancellationToken = default) =>
        cache.PublishAsync(path, content, cancellationToken);

    public Task RecordAccessAsync(string path, CancellationToken cancellationToken = default) =>
        cache.RecordAccessAsync(path, cancellationToken);

    public async Task<DerivedCacheTrimResult> TrimAsync(CancellationToken cancellationToken = default)
    {
        var result = await cache.TrimAsync(token: cancellationToken);
        return new(result.RemainingBytes, result.Deleted, result.InUse);
    }

    public async Task<DerivedCacheCleanupResult> ClearAsync(CancellationToken cancellationToken = default)
    {
        var result = await cache.ClearAsync(cancellationToken);
        return new(result.Existed, result.Deleted, result.InUse);
    }
}
