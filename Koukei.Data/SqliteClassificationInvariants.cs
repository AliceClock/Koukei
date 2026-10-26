namespace Koukei.Data;

internal static class SqliteClassificationInvariants
{
    // The baseline migration created these triggers with seven categories; it must keep doing so,
    // so that upgrading an existing database is tested against the text it really has.
    internal const string SevenCategoryCreateSql = """
        CREATE TRIGGER Classification_Item_Insert BEFORE INSERT ON MediaItems
        WHEN (NEW.PrimaryCategory IS NOT NULL AND NEW.PrimaryCategory NOT IN ('film_tv','sports','performances','music','radio_podcasts','voice_sound','general'))
          OR (NEW.PrimaryCategory IS NULL) <> (NEW.PrimaryCategoryOrigin IS NULL)
          OR (NEW.PrimaryCategoryOrigin IS NOT NULL AND NEW.PrimaryCategoryOrigin NOT IN (0,1))
        BEGIN SELECT RAISE(ABORT, 'Invalid primary classification'); END;
        CREATE TRIGGER Classification_Item_Update BEFORE UPDATE OF PrimaryCategory,PrimaryCategoryOrigin ON MediaItems
        WHEN (NEW.PrimaryCategory IS NOT NULL AND NEW.PrimaryCategory NOT IN ('film_tv','sports','performances','music','radio_podcasts','voice_sound','general'))
          OR (NEW.PrimaryCategory IS NULL) <> (NEW.PrimaryCategoryOrigin IS NULL)
          OR (NEW.PrimaryCategoryOrigin IS NOT NULL AND NEW.PrimaryCategoryOrigin NOT IN (0,1))
        BEGIN SELECT RAISE(ABORT, 'Invalid primary classification'); END;
        CREATE TRIGGER Classification_Version_Insert BEFORE INSERT ON MediaVersions
        WHEN NEW.MediaClass NOT IN (1,2,3,4)
        BEGIN SELECT RAISE(ABORT, 'A version requires a media class'); END;
        CREATE TRIGGER Classification_Version_Update BEFORE UPDATE OF MediaClass ON MediaVersions
        WHEN NEW.MediaClass NOT IN (1,2,3,4)
        BEGIN SELECT RAISE(ABORT, 'A version requires a media class'); END;
        """;

    internal const string CreateSql = """
        CREATE TRIGGER Classification_Item_Insert BEFORE INSERT ON MediaItems
        WHEN (NEW.PrimaryCategory IS NOT NULL AND NEW.PrimaryCategory NOT IN ('film_tv','sports','performances','music','radio_podcasts','voice_sound','learning','general'))
          OR (NEW.PrimaryCategory IS NULL) <> (NEW.PrimaryCategoryOrigin IS NULL)
          OR (NEW.PrimaryCategoryOrigin IS NOT NULL AND NEW.PrimaryCategoryOrigin NOT IN (0,1))
        BEGIN SELECT RAISE(ABORT, 'Invalid primary classification'); END;
        CREATE TRIGGER Classification_Item_Update BEFORE UPDATE OF PrimaryCategory,PrimaryCategoryOrigin ON MediaItems
        WHEN (NEW.PrimaryCategory IS NOT NULL AND NEW.PrimaryCategory NOT IN ('film_tv','sports','performances','music','radio_podcasts','voice_sound','learning','general'))
          OR (NEW.PrimaryCategory IS NULL) <> (NEW.PrimaryCategoryOrigin IS NULL)
          OR (NEW.PrimaryCategoryOrigin IS NOT NULL AND NEW.PrimaryCategoryOrigin NOT IN (0,1))
        BEGIN SELECT RAISE(ABORT, 'Invalid primary classification'); END;
        CREATE TRIGGER Classification_Version_Insert BEFORE INSERT ON MediaVersions
        WHEN NEW.MediaClass NOT IN (1,2,3,4)
        BEGIN SELECT RAISE(ABORT, 'A version requires a media class'); END;
        CREATE TRIGGER Classification_Version_Update BEFORE UPDATE OF MediaClass ON MediaVersions
        WHEN NEW.MediaClass NOT IN (1,2,3,4)
        BEGIN SELECT RAISE(ABORT, 'A version requires a media class'); END;
        """;

    internal const string DropSql = """
        DROP TRIGGER IF EXISTS Classification_Item_Insert;
        DROP TRIGGER IF EXISTS Classification_Item_Update;
        DROP TRIGGER IF EXISTS Classification_Version_Insert;
        DROP TRIGGER IF EXISTS Classification_Version_Update;
        """;
}
