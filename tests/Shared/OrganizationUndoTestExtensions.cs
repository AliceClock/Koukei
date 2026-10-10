using Koukei.Application.Models;
using Koukei.Application.Services;

namespace Koukei.Tests.Shared;

// Test setup only: existing behavior tests explicitly prepare a preview before
// invoking the mandatory production contract. Concurrency tests keep their token.
internal static class OrganizationUndoTestExtensions
{
    public static async Task<MediaOrganizationCommitResult> UndoPreparedAsync(this IMediaOrganizationBus service,
        MediaOrganizationUndoRequest request, CancellationToken token = default)
    {
        var preview = await service.PreviewUndoAsync(request.OperationId, request.ItemIds, token);
        return await service.UndoAsync(new()
        {
            OperationId = request.OperationId, ItemIds = preview.SelectedItemIds,
            PreviewToken = preview.PreviewToken, Description = request.Description
        }, token);
    }
}
