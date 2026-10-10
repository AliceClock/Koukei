using System.Text.Json;
using Koukei.Data.Enums;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Data.Services;

internal static class SimilarityCandidateQuery
{
    public static Task<Guid[]> ReadAsync(KoukeiDbContext context, MediaItemKind kind, Guid[] hierarchy, Guid[] libraries,
        Guid[] genres, Guid[] tags, int? year, string name, int take, CancellationToken token)
    {
        // RANK (not ROW_NUMBER or DENSE_RANK) retains the entire boundary tie group.
        // The expensive managed name scorer only sees candidates that can enter the final page.
        const string sql = """
            WITH candidates AS (
                SELECT m.Id, m.Name, coalesce(m.ForcedSortName,m.SortName,m.Name) AS SortName,
                    (SELECT count(*) FROM ItemGenres g WHERE g.ItemId=m.Id AND g.GenreId IN (SELECT value FROM json_each({3}))) * 4 +
                    (SELECT count(*) FROM ItemTags t WHERE t.ItemId=m.Id AND t.TagId IN (SELECT value FROM json_each({4}))) * 2 AS Score,
                    coalesce((SELECT max(r.Value) FROM ItemRatings r WHERE r.ItemId=m.Id),0) AS Rating,
                    CASE WHEN {5} IS NOT NULL AND m.ProductionYear IS NOT NULL THEN abs(m.ProductionYear - {5}) ELSE 2147483647 END AS YearDistance
                FROM MediaItems m
                LEFT JOIN MediaMembership h ON h.ChildId=m.Id
                LEFT JOIN MediaRoots a ON a.ItemId=m.Id
                WHERE m.ItemKind={0} AND m.Id NOT IN (SELECT value FROM json_each({1}))
                  AND (h.ParentId IS NULL OR h.ParentId NOT IN (SELECT value FROM json_each({1})))
                  AND (a.RootId IS NULL OR a.RootId NOT IN (SELECT value FROM json_each({1})))
                  AND EXISTS (SELECT 1 FROM LibraryMembership l WHERE l.ItemId=m.Id AND l.LibraryId IN (SELECT value FROM json_each({2})))
            ), ranked AS (
                SELECT *, rank() OVER (ORDER BY Score DESC, YearDistance, Rating DESC) AS PriorityRank FROM candidates
            )
            SELECT Id AS Value FROM ranked WHERE PriorityRank <= {7}
            ORDER BY PriorityRank, koukei_name_similarity({6},Name) DESC, SortName, Id LIMIT {7}
            """;
        return context.Database.SqlQueryRaw<Guid>(sql,
            (int)kind, Ids(hierarchy), Ids(libraries), Ids(genres), Ids(tags), (object?)year ?? DBNull.Value, name, Math.Clamp(take, 1, 12)).ToArrayAsync(token);
    }

    private static string Ids(IEnumerable<Guid> ids) => JsonSerializer.Serialize(ids.Select(id => id.ToString().ToUpperInvariant()));
}
