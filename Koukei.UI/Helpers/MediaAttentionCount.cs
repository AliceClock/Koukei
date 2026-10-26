using Koukei.Application.Models;
using Koukei.Application.Services;
using System.Threading;
using System.Threading.Tasks;

namespace Koukei.UI.Helpers;

/// <summary>What media management lists under "needs attention", shared by its header and the category bars.</summary>
internal static class MediaAttentionCount
{
    public static readonly MediaOrganizationIssueKind[] Issues =
        [MediaOrganizationIssueKind.UnconfirmedCategory, MediaOrganizationIssueKind.CollectionScopeConflict, MediaOrganizationIssueKind.StructureConflict];

    public static async Task<int> ReadAsync(IMediaOrganizationBus bus, string? primaryCategory, CancellationToken cancellationToken = default) =>
        (await bus.SearchInboxAsync(new MediaOrganizationQuery
        {
            PrimaryCategory = primaryCategory, IssueKinds = Issues, IncludeResolved = true, IncludeAllPlayable = true, Take = 1
        }, cancellationToken)).TotalCount;
}
