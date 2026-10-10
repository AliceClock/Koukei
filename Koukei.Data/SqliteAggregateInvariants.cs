namespace Koukei.Data;

/// <summary>Guards also cover raw SQL writers, without rebuilding tables or losing their search triggers.</summary>
internal static class SqliteAggregateInvariants
{
    internal static readonly (string Table, string Field, string Rule)[] Rules =
    [
        ("MediaItems", "Revision", "NEW.Revision < 1"),
        ("MediaLibraries", "Revision", "NEW.Revision < 1"),
        ("Playlists", "Revision", "NEW.Revision < 1"),
        ("CreditMetadataProfiles", "Revision", "NEW.Revision < 0"),
        ("PlaylistItems", "SortOrder", "NEW.SortOrder < 0")
    ];
    internal static string CreateSql => string.Join("\n", Rules.SelectMany(rule => new[] { "INSERT", "UPDATE OF " + rule.Field }
        .Select((action, index) => $"CREATE TRIGGER AggregateInvariant_{rule.Table}_{rule.Field}_{index} BEFORE {action} ON {rule.Table} WHEN {rule.Rule} BEGIN SELECT RAISE(ABORT, 'Invalid aggregate {rule.Field}'); END;")));
    internal static string DropSql => string.Join("\n", Rules.SelectMany(rule => Enumerable.Range(0, 2)
        .Select(index => $"DROP TRIGGER AggregateInvariant_{rule.Table}_{rule.Field}_{index};")));
}
