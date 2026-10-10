namespace Koukei.Data;

internal static class SqliteHierarchyConstraints
{
    internal static string CreateSql => CycleSql + "\n" + SeasonConstraints;
    internal static string CycleSql => string.Join("\n", new[] { "INSERT", "UPDATE OF ChildId, ParentId" }.Select((action, index) => $$"""
        CREATE TRIGGER "MediaMembership_Cycle{{index}}" BEFORE {{action}} ON MediaMembership
        WHEN EXISTS (
            WITH RECURSIVE ancestors(Id) AS (
                SELECT NEW.ParentId UNION SELECT m.ParentId FROM MediaMembership m JOIN ancestors a ON m.ChildId = a.Id
            ) SELECT 1 FROM ancestors WHERE Id = NEW.ChildId
        ) BEGIN SELECT RAISE(ABORT, 'Media containment cycle'); END;
        """));

    private const string SeasonConstraints = """
        CREATE TRIGGER MediaMembership_SeasonInsert BEFORE INSERT ON MediaMembership
        WHEN EXISTS (
            SELECT 1 FROM MediaItems child JOIN MediaItems sibling ON sibling.ItemKind = 105
            JOIN MediaMembership edge ON edge.ChildId = sibling.Id
            WHERE child.Id = NEW.ChildId AND child.ItemKind = 105 AND child.IndexNumber IS NOT NULL
              AND sibling.IndexNumber = child.IndexNumber AND edge.ParentId = NEW.ParentId AND sibling.Id <> child.Id
        ) BEGIN SELECT RAISE(ABORT, 'Duplicate season number'); END;
        CREATE TRIGGER MediaMembership_SeasonMove BEFORE UPDATE OF ParentId ON MediaMembership
        WHEN EXISTS (
            SELECT 1 FROM MediaItems child JOIN MediaItems sibling ON sibling.ItemKind = 105
            JOIN MediaMembership edge ON edge.ChildId = sibling.Id
            WHERE child.Id = NEW.ChildId AND child.ItemKind = 105 AND child.IndexNumber IS NOT NULL
              AND sibling.IndexNumber = child.IndexNumber AND edge.ParentId = NEW.ParentId AND sibling.Id <> child.Id
        ) BEGIN SELECT RAISE(ABORT, 'Duplicate season number'); END;
        CREATE TRIGGER MediaMembership_SeasonNumber BEFORE UPDATE OF IndexNumber ON MediaItems
        WHEN NEW.ItemKind = 105 AND NEW.IndexNumber IS NOT NULL AND EXISTS (
            SELECT 1 FROM MediaMembership own JOIN MediaMembership other ON other.ParentId = own.ParentId
            JOIN MediaItems sibling ON sibling.Id = other.ChildId
            WHERE own.ChildId = NEW.Id AND sibling.Id <> NEW.Id AND sibling.ItemKind = 105
              AND sibling.IndexNumber = NEW.IndexNumber
        ) BEGIN SELECT RAISE(ABORT, 'Duplicate season number'); END;
        """;
}
