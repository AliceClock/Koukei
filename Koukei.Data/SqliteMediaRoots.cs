namespace Koukei.Data;

internal static class SqliteMediaRoots
{
    internal const string CreateSql = """
        CREATE VIEW MediaRoots AS
        WITH RECURSIVE ancestors(ItemId, AncestorId) AS (
            SELECT ChildId, ParentId FROM MediaMembership
            UNION
            SELECT a.ItemId, p.ParentId FROM ancestors a
            JOIN MediaMembership p ON p.ChildId = a.AncestorId
        )
        SELECT a.ItemId, r.Id AS RootId, r.ItemKind AS Kind, r.Name
        FROM ancestors a JOIN MediaItems r ON r.Id = a.AncestorId
        WHERE NOT EXISTS (SELECT 1 FROM MediaMembership m WHERE m.ChildId = r.Id);
        """;
}
