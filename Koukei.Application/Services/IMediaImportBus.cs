using Koukei.Application.Models;

namespace Koukei.Application.Services;

/// <summary>Atomic local-media import boundary.</summary>
public interface IMediaImportBus
{
    /// <summary>Resolves existing local paths before an in-memory import is committed.</summary>
    Task<MediaImportPreflight> PreflightAsync(
        MediaImportPreflightRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>Reads target and ancestor versions consistently before confirmation; never applies metadata.</summary>
    Task<MediaImportTargetSnapshot> ReadTargetSnapshotAsync(
        MediaImportCommitRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>Commits one fully probed candidate as an independent transaction.</summary>
    Task<MediaImportCommitResult> CommitAsync(
        MediaImportCommitRequest request,
        CancellationToken cancellationToken = default);

}
