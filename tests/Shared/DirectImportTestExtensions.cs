using Koukei.Application.Models;
using Koukei.Application.Services;

namespace Koukei.Tests.Shared;

internal static class DirectImportTestExtensions
{
    public static async Task<MediaImportCommitResult> CommitPreparedAsync(this IMediaImportBus bus,
        MediaImportCommitRequest request, CancellationToken token = default) =>
        await bus.CommitAsync(request with { ExpectedTargets = await bus.ReadTargetSnapshotAsync(request, token) }, token);

    public static async Task<MediaImportCommitResult> CreatePreparedMediaAsync(this IMediaLifecycleBus lifecycle,
        IMediaImportBus imports, MediaImportCommitRequest request, CancellationToken token = default) =>
        await lifecycle.CreateMediaAsync(request with { ExpectedTargets = await imports.ReadTargetSnapshotAsync(request, token) }, token);
}
