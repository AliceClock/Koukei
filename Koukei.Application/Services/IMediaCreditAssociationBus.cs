using Koukei.Application.Models;

namespace Koukei.Application.Services;

public interface IMediaCreditAssociationBus
{
    Task<PagedResult<MediaCreditPersonCandidate>> SearchPeopleAsync(string? search, string? cursor = null, int take = 60, CancellationToken cancellationToken = default);
    Task<MediaCreditAssociationEditor> GetEditorAsync(Guid itemId, CancellationToken cancellationToken = default);
    Task SaveAsync(MediaCreditAssociationSave request, CancellationToken cancellationToken = default);
}
