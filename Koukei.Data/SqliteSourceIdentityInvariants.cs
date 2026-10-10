namespace Koukei.Data;

internal static class SqliteSourceIdentityInvariants
{
    internal static readonly string[] Tables = ["MediaMetadataExternalIds", "CreditExternalIdentities"];
    internal static string InvalidRule(string prefix, bool credit) =>
        $"length({prefix}ProviderKey) NOT BETWEEN 1 AND 128 OR {prefix}ProviderKey <> trim({prefix}ProviderKey) OR {prefix}ProviderKey <> lower({prefix}ProviderKey) " +
        $"OR length({prefix}ExternalId) NOT BETWEEN 1 AND 512 OR {prefix}ExternalId <> trim({prefix}ExternalId)" +
        (credit ? $" OR length({prefix}ResourceType) NOT BETWEEN 1 AND 128 OR {prefix}ResourceType <> trim({prefix}ResourceType) OR {prefix}ResourceType <> lower({prefix}ResourceType)" : "");
    internal static string CreateSql => string.Join("\n", Tables.SelectMany(table => new[] { "INSERT", "UPDATE OF ProviderKey, ExternalId, ResourceType" }
        .Select((action, index) => $"""
        CREATE TRIGGER SourceIdentity_{table}_{index} BEFORE {action} ON {table}
        WHEN {InvalidRule("NEW.", table == "CreditExternalIdentities")}
        BEGIN SELECT RAISE(ABORT, 'Invalid source identity'); END;
        """)));
    internal static string DropSql => string.Join("\n", Tables.SelectMany(table => Enumerable.Range(0, 2)
        .Select(index => $"DROP TRIGGER SourceIdentity_{table}_{index};")));
}
