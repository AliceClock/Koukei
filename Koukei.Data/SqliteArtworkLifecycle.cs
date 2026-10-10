namespace Koukei.Data;

/// <summary>Reference state follows all writes, including database cascades, in the caller's transaction.</summary>
internal static class SqliteArtworkLifecycle
{
    // DateTimeOffsetToBinaryConverter stores UTC ticks / 1000 shifted left by 11 bits.
    private const string Now = "((CAST(strftime('%s', 'now') AS INTEGER) * 10000 " +
        "+ CAST(substr(strftime('%f', 'now'), 4, 3) AS INTEGER) * 10 + 621355968000000) << 11)";
    private const string Unreferenced = """
        NOT EXISTS (SELECT 1 FROM MediaArtwork WHERE AssetId = ArtworkAssets.Id)
        AND NOT EXISTS (SELECT 1 FROM PersonArtwork WHERE AssetId = ArtworkAssets.Id)
        AND NOT EXISTS (SELECT 1 FROM StudioArtwork WHERE AssetId = ArtworkAssets.Id)
        """;
    private static readonly string[] Placements = ["MediaArtwork", "PersonArtwork", "StudioArtwork"];

    internal static string CreateSql => $"""
        CREATE TRIGGER ArtworkAssets_ReferenceState_Insert AFTER INSERT ON ArtworkAssets BEGIN
            UPDATE ArtworkAssets SET UnreferencedSince = COALESCE(UnreferencedSince, {Now})
            WHERE Id = NEW.Id AND {Unreferenced};
        END;
        """ + string.Join("\n", Placements.Select(table => $"""
        CREATE TRIGGER {table}_ReferenceState_Insert AFTER INSERT ON {table} BEGIN
            UPDATE ArtworkAssets SET UnreferencedSince = NULL WHERE Id = NEW.AssetId;
        END;
        CREATE TRIGGER {table}_ReferenceState_Delete AFTER DELETE ON {table} BEGIN
            UPDATE ArtworkAssets SET UnreferencedSince = COALESCE(UnreferencedSince, {Now})
            WHERE Id = OLD.AssetId AND {Unreferenced};
        END;
        CREATE TRIGGER {table}_ReferenceState_Update AFTER UPDATE OF AssetId ON {table}
        WHEN OLD.AssetId <> NEW.AssetId BEGIN
            UPDATE ArtworkAssets SET UnreferencedSince = NULL WHERE Id = NEW.AssetId;
            UPDATE ArtworkAssets SET UnreferencedSince = COALESCE(UnreferencedSince, {Now})
            WHERE Id = OLD.AssetId AND {Unreferenced};
        END;
        """));

    internal static string DropSql => "DROP TRIGGER IF EXISTS ArtworkAssets_ReferenceState_Insert;" +
        string.Join("\n", Placements.SelectMany(table => new[] { "Insert", "Delete", "Update" }
            .Select(action => $"DROP TRIGGER IF EXISTS {table}_ReferenceState_{action};")));
}
