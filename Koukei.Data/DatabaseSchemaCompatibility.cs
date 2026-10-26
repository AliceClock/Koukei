using Microsoft.Data.Sqlite;

namespace Koukei.Data;

internal static class DatabaseSchemaCompatibility
{
    internal const string Baseline = "20261014070731_SevenCategoryBaseline";

    public static async Task EnsureAsync(string path, CancellationToken token = default)
    {
        if (!File.Exists(path)) return;
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        await connection.OpenAsync(token);
        SqliteQueryFunctions.Register(connection);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT count(*) FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%'";
        if (Convert.ToInt64(await command.ExecuteScalarAsync(token)) == 0) return;
        command.CommandText = "SELECT count(*) FROM sqlite_master WHERE type='table' AND name='__EFMigrationsHistory'";
        if (Convert.ToInt64(await command.ExecuteScalarAsync(token)) != 0)
        {
            command.CommandText = "SELECT count(*) FROM __EFMigrationsHistory WHERE MigrationId=$baseline";
            command.Parameters.AddWithValue("$baseline", Baseline);
            if (Convert.ToInt64(await command.ExecuteScalarAsync(token)) == 1) return;
        }
        throw new DatabaseRebuildRequiredException(path);
    }
}
