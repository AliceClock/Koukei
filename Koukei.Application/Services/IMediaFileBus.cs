using Koukei.Application.Models;

namespace Koukei.Application.Services;

/// <summary>
/// File inventory, probing, and media-file association operations.
/// Semantic media queries and metadata mutations belong to <see cref="IMediaLibraryBus"/>.
/// </summary>
public interface IMediaFileBus
{
    Task<MediaFileSummary?> GetTechnicalDetailsAsync(Guid fileId, CancellationToken cancellationToken = default);

    Task<FileAttachmentEditState> GetAttachmentEditStateAsync(Guid ownerFileId, CancellationToken cancellationToken = default);
    Task SetSidecarAsync(FileAttachmentEditState state, MediaFileRole role, string? path, CancellationToken cancellationToken = default);
    Task<SidecarPreparedWrite> PrepareSidecarAsync(FileAttachmentEditState state, MediaFileRole role, string? path, CancellationToken cancellationToken = default);
    Task CompletePreparedSidecarAsync(SidecarPreparedWrite prepared, CancellationToken cancellationToken = default);

    /// <summary>Points a missing file at where it is now; its links to media and attachments are kept.</summary>
    Task RelocateFileAsync(Guid mediaFileId, string newPath, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    /// <summary>
    /// Moves all versions of <paramref name="sourceItemId"/> into <paramref name="targetItemId"/>. The emptied source
    /// is left for the caller to delete; files are not touched. Returns the target's new revision.
    /// </summary>
    Task<long> MergeVersionsAsync(Guid targetItemId, long expectedTargetRevision, Guid sourceItemId, long expectedSourceRevision,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();

    /// <summary>Moves one of several versions into a new media item like the original and returns its ID.</summary>
    Task<Guid> SplitVersionAsync(Guid mediaItemId, Guid versionId, long expectedRevision, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    /// <summary>Links another file to the owner as an attachment of <paramref name="role"/>; existing ones are kept.</summary>
    Task AddAttachmentAsync(FileAttachmentEditState state, MediaFileRole role, string path, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    /// <summary>Unlinks one attachment. The file itself is not deleted.</summary>
    Task RemoveAttachmentAsync(FileAttachmentEditState state, Guid attachmentFileId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    /// <summary>Changes what an attachment is used as, for example from other file to subtitle.</summary>
    Task ChangeAttachmentRoleAsync(FileAttachmentEditState state, Guid attachmentFileId, MediaFileRole role, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    Task<IReadOnlyList<MediaLibraryPlaybackItem>> GetVersionPlaybackAsync(Guid itemId, Guid versionId, CancellationToken cancellationToken = default);

    Task<MediaLibraryPlaybackItem> GetPartPlaybackAsync(Guid itemId, Guid partId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<MediaLibraryPlaybackItem>> GetPlaybackItemsByPathsAsync(
        IReadOnlyCollection<string> paths,
        CancellationToken cancellationToken = default);

    Task<MediaLibraryItem?> GetByPathAsync(
        string path,
        CancellationToken cancellationToken = default);

    Task<PagedResult<MediaFileSummary>> SearchFilesAsync(
        MediaFileSearchQuery query,
        CancellationToken cancellationToken = default);

    Task<MediaFileSummary> RegisterDiscoveredFileAsync(
        MediaFileDiscovery discovery,
        CancellationToken cancellationToken = default);

    Task SetFileProbeStatusAsync(
        Guid mediaFileId,
        MediaFileProbeStatus status,
        string? errorMessage = null,
        CancellationToken cancellationToken = default);

    Task<ProbeTargetConfirmation> ReadProbeConfirmationAsync(Guid fileId, Guid? itemId = null,
        Guid? existingAlbumId = null, Guid? newAlbumDraftId = null, CancellationToken cancellationToken = default);

    Task<ProbePreparedWrite> PrepareConfirmedProbeAsync(ProbeTargetConfirmation original,
        MediaImportRequest request, CancellationToken cancellationToken = default);

    Task<MediaLibraryItem> CompletePreparedProbeAsync(ProbePreparedWrite prepared,
        CancellationToken cancellationToken = default);

    Task<MediaLibraryItem> CompleteDiscoveredFileAsync(
        ProbeTargetConfirmation original,
        MediaImportRequest request,
        CancellationToken cancellationToken = default);

    Task<FileImportConfirmation> ReadFileImportConfirmationAsync(string path, Guid? itemId = null,
        Guid? existingAlbumId = null, Guid? newAlbumDraftId = null, CancellationToken cancellationToken = default);

    Task<FileImportPreparedWrite> PrepareFileImportsAsync(IReadOnlyList<ConfirmedFileImport> requests,
        CancellationToken cancellationToken = default);

    Task<MediaLibraryImportResult> CompletePreparedFileImportsAsync(FileImportPreparedWrite prepared,
        CancellationToken cancellationToken = default);

    Task<MediaLibraryItem> ImportFileAsync(
        FileImportConfirmation original,
        MediaImportRequest request,
        bool rejectDuplicatePath = true,
        CancellationToken cancellationToken = default);

    Task<MediaLibraryImportResult> ImportFilesAsync(
        IReadOnlyList<ConfirmedFileImport> requests,
        CancellationToken cancellationToken = default);

    Task AttachFileAsync(Guid mediaItemId, Guid mediaFileId, long expectedRevision, CancellationToken cancellationToken = default);

    Task AttachFileAsync(
        Guid mediaItemId,
        Guid mediaFileId,
        long expectedRevision,
        MediaFileAttachOptions options,
        CancellationToken cancellationToken = default);

    Task<long> DetachFileAsync(Guid mediaItemId, Guid mediaFileId, long expectedRevision,
        CancellationToken cancellationToken = default);

    Task<long> DetachVersionPartAsync(Guid mediaItemId, Guid mediaFileId, Guid partId,
        long expectedRevision, CancellationToken cancellationToken = default);

    Task<long> SetDefaultVersionAsync(Guid mediaItemId, Guid versionId, long expectedRevision, CancellationToken cancellationToken = default);

    Task<FileRegistrationConfirmation> ReadFileRegistrationConfirmationAsync(Guid mediaItemId, long expectedRevision,
        string path, MediaFileRole role, Guid? parentFileId = null, CancellationToken cancellationToken = default);

    Task<FileRegistrationPreparedWrite> PrepareFileRegistrationAsync(FileRegistrationConfirmation original,
        CancellationToken cancellationToken = default);

    Task<MediaFileSummary> CompletePreparedFileRegistrationAsync(FileRegistrationPreparedWrite prepared,
        CancellationToken cancellationToken = default);

    Task<MediaFileSummary> RegisterFileAsync(FileRegistrationConfirmation original,
        CancellationToken cancellationToken = default);

    Task<ThumbnailPreparedWrite> PrepareThumbnailAsync(Guid mediaItemId, string? path, CancellationToken cancellationToken = default);

    Task<MediaFileSummary?> SavePreparedThumbnailAsync(ThumbnailPreparedWrite prepared, CancellationToken cancellationToken = default);

    Task<MediaFileSummary?> SetThumbnailFileAsync(
        Guid mediaItemId,
        string? path,
        CancellationToken cancellationToken = default);

    Task<IReadOnlySet<string>> GetImportedPathsAsync(
        IReadOnlyCollection<string> paths,
        CancellationToken cancellationToken = default);

    Task<FileFactsPreparedWrite> PrepareFileFactsAsync(IReadOnlyList<MediaFileProbeUpdate> updates,
        CancellationToken cancellationToken = default);

    Task RefreshPreparedFileFactsAsync(FileFactsPreparedWrite prepared, CancellationToken cancellationToken = default);

    Task RefreshFileFactsAsync(
        IReadOnlyList<MediaFileProbeUpdate> updates,
        CancellationToken cancellationToken = default);
}
