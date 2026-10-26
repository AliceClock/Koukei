namespace Koukei.Data;

internal static class SqliteEpisodeNumberingConstraints
{
    // SQL also protects imports, undo, restores and callers that bypass EF validation.
    internal const string InvalidRule = """
        (NEW.ItemKind = 104 AND (NEW.IndexNumber < 0 OR NEW.ParentIndexNumber < 0
            OR (NEW.IndexNumber IS NOT NULL AND (typeof(NEW.IndexNumber) <> 'integer' OR NEW.IndexNumber > 2147483647))
            OR (NEW.ParentIndexNumber IS NOT NULL AND (typeof(NEW.ParentIndexNumber) <> 'integer' OR NEW.ParentIndexNumber > 2147483647))))
        OR NEW.AirsBeforeSeasonNumber < 0 OR NEW.AirsBeforeEpisodeNumber < 0
        OR NEW.AirsAfterSeasonNumber < 0 OR NEW.AirsAfterEpisodeNumber < 0
        OR (NEW.AirsBeforeSeasonNumber IS NOT NULL AND (typeof(NEW.AirsBeforeSeasonNumber) <> 'integer' OR NEW.AirsBeforeSeasonNumber > 2147483647))
        OR (NEW.AirsBeforeEpisodeNumber IS NOT NULL AND (typeof(NEW.AirsBeforeEpisodeNumber) <> 'integer' OR NEW.AirsBeforeEpisodeNumber > 2147483647))
        OR (NEW.AirsAfterSeasonNumber IS NOT NULL AND (typeof(NEW.AirsAfterSeasonNumber) <> 'integer' OR NEW.AirsAfterSeasonNumber > 2147483647))
        OR (NEW.AirsAfterEpisodeNumber IS NOT NULL AND (typeof(NEW.AirsAfterEpisodeNumber) <> 'integer' OR NEW.AirsAfterEpisodeNumber > 2147483647))
        OR (NEW.EpisodeNumberText IS NOT NULL AND
            (length(trim(NEW.EpisodeNumberText)) = 0 OR length(NEW.EpisodeNumberText) > 64
             OR NEW.EpisodeNumberText <> trim(NEW.EpisodeNumberText)))
        OR (NEW.EpisodeType IS NOT NULL AND NEW.EpisodeType NOT IN ('regular','special','ova','oad','recap','extra'))
        OR (NEW.AirsBeforeEpisodeNumber IS NOT NULL AND NEW.AirsBeforeSeasonNumber IS NULL)
        OR (NEW.AirsAfterEpisodeNumber IS NOT NULL AND NEW.AirsAfterSeasonNumber IS NULL)
        OR (NEW.AirsBeforeSeasonNumber IS NOT NULL AND NEW.AirsAfterSeasonNumber IS NOT NULL)
        OR (NEW.ItemKind <> 104 AND (NEW.EpisodeNumberText IS NOT NULL OR NEW.EpisodeType IS NOT NULL
            OR NEW.AirsBeforeSeasonNumber IS NOT NULL OR NEW.AirsBeforeEpisodeNumber IS NOT NULL
            OR NEW.AirsAfterSeasonNumber IS NOT NULL OR NEW.AirsAfterEpisodeNumber IS NOT NULL))
        """;

    internal static string CreateSql => string.Join("\n", new[] { "INSERT", "UPDATE" }.Select((action, index) => $$"""
        CREATE TRIGGER EpisodeNumbering_{{index}} BEFORE {{action}} ON MediaItems
        WHEN {{InvalidRule}}
        BEGIN SELECT RAISE(ABORT, 'Invalid episode numbering'); END;
        """));
}
