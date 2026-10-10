using Koukei.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Data.Services;

internal static class ClassificationResolver
{
    public static async Task<IReadOnlyList<T>> ResolveAsync<T>(KoukeiDbContext context, IEnumerable<string> values, CancellationToken token)
        where T : class, IClassification, new()
    {
        token.ThrowIfCancellationRequested();
        var names = values.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim())
            .DistinctBy(SqliteSearchIndex.Normalize).ToArray();
        if (names.Any(x => x.Length > 256)) throw new ArgumentException("Classification names cannot exceed 256 characters.", nameof(values));
        if (names.Length == 0) return [];
        var byKey = context.Set<T>().Local.Where(x => context.Entry(x).State != EntityState.Deleted)
            .ToDictionary(x => SqliteSearchIndex.Normalize(x.Name), StringComparer.Ordinal);
        var missingKeys = names.Select(SqliteSearchIndex.Normalize).Where(key => !byKey.ContainsKey(key)).ToArray();
        foreach (var batch in missingKeys.Chunk(400))
        {
            var existing = await context.Set<T>().TagWith("Koukei classification: identity batch")
                .Where(x => batch.Contains(SqliteQueryFunctions.SearchKey(x.Name))).ToListAsync(token);
            foreach (var entity in existing.Where(x => context.Entry(x).State != EntityState.Deleted))
                byKey.TryAdd(SqliteSearchIndex.Normalize(entity.Name), entity);
        }
        var result = new List<T>(names.Length);
        foreach (var name in names)
        {
            var key = SqliteSearchIndex.Normalize(name);
            if (!byKey.TryGetValue(key, out var entity))
            {
                entity = new T { Name = name };
                context.Add(entity);
                byKey.Add(key, entity);
            }
            result.Add(entity);
        }
        return result;
    }
}
