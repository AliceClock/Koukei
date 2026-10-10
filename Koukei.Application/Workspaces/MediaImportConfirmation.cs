using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Koukei.Application.Models;
using Koukei.Application.Services;

namespace Koukei.Application.Workspaces;

/// <summary>
/// The import service writes only what was confirmed: the targets and the revisions of the item, playlist,
/// library and related-video owner a file is added to. This reads them just before the write.
/// </summary>
internal static class MediaImportConfirmation
{
    public static async Task<MediaImportCommitRequest> ConfirmAsync(IMediaImportBus imports, MediaImportCommitRequest request,
        CancellationToken cancellationToken)
    {
        var targets = request.ExpectedTargets ?? await imports.ReadTargetSnapshotAsync(request, cancellationToken);
        long? Revision(System.Guid? id) => id is { } value ? targets.Media.FirstOrDefault(media => media.Id == value)?.Revision : null;
        return request with
        {
            ExpectedTargets = targets,
            ExpectedItemRevision = request.ExpectedItemRevision ?? Revision(request.ExistingMediaItemId),
            ExpectedRelatedOwnerRevision = request.ExpectedRelatedOwnerRevision ?? Revision(request.RelatedOwnerItemId),
            ExpectedPlaylistRevision = request.ExpectedPlaylistRevision ?? (request.PlaylistId is null ? null : targets.PlaylistRevision),
            ExpectedLibraryRevision = request.ExpectedLibraryRevision ?? (request.LibraryId is null ? null : targets.LibraryRevision)
        };
    }
}
