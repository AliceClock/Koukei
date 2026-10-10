using Koukei.Data;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests.Infrastructure;

// Historical schemas are input fixtures, not an executable upgrade chain in the application.
internal static class LegacyDatabaseFixture
{
    internal static async Task CreateAsync(KoukeiDbContext context, string migration, string schemaSql)
    {
        await context.Database.ExecuteSqlRawAsync("CREATE TABLE __EFMigrationsHistory (MigrationId TEXT PRIMARY KEY, ProductVersion TEXT NOT NULL);");
        await context.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO __EFMigrationsHistory VALUES ({migration}, '8.0.28');");
        await context.Database.ExecuteSqlRawAsync(schemaSql);
    }
}
