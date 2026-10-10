using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Koukei.Application.Models;

namespace Koukei.Application.Workspaces;

public interface IMediaOrganizationSuggestionCoordinator
{
    Task InitializeAsync(CancellationToken cancellationToken = default);

    Task<MediaOrganizationSuggestionTaskResult> EnqueueAsync(
        MediaOrganizationSuggestionTrigger trigger,
        IReadOnlyCollection<Guid> itemIds,
        CancellationToken cancellationToken = default);

    Task<MediaOrganizationAutoResolveResult> ProcessNowAsync(
        MediaOrganizationSuggestionTrigger trigger,
        IReadOnlyCollection<Guid> itemIds,
        CancellationToken cancellationToken = default);

    Task ProcessPendingAsync(CancellationToken cancellationToken = default);
}
