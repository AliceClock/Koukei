using Koukei.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.Core.Tests.Infrastructure;

internal static class SqliteTestDatabase
{
    public static KoukeiDbContext CreateContext(string databasePath)
    {
        var options = new DbContextOptionsBuilder<KoukeiDbContext>()
            .UseSqlite(CreateConnectionString(databasePath))
            .Options;
        return new KoukeiDbContext(options);
    }

    public static string CreateConnectionString(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        var fullPath = Path.GetFullPath(databasePath);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        return new SqliteConnectionStringBuilder
        {
            DataSource = fullPath,
            ForeignKeys = true,
            DefaultTimeout = 30
        }.ConnectionString;
    }

    public static async Task EnsureReadyAsync(
        string databasePath,
        CancellationToken cancellationToken = default)
    {
        await using var services = new ServiceCollection()
            .AddKoukeiData(databasePath)
            .BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider
            .GetRequiredService<KoukeiDatabaseInitializer>()
            .EnsureReadyAsync(cancellationToken);
    }

    public static async Task<KoukeiSchemaVerificationResult> VerifySchemaAsync(
        string databasePath,
        CancellationToken cancellationToken = default)
    {
        await using var services = new ServiceCollection()
            .AddKoukeiData(databasePath)
            .BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        return await scope.ServiceProvider
            .GetRequiredService<KoukeiDatabaseInitializer>()
            .VerifySchemaAsync(cancellationToken);
    }
}
