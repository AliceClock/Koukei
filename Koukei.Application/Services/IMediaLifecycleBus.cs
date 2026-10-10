using Koukei.Application.Models;

namespace Koukei.Application.Services;

/// <summary>Application entry point for creation and deletion; domain services retain type-specific rules.</summary>
public interface IMediaLifecycleBus
{
    Task<MediaDeletionPreview> PreviewDeleteAsync(MediaDeletionRequest request, CancellationToken cancellationToken = default);
    Task<MediaDeletionResult> DeleteAsync(MediaDeletionRequest request, string previewToken, CancellationToken cancellationToken = default);
    Task<MediaImportCommitResult> CreateMediaAsync(MediaImportCommitRequest request, CancellationToken cancellationToken = default);
    Task<MediaLibraryImportResult> ImportFilesAsync(IReadOnlyList<ConfirmedFileImport> requests, CancellationToken cancellationToken = default);
    Task<MediaOrganizationCommitResult> CreateOrganizedMediaAsync(MediaOrganizationImportCommitRequest request, CancellationToken cancellationToken = default);
    Task<MediaCollectionDetail> CreateCollectionAsync(MediaCollectionKind kind, string name, string? overview = null,
        Guid? parentCollectionId = null, int? indexNumber = null, long? expectedParentRevision = null, CancellationToken cancellationToken = default);
    Task<MediaCollectionAssignmentResult> AssignCollectionAsync(MediaCollectionAssignment request, CancellationToken cancellationToken = default);
    Task<PlaylistSummary> CreatePlaylistAsync(string name, string? description = null, CancellationToken cancellationToken = default);
}
