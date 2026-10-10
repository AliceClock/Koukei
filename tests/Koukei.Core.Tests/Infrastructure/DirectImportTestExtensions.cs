using Koukei.Data.Dtos;
using Koukei.Data.Services;

namespace Koukei.Core.Tests.Infrastructure;

internal static class DirectImportTestExtensions
{
    // Explicit test setup for behavior tests. Production saves never prepare a snapshot.
    public static async Task<DirectMediaImportCommitResult> CommitPreparedAsync(this MediaImportService service,
        DirectMediaImportRequest request, CancellationToken token = default)
    {
        var prepared = request with { ExpectedTargets = await service.ReadTargetSnapshotAsync(request, token) };
        return await service.CommitDirectAsync(prepared, token);
    }
}
