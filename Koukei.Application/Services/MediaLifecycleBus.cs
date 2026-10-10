using Koukei.Application.Models;
using Koukei.Data;
using Koukei.Data.Services;
using Microsoft.Extensions.DependencyInjection;
using DataDtos = Koukei.Data.Dtos;

namespace Koukei.Application.Services;

internal sealed class MediaLifecycleBus(MediaDeletionService deletion, IMediaImportBus imports,
    IMediaFileBus files, IMediaCollectionBus collections, IPlaylistBus playlists,
    IServiceProvider services, MediaContentChangeNotifier changes, KoukeiDbContext context) : IMediaLifecycleBus
{
    private static DataDtos.MediaDeletionRequest ToData(MediaDeletionRequest request) => new()
    {
        Operation = (DataDtos.MediaDeletionOperation)request.Operation,
        Ids = request.Ids,
        OwnerId = request.OwnerId
    };

    public async Task<MediaDeletionPreview> PreviewDeleteAsync(MediaDeletionRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var preview = await deletion.PreviewAsync(ToData(request), cancellationToken);
        return new MediaDeletionPreview { Token = preview.Token, MediaCount = preview.MediaCount,
            CollectionCount = preview.CollectionCount, PlaylistCount = preview.PlaylistCount,
            MembershipCount = preview.MembershipCount, PreservedMediaCount = preview.PreservedMediaCount, FileCount = preview.FileCount };
    }

    public async Task<MediaDeletionResult> DeleteAsync(MediaDeletionRequest request, string previewToken, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        try
        {
            var ownsCommit = !deletion.HasTransaction;
            var result = await deletion.DeleteAsync(ToData(request), previewToken, cancellationToken);
            if (result.AffectedCount > 0 && ownsCommit) changes.Publish();
            return new MediaDeletionResult(result.DeletedMediaIds, result.AffectedCount);
        }
        catch (Koukei.Data.Services.MediaDeletionChangedException) { throw new Models.MediaDeletionChangedException(); }
    }

    public async Task<MediaImportCommitResult> CreateMediaAsync(MediaImportCommitRequest request, CancellationToken cancellationToken = default)
    {
        return await imports.CommitAsync(request, cancellationToken);
    }

    public async Task<MediaLibraryImportResult> ImportFilesAsync(IReadOnlyList<ConfirmedFileImport> requests, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(requests);
        return await files.ImportFilesAsync(requests, cancellationToken);
    }

    public async Task<MediaOrganizationCommitResult> CreateOrganizedMediaAsync(MediaOrganizationImportCommitRequest request, CancellationToken cancellationToken = default)
    {
        // Metadata providers are needed only by organized imports, not by local creation or deletion.
        var result = await services.GetRequiredService<IMediaOrganizationBus>().CommitImportAsync(request, cancellationToken);
        return result;
    }

    public async Task<MediaCollectionDetail> CreateCollectionAsync(MediaCollectionKind kind, string name, string? overview = null,
        Guid? parentCollectionId = null, int? indexNumber = null, long? expectedParentRevision = null, CancellationToken cancellationToken = default)
    {
        var result = await collections.CreateAsync(kind, name, overview, parentCollectionId, indexNumber, expectedParentRevision, cancellationToken);
        return result;
    }

    public async Task<MediaCollectionAssignmentResult> AssignCollectionAsync(MediaCollectionAssignment request, CancellationToken cancellationToken = default)
    {
        var result = await collections.ApplyAssignmentAsync(request, cancellationToken);
        return result;
    }

    public async Task<PlaylistSummary> CreatePlaylistAsync(string name, string? description = null, CancellationToken cancellationToken = default)
    {
        return await playlists.CreateAsync(name, description, cancellationToken);
    }
}
