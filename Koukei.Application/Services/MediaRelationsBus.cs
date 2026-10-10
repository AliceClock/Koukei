using Koukei.Application.Models;
using Koukei.Data.Services;
using Koukei.Data;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Application.Services;

internal sealed class MediaRelationsBus(MediaRelationStore store, MediaContentChangeNotifier changes, KoukeiDbContext context) : IMediaRelationsBus
{
    public async Task<Models.MediaRelationState> GetAsync(Guid itemId, CancellationToken cancellationToken = default)
    {
        var state = await store.GetStateAsync(itemId, cancellationToken);
        return new(state.Relations.Select(x => new MediaRelation(x.Id, x.SourceId, x.TargetId, (Models.MediaRelationKind)x.Kind, x.SortOrder)).ToArray(),
            state.Items.Select(x => new Models.RelatedMediaIdentity(x.Id, x.Name, x.Revision)).ToArray());
    }

    public async Task SaveAsync(MediaRelationSave request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Relations);
        var ownsCommit = context.Database.CurrentTransaction is null;
        bool changed;
        try
        {
            changed = await store.SaveAsync(request.ItemId, request.Relations.Select(x => new Data.Dtos.MediaRelationValue(
                x.Id, x.SourceId, x.TargetId, (Data.Enums.MediaRelationKind)x.Kind, x.SortOrder)).ToArray(), request.ExpectedRevisions, cancellationToken);
        }
        catch (DbUpdateConcurrencyException) { throw new MediaRelationConflictException(); }
        if (ownsCommit && changed) changes.Publish();
    }
}
