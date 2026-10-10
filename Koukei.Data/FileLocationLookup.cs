using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Data;

/// <summary>Resolve absolute locations using the root/relative-path index, never a full file scan.</summary>
internal static class FileLocationLookup
{
    internal const string Sql = """
        SELECT DISTINCT f.Id AS Value
        FROM json_each({0}) requested CROSS JOIN StorageRoots r
        JOIN MediaFiles f INDEXED BY IX_MediaFiles_StorageRootId_NormalizedRelativePath
          ON f.StorageRootId=r.Id
         AND f.NormalizedRelativePath=substr(requested.value,length(r.NormalizedPath)+1)
        WHERE substr(requested.value,1,length(r.NormalizedPath))=r.NormalizedPath
        """;

    internal static IQueryable<Guid> Match(KoukeiDbContext context, IEnumerable<string> paths) =>
        context.Database.SqlQueryRaw<Guid>(Sql, JsonSerializer.Serialize(paths.Select(PathNormalizer.Normalize).Distinct(StringComparer.Ordinal)));

    internal static IQueryable<Entities.MediaFile> Files(KoukeiDbContext context, IEnumerable<string> paths)
    {
        var ids = Match(context, paths);
        return context.MediaFiles.Where(file => ids.Contains(file.Id));
    }
}
