namespace Koukei.Data;

internal static class SqliteMediaSourceIdentity
{
    internal static string CreateSql => string.Join("\n", new[] { "INSERT", "UPDATE OF ResourceType" }.Select((action, index) => $"""
        CREATE TRIGGER MediaSourceIdentity_Qualification_{index} BEFORE {action} ON MediaMetadataExternalIds
        WHEN NEW.ResourceType IS NOT NULL AND (length(NEW.ResourceType) < 1 OR length(NEW.ResourceType) > 128
            OR NEW.ResourceType <> trim(NEW.ResourceType) OR NEW.ResourceType <> lower(NEW.ResourceType))
        BEGIN SELECT RAISE(ABORT, 'Invalid media source resource type'); END;
        """));
    internal const string DropSql = "DROP TRIGGER MediaSourceIdentity_Qualification_0; DROP TRIGGER MediaSourceIdentity_Qualification_1;";
}
