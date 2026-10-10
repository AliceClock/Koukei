using Koukei.Application.Services;
using System.Threading;
using System.Threading.Tasks;

namespace Koukei.Application.Workspaces;

/// <summary>
/// Owns the process lifetime of durable metadata refresh jobs.
/// </summary>
public interface IMetadataRefreshCoordinator : IMetadataRefreshController
{
    event System.EventHandler<System.Guid>? JobChanged;
    /// <summary>
    /// Recovers durable job state after application startup. Work that belonged
    /// to a previous process is marked interrupted; it is never silently replayed.
    /// </summary>
    Task InitializeAsync(CancellationToken cancellationToken = default);
}
