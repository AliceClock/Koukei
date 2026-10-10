namespace Koukei.Data;

internal static class SqliteCreditRoleInvariant
{
    internal static string InvalidRule(string prefix) =>
        $"{prefix}RoleNameKey <> koukei_role_key({prefix}RoleName) OR length({prefix}RoleName) > 512 OR length({prefix}CreditedAs) > 256";
    internal static string CreateSql => string.Join("\n", new[] { "INSERT", "UPDATE OF RoleName, RoleNameKey, CreditedAs" }.Select((action, index) => $"""
        CREATE TRIGGER CreditRole_Normalization_{index} BEFORE {action} ON ItemPeople
        WHEN {InvalidRule("NEW.")}
        BEGIN SELECT RAISE(ABORT, 'Invalid credit role normalization'); END;
        """));
    internal const string DropSql = "DROP TRIGGER CreditRole_Normalization_0; DROP TRIGGER CreditRole_Normalization_1;";
}
