using System.Text.Json;
using Koukei.Data.Enums;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Data.Services;

/// <summary>Returns at most four distinct covers per group, without loading media/file graphs.</summary>
internal sealed class ArtworkCoverQuery(KoukeiDbContext context)
{
    public Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> PlaylistsAsync(CancellationToken token) => ReadAsync("""
        SELECT PlaylistId AS GroupKey, ItemId, SortOrder AS Order1, DateAdded AS Order2, Id AS TieId
        FROM PlaylistItems
        """, [], 4, token);

    public Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> CategoriesAsync(
        IReadOnlyCollection<MediaItemKind> kinds, int limit, CancellationToken token) => ReadAsync("""
        SELECT CAST(m.ItemKind AS TEXT) AS GroupKey, m.Id AS ItemId, -m.DateCreated AS Order1, 0 AS Order2, m.Id AS TieId
        FROM MediaItems m
        WHERE m.ItemKind IN (SELECT value FROM json_each({0}))
          AND (NOT EXISTS (SELECT 1 FROM MediaVersions v JOIN VersionParts p ON p.VersionId = v.Id WHERE v.ItemId = m.Id)
               OR EXISTS (SELECT 1 FROM MediaVersions v JOIN VersionParts p ON p.VersionId = v.Id
                          JOIN MediaFiles f ON f.Id = p.FileId WHERE v.ItemId = m.Id AND f.Availability <> {1}))
        """, [JsonSerializer.Serialize(kinds.Select(kind => (int)kind)), (int)MediaFileAvailability.Excluded], limit, token);

    public Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> CollectionsAsync(
        MediaItemKind kind, IReadOnlyCollection<Guid> ids, CancellationToken token)
    {
        var memberKind = kind switch
        {
            MediaItemKind.MusicAlbum => MediaItemKind.Music,
            MediaItemKind.AudioBookSeries => MediaItemKind.AudioBook,
            MediaItemKind.Radio => MediaItemKind.RadioEpisode,
            MediaItemKind.MovieSeries => MediaItemKind.Movie,
            MediaItemKind.TvSeries or MediaItemKind.TvSeason => MediaItemKind.TvEpisode,
            _ => MediaItemKind.Unknown
        };
        if (memberKind == MediaItemKind.Unknown || ids.Count == 0)
            return Task.FromResult<IReadOnlyDictionary<string, IReadOnlyList<string>>>(new Dictionary<string, IReadOnlyList<string>>());
        var source = kind == MediaItemKind.TvSeries ? """
            SELECT r.RootId AS GroupKey, m.Id AS ItemId, -m.DateCreated AS Order1, 0 AS Order2, m.Id AS TieId
            FROM MediaItems m JOIN MediaRoots r ON r.ItemId = m.Id
            WHERE r.RootId IN (SELECT value FROM json_each({0})) AND m.ItemKind = {1}
            """ : """
            SELECT r.ParentId AS GroupKey, m.Id AS ItemId, -m.DateCreated AS Order1, 0 AS Order2, m.Id AS TieId
            FROM MediaItems m JOIN MediaMembership r ON r.ChildId = m.Id
            WHERE r.ParentId IN (SELECT value FROM json_each({0})) AND m.ItemKind = {1}
            """;
        return ReadAsync(source, [JsonSerializer.Serialize(ids.Select(id => id.ToString().ToUpperInvariant())), (int)memberKind], 4, token);
    }

    private async Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> ReadAsync(
        string source, object[] parameters, int limit, CancellationToken token)
    {
        limit = Math.Clamp(limit, 0, 4);
        if (limit == 0) return new Dictionary<string, IReadOnlyList<string>>();
        // source is selected exclusively from the fixed SQL fragments above; values stay parameters.
        var sql = "WITH candidates AS (" + source + """
            ), paths AS MATERIALIZED (
                SELECT c.*,
                    (SELECT a.RelativePath FROM ArtworkAssets a WHERE a.Id =
                        (SELECT p.AssetId FROM MediaArtwork p
                         WHERE p.ItemId = c.ItemId AND p.ImageType IN (0, 2)
                         ORDER BY CASE p.ImageType WHEN 2 THEN 0 ELSE 1 END, p.IsUserSelected DESC, p.ImageIndex, p.Id
                         LIMIT 1)) AS AssetPath,
                    (SELECT f.Path FROM LinkedImages p JOIN MediaFileLocations f ON f.Id = p.MediaFileId
                     WHERE p.ItemId = c.ItemId AND p.ImageType = 2
                     ORDER BY p.ImageIndex, p.Id LIMIT 1) AS CachePath
                FROM candidates c
            ), distinct_paths AS (
                SELECT *, ROW_NUMBER() OVER (
                    PARTITION BY GroupKey, (CASE WHEN AssetPath IS NOT NULL THEN 'asset:' || AssetPath ELSE 'cache:' || CachePath END) COLLATE NOCASE
                    ORDER BY Order1, Order2, TieId) AS DuplicateRank
                FROM paths WHERE COALESCE(AssetPath, CachePath) IS NOT NULL
            ), ranked AS (
                SELECT *, ROW_NUMBER() OVER (PARTITION BY GroupKey ORDER BY Order1, Order2, TieId) AS CoverRank
                FROM distinct_paths WHERE DuplicateRank = 1
            )
            SELECT GroupKey, AssetPath, CachePath FROM ranked
            """ + $" WHERE CoverRank <= {{{parameters.Length}}} ORDER BY GroupKey, CoverRank";
        var rows = await context.Database.SqlQueryRaw<CoverRow>(sql, [.. parameters, limit]).ToListAsync(token);
        var assets = new ArtworkAssetStore(context);
        return rows.GroupBy(row => row.GroupKey, StringComparer.OrdinalIgnoreCase).ToDictionary(group => group.Key,
            group => (IReadOnlyList<string>)group.Select(row => row.AssetPath is { } relative
                ? assets.ResolvePath(relative) : row.CachePath!).ToArray(), StringComparer.OrdinalIgnoreCase);
    }

    private sealed record CoverRow(string GroupKey, string? AssetPath, string? CachePath);
}
