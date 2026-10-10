using Koukei.Application;
using Koukei.Application.Services;
using Koukei.Tests.Shared;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.Application.Tests;

public sealed class DataMaintenanceBusTests
{
    [Fact]
    public async Task Failed_phase_does_not_stop_other_phases_and_each_scope_is_disposed()
    {
        using var temp = new TempDirectory("maintenance");
        var state = new State { FailCache = true };
        await using var services = Services(temp.Path, state);
        var result = await services.GetRequiredService<IDataMaintenanceBus>().RunOnceAsync(TestContext.Current.CancellationToken);
        Assert.Equal(3, result.Count);
        Assert.IsType<IOException>(result[0].Error);
        Assert.Equal(3, result[1].RemovedCount); Assert.Null(result[1].Error);
        Assert.Equal(8, result[2].RemovedCount); Assert.Null(result[2].Error);
        Assert.Equal(3, state.ScopesCreated); Assert.Equal(3, state.ScopesDisposed);
    }

    [Fact]
    public async Task Cancellation_stops_the_cycle_and_releases_the_gate_for_a_later_cycle()
    {
        using var temp = new TempDirectory("maintenance-cancel");
        using var canceled = new CancellationTokenSource();
        var state = new State { CancelCache = canceled };
        await using var services = Services(temp.Path, state);
        var maintenance = services.GetRequiredService<IDataMaintenanceBus>();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => maintenance.RunOnceAsync(canceled.Token));
        Assert.Equal(1, state.ScopesCreated); Assert.Equal(1, state.ScopesDisposed);
        state.CancelCache = null;
        Assert.Equal(3, (await maintenance.RunOnceAsync(TestContext.Current.CancellationToken)).Count);
        Assert.Equal(4, state.ScopesDisposed);
    }

    [Fact]
    public async Task Background_loop_runs_immediately_and_cancels_while_waiting_without_another_cycle()
    {
        using var temp = new TempDirectory("maintenance-loop");
        using var cancellation = new CancellationTokenSource();
        var state = new State();
        await using var services = Services(temp.Path, state);
        var reports = new List<DataMaintenancePhaseResult>();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => services.GetRequiredService<IDataMaintenanceBus>().RunAsync(result =>
        {
            reports.Add(result);
            if (reports.Count == 3) cancellation.Cancel();
        }, cancellation.Token));
        Assert.Equal(Enum.GetValues<DataMaintenancePhase>(), reports.Select(value => value.Phase));
        Assert.Equal(3, state.ScopesCreated); Assert.Equal(3, state.ScopesDisposed);
    }

    private static ServiceProvider Services(string path, State state) => new ServiceCollection()
        .AddKoukeiDerivedCache(path).AddSingleton(state).AddScoped<ScopeMarker>()
        .AddScoped<IDerivedCacheMaintenanceBus, Cache>().AddScoped<IArtworkMaintenanceBus, Artwork>()
        .AddScoped<IDataRetentionBus, Retention>().BuildServiceProvider();

    private sealed class State
    {
        public bool FailCache; public CancellationTokenSource? CancelCache;
        public int ScopesCreated; public int ScopesDisposed;
    }
    private sealed class ScopeMarker : IDisposable
    {
        private readonly State state;
        public ScopeMarker(State state) { this.state = state; state.ScopesCreated++; }
        public void Dispose() => state.ScopesDisposed++;
    }
    private sealed class Cache(State state, ScopeMarker marker) : IDerivedCacheMaintenanceBus
    {
        public Task<DerivedCacheTrimResult> TrimAsync(CancellationToken cancellationToken = default)
        {
            _ = marker;
            state.CancelCache?.Cancel(); cancellationToken.ThrowIfCancellationRequested();
            if (state.FailCache) throw new IOException("Injected cache failure");
            return Task.FromResult(new DerivedCacheTrimResult(0, 2, 0));
        }
        public Task<DerivedCacheCleanupResult> ClearAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task RecordAccessAsync(string path, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task PublishAsync(string path, ReadOnlyMemory<byte> content, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<string?> GenerateAsync(string path, Func<string, CancellationToken, Task<string?>> generate, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
    private sealed class Artwork(ScopeMarker marker) : IArtworkMaintenanceBus
    {
        public Task<ArtworkMaintenanceResult> CollectAsync(CancellationToken cancellationToken = default)
        { _ = marker; return Task.FromResult(new ArtworkMaintenanceResult(1, 0, 0, 2)); }
    }
    private sealed class Retention(ScopeMarker marker) : IDataRetentionBus
    {
        public Task<DataRetentionResult> CollectAsync(CancellationToken cancellationToken = default)
        { _ = marker; return Task.FromResult(new DataRetentionResult(1, 1, 1, 1, 1, 1, 1, 1)); }
    }
}
