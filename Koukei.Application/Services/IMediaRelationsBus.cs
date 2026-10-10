using Koukei.Application.Models;

namespace Koukei.Application.Services;

public interface IMediaRelationsBus
{
    Task<MediaRelationState> GetAsync(Guid itemId, CancellationToken cancellationToken = default);
    Task SaveAsync(MediaRelationSave request, CancellationToken cancellationToken = default);
}
