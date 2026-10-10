using Microsoft.EntityFrameworkCore;

namespace Koukei.Data.Services;

/// <summary>Containment writes for SQL-based reclassification and undo, inside their caller's transaction.</summary>
internal static class MediaMembershipWriter
{
    internal static async Task SetAsync(KoukeiDbContext context, Guid childId, Guid? parentId, CancellationToken token)
    {
        if (context.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Containment changes require a transaction.");
        var previous = await context.MediaMemberships.Where(x => x.ChildId == childId)
            .Select(x => (Guid?)x.ParentId).SingleOrDefaultAsync(token);
        if (previous == parentId) return;
        if (parentId is null)
        {
            await context.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM MediaMembership WHERE ChildId = {childId}", token);
            await TouchOwnersAsync();
            return;
        }
        var kinds = await context.MediaItems.Where(x => x.Id == childId || x.Id == parentId.Value)
            .Select(x => new { x.Id, Kind = EF.Property<Enums.MediaItemKind>(x, "ItemKind") })
            .ToDictionaryAsync(x => x.Id, x => x.Kind, token);
        if (!kinds.TryGetValue(childId, out var childKind) || !kinds.TryGetValue(parentId.Value, out var parentKind))
            throw new KeyNotFoundException("A media item no longer exists.");
        if (!MediaHierarchyStore.Allows(parentKind, childKind))
            throw new InvalidOperationException("These media types cannot form a containment relation.");
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO MediaMembership (ChildId, ParentId, SortOrder) VALUES ({childId}, {parentId.Value}, 0)
            ON CONFLICT(ChildId) DO UPDATE SET ParentId = excluded.ParentId
            """, token);
        await TouchOwnersAsync();

        async Task TouchOwnersAsync()
        {
            var ids = new Guid?[] { childId, previous, parentId }.Where(x => x.HasValue).Select(x => x!.Value).Distinct().ToArray();
            var now = DateTimeOffset.UtcNow;
            await context.MediaItems.Where(x => ids.Contains(x.Id)).ExecuteUpdateAsync(setters =>
                setters.SetProperty(x => x.Revision, x => x.Revision + 1)
                    .SetProperty(x => x.DateLastSaved, now), token);
        }
    }
}
