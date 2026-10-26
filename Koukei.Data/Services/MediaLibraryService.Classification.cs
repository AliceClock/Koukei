using Koukei.Data.Dtos;
using Koukei.Data.Enums;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Data.Services;

internal sealed partial class MediaLibraryService
{
    public async Task AssignPrimaryCategoriesAsync(IReadOnlyList<PrimaryCategoryAssignment> assignments,
        IReadOnlyDictionary<Guid, long> expectedRevisions, CancellationToken token = default)
    {
        if (assignments.Select(a => a.ItemId).Distinct().Count() != assignments.Count || assignments.Any(a => a.ItemId == Guid.Empty))
            throw new ArgumentException("Assignments require distinct non-empty identities.", nameof(assignments));
        foreach (var assignment in assignments) { PrimaryMediaCategories.Validate(assignment.PrimaryCategory); if (assignment.ChangeContentForm) MediaContentForms.Validate(assignment.ContentForm); }
        if (context.HasPendingChanges) throw new InvalidOperationException("Save pending changes before classification.");
        await using var owned = context.Database.CurrentTransaction is null ? await context.Database.BeginTransactionAsync(token) : null;
        var transaction = context.Database.CurrentTransaction!;
        var savepoint = "classification_" + Guid.NewGuid().ToString("N");
        await transaction.CreateSavepointAsync(savepoint, token);
        var now = DateTimeOffset.UtcNow;
        try
        {
            foreach (var assignment in assignments)
            {
                if (!expectedRevisions.TryGetValue(assignment.ItemId, out var revision))
                    throw new DbUpdateConcurrencyException("A classification revision is required.");
                if (await context.MediaItems.IgnoreAutoIncludes().Where(i => i.Id == assignment.ItemId && i.Revision == revision)
                    .ExecuteUpdateAsync(s => s.SetProperty(i => i.PrimaryCategory, assignment.PrimaryCategory)
                        .SetProperty(i => i.PrimaryCategoryOrigin, assignment.PrimaryCategory == null ? null : (PrimaryCategoryOrigin?)PrimaryCategoryOrigin.User)
                        .SetProperty(i => i.ContentForm, i => assignment.ChangeContentForm ? assignment.ContentForm : i.ContentForm)
                        .SetProperty(i => i.Revision, i => i.Revision + 1)
                        .SetProperty(i => i.DateLastSaved, now), token) != 1)
                    throw new DbUpdateConcurrencyException("The media changed after classification was prepared.");
                if (assignment.IncludeDescendants) await AssignDescendantsAsync(assignment, now, token);
            }
            if (owned is not null) await owned.CommitAsync(token);
            else await transaction.ReleaseSavepointAsync(savepoint, token);
            context.ChangeTracker.Clear();
        }
        catch
        {
            if (owned is not null) await owned.RollbackAsync(CancellationToken.None);
            else { await transaction.RollbackToSavepointAsync(savepoint, CancellationToken.None);
                await transaction.ReleaseSavepointAsync(savepoint, CancellationToken.None); }
            context.ChangeTracker.Clear();
            throw;
        }
    }

    // Seasons and episodes follow their series; the collection's revision check covers them.
    private async Task AssignDescendantsAsync(PrimaryCategoryAssignment assignment, DateTimeOffset now, CancellationToken token)
    {
        var descendants = new List<Guid>();
        var frontier = new[] { assignment.ItemId };
        while (frontier.Length > 0)
        {
            frontier = await context.MediaMemberships.AsNoTracking().Where(m => frontier.Contains(m.ParentId))
                .Select(m => m.ChildId).ToArrayAsync(token);
            frontier = frontier.Where(id => id != assignment.ItemId && !descendants.Contains(id)).ToArray();
            descendants.AddRange(frontier);
        }
        foreach (var batch in descendants.Chunk(500))
            await context.MediaItems.IgnoreAutoIncludes().Where(i => batch.Contains(i.Id))
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.PrimaryCategory, assignment.PrimaryCategory)
                    .SetProperty(i => i.PrimaryCategoryOrigin, assignment.PrimaryCategory == null ? null : (PrimaryCategoryOrigin?)PrimaryCategoryOrigin.User)
                    .SetProperty(i => i.ContentForm, i => assignment.ChangeContentForm ? assignment.ContentForm : i.ContentForm)
                    .SetProperty(i => i.Revision, i => i.Revision + 1)
                    .SetProperty(i => i.DateLastSaved, now), token);
    }
}
