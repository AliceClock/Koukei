using Koukei.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Koukei.Core.Tests.Infrastructure;

internal static class LegacyLibraryCompatibility
{
    private static async Task<byte[]> ReadBytesAsync(string path)
    {
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var output = new MemoryStream(); await input.CopyToAsync(output); return output.ToArray();
    }
    /// <summary>The v1 product deliberately rejects all pre-classification schemas, preserving their payload.</summary>
    public static async Task AssertRejectedAsync(string baseline, string marker)
    {
        using var directory = new TempDirectory(); var path = directory.GetPath("old-library.db");
        await using var context = SqliteTestDatabase.CreateContext(path);
        await context.GetService<IMigrator>().MigrateAsync(baseline);
        await context.Database.ExecuteSqlRawAsync("CREATE TABLE LegacyPayload (Value TEXT NOT NULL)");
        await context.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO LegacyPayload VALUES ({marker})");
        await context.Database.CloseConnectionAsync();
        var bytes = await ReadBytesAsync(path);
        await Assert.ThrowsAsync<DatabaseRebuildRequiredException>(() => DatabaseSchemaCompatibility.EnsureAsync(path));
        Assert.Equal(bytes, await ReadBytesAsync(path));
        Assert.DoesNotContain(DatabaseSchemaCompatibility.Baseline, await context.Database.GetAppliedMigrationsAsync());
        Assert.Equal(marker, await context.Database.SqlQuery<string>($"SELECT Value AS Value FROM LegacyPayload").SingleAsync());
    }
}
