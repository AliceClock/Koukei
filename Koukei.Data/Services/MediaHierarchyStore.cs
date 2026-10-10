using Koukei.Data.Entities;
using Koukei.Data.Enums;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Data.Services;

internal sealed record MediaMembershipAssignment(Guid ChildId, Guid? ParentId, int SortOrder);
internal sealed record MediaAncestor(Guid Id, int Depth);
internal sealed record MediaDescendant(Guid Id, int Depth);

/// <summary>Transactional containment edits and recursive reads of the containment graph.</summary>
internal sealed class MediaHierarchyStore(KoukeiDbContext context)
{
    public Task<List<MediaAncestor>> GetAncestorsAsync(Guid childId, CancellationToken token = default) =>
        context.Database.SqlQuery<MediaAncestor>($"""
            WITH RECURSIVE ancestors(Id, Depth) AS (
                SELECT ParentId, 1 FROM MediaMembership WHERE ChildId = {childId}
                UNION ALL SELECT m.ParentId, a.Depth + 1 FROM MediaMembership m JOIN ancestors a ON m.ChildId = a.Id
            ) SELECT Id, Depth FROM ancestors ORDER BY Depth
            """).ToListAsync(token);

    public Task<List<MediaDescendant>> GetDescendantsAsync(Guid parentId, CancellationToken token = default) =>
        context.Database.SqlQuery<MediaDescendant>($"""
            WITH RECURSIVE descendants(Id, Depth) AS (
                SELECT ChildId, 1 FROM MediaMembership WHERE ParentId = {parentId}
                UNION ALL SELECT m.ChildId, d.Depth + 1 FROM MediaMembership m JOIN descendants d ON m.ParentId = d.Id
            ) SELECT Id, Depth FROM descendants ORDER BY Depth, Id
            """).ToListAsync(token);

    public async Task SaveAsync(IReadOnlyList<MediaMembershipAssignment> assignments,
        IReadOnlyDictionary<Guid, long> expectedRevisions, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(assignments);
        ArgumentNullException.ThrowIfNull(expectedRevisions);
        assignments = assignments.ToArray();
        expectedRevisions = expectedRevisions.ToDictionary(pair => pair.Key, pair => pair.Value);
        if (assignments.Count == 0) return;
        if (assignments.Any(x => x.ChildId == Guid.Empty || x.ParentId == Guid.Empty || x.ParentId == x.ChildId || x.SortOrder < 0) ||
            assignments.Select(x => x.ChildId).Distinct().Count() != assignments.Count)
            throw new ArgumentException("Invalid containment assignment.", nameof(assignments));
        if (context.HasPendingChanges) throw new InvalidOperationException("Save pending changes before editing containment.");
        context.ChangeTracker.Clear();
        // Imports and organization already own a transaction. A savepoint keeps a failed graph edit
        // from committing or rolling back unrelated work in that transaction.
        await using var ownedTransaction = context.Database.CurrentTransaction is null
            ? await context.Database.BeginTransactionAsync(token) : null;
        var transaction = ownedTransaction ?? context.Database.CurrentTransaction!;
        var savepoint = "containment_" + Guid.NewGuid().ToString("N");
        if (ownedTransaction is null) await transaction.CreateSavepointAsync(savepoint, token);
        try
        {
            var children = assignments.Select(x => x.ChildId).ToArray();
            var previous = await context.MediaMemberships.Where(x => children.Contains(x.ChildId)).ToListAsync(token);
            var affected = children.Concat(previous.Select(x => x.ParentId))
                .Concat(assignments.Where(x => x.ParentId.HasValue).Select(x => x.ParentId!.Value)).Distinct().ToArray();
            var items = await context.MediaItems.Where(x => affected.Contains(x.Id)).ToDictionaryAsync(x => x.Id, token);
            if (items.Count != affected.Length) throw new KeyNotFoundException("A media item no longer exists.");
            foreach (var item in items.Values)
                if (!expectedRevisions.TryGetValue(item.Id, out var revision) || revision != item.Revision)
                    throw new DbUpdateConcurrencyException("The media hierarchy changed after it was read.");
            foreach (var assignment in assignments.Where(x => x.ParentId.HasValue))
                if (!Allows(items[assignment.ParentId!.Value].Kind, items[assignment.ChildId].Kind))
                    throw new ArgumentException("These media types cannot form a containment relation.", nameof(assignments));

            // Remove replaced edges before installing the final graph; the cycle triggers validate every new edge.
            context.MediaMemberships.RemoveRange(previous);
            await context.SaveChangesAsync(token);
            foreach (var assignment in assignments.Where(x => x.ParentId.HasValue))
                context.MediaMemberships.Add(new() { ChildId = assignment.ChildId, ParentId = assignment.ParentId!.Value, SortOrder = assignment.SortOrder });
            foreach (var item in items.Values) context.Entry(item).Property(x => x.Revision).IsModified = true;
            await context.SaveChangesAsync(token);
            if (ownedTransaction is not null) await transaction.CommitAsync(token);
            else await transaction.ReleaseSavepointAsync(savepoint, token);
        }
        catch
        {
            if (ownedTransaction is not null) await transaction.RollbackAsync(CancellationToken.None);
            else
            {
                await transaction.RollbackToSavepointAsync(savepoint, CancellationToken.None);
                await transaction.ReleaseSavepointAsync(savepoint, CancellationToken.None);
            }
            throw;
        }
        finally { context.ChangeTracker.Clear(); }
    }

    internal static bool Allows(MediaItemKind parent, MediaItemKind child) => (parent, child) switch
    {
        (MediaItemKind.MusicAlbum, MediaItemKind.Music) or
        (MediaItemKind.AudioBookSeries, MediaItemKind.AudioBook) or
        (MediaItemKind.Radio, MediaItemKind.RadioEpisode) or
        (MediaItemKind.MovieSeries, MediaItemKind.Movie) or
        (MediaItemKind.TvSeries, MediaItemKind.TvSeason or MediaItemKind.TvEpisode) or
        (MediaItemKind.TvSeason, MediaItemKind.TvEpisode) or
        (MediaItemKind.PhotoAlbum, MediaItemKind.Photo) or
        (MediaItemKind.Artbook, MediaItemKind.Illustration) or
        (MediaItemKind.ComicSeries, MediaItemKind.Comic) or
        (MediaItemKind.BookSeries, MediaItemKind.Book) or
        (MediaItemKind.Serial, MediaItemKind.SerialIssue) or
        (MediaItemKind.Magazine, MediaItemKind.MagazineIssue) or
        (MediaItemKind.Newspaper, MediaItemKind.NewspaperIssue) or
        (MediaItemKind.Journal, MediaItemKind.JournalIssue) => true,
        _ => false
    };
}
