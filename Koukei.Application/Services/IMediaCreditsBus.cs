using Koukei.Application.Models;

namespace Koukei.Application.Services;

public interface IMediaCreditsBus
{
    Task<IReadOnlyList<MediaCreditSectionCount>> GetSectionsAsync(CreditTarget target, MediaCreditWorksQuery query, CancellationToken cancellationToken = default);
    Task<PagedResult<MediaCreditIdentity>> SearchPeopleAsync(MediaCreditDirectoryQuery query, CancellationToken cancellationToken = default);
    Task<PagedResult<MediaCreditIdentity>> SearchStudiosAsync(MediaCreditDirectoryQuery query, CancellationToken cancellationToken = default);
    Task<MediaCreditIdentity?> GetPersonAsync(Guid id, CancellationToken cancellationToken = default);
    Task<MediaCreditIdentity?> GetStudioAsync(Guid id, CancellationToken cancellationToken = default);
    Task<PagedResult<MediaCreditWork>> GetPersonWorksAsync(Guid id, MediaCreditWorksQuery query, CancellationToken cancellationToken = default);
    Task<PagedResult<MediaCreditWork>> GetStudioWorksAsync(Guid id, MediaCreditWorksQuery query, CancellationToken cancellationToken = default);
}
