using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;

namespace Koukei.Data;

internal static class KoukeiDatabase
{
    internal static string CreateSqliteConnectionString(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        EnsureDatabaseDirectory(databasePath);

        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath.Equals(":memory:", StringComparison.OrdinalIgnoreCase)
                ? databasePath : Path.GetFullPath(databasePath),
            ForeignKeys = true,
            DefaultTimeout = 30
        };

        return builder.ConnectionString;
    }

    internal static void EnsureDatabaseDirectory(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);

        if (databasePath.Equals(":memory:", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var directory = Path.GetDirectoryName(Path.GetFullPath(databasePath));
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }
    }

    internal static async Task ApplySqlitePragmasAsync(
        KoukeiDbContext context,
        KoukeiDataOptions options,
        CancellationToken cancellationToken = default)
    {
        await context.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys=ON;", cancellationToken);

        if (options.EnableWriteAheadLog)
        {
            await context.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;", cancellationToken);
            await context.Database.ExecuteSqlRawAsync("PRAGMA synchronous=NORMAL;", cancellationToken);
        }
    }

}
