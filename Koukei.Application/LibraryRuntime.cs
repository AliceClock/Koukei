using Koukei.Application.Workspaces;
using Microsoft.Extensions.DependencyInjection;
using Koukei.Application.Services;

namespace Koukei.Application;

public interface ILibraryRuntime : IAsyncDisposable
{
    Task InitializeAsync(CancellationToken cancellationToken = default);
    Task StopAsync(CancellationToken cancellationToken = default);
}

internal sealed class LibraryRuntime(MetadataRefreshCoordinator metadata,
    MediaOrganizationSuggestionCoordinator organization, IServiceScopeFactory scopes) : ILibraryRuntime
{
    private readonly object _gate = new();
    private Task? _initialization;
    private Task? _stop;
    public Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_stop is not null, this);
            return (_initialization ??= InitializeCoreAsync()).WaitAsync(cancellationToken);
        }
    }
    private async Task InitializeCoreAsync()
    {
        using (var scope = scopes.CreateScope())
            await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync().ConfigureAwait(false);
        await metadata.InitializeAsync().ConfigureAwait(false);
        await organization.InitializeAsync().ConfigureAwait(false);
    }
    public Task StopAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate) return (_stop ??= StopCoreAsync()).WaitAsync(cancellationToken);
    }
    private async Task StopCoreAsync()
    {
        if (_initialization is { } initialization)
            try { await initialization.ConfigureAwait(false); } catch { }
        try { await metadata.StopAsync().ConfigureAwait(false); }
        finally { await organization.StopAsync().ConfigureAwait(false); }
    }
    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);
}
