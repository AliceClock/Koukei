using Koukei.Application;
using Koukei.Application.Services;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.Application.Tests;

public sealed class DatabaseArchiveBusTests
{
    [Fact]
    public async Task Legacy_schema_can_be_rebuilt_and_retired_through_bus_after_switching()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("legacy-retirement-bus");
        var source = Path.Combine(temp.Path, "old", "koukei.db");
        Directory.CreateDirectory(Path.GetDirectoryName(source)!);
        await using (var legacy = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={source};Pooling=False"))
        {
            await legacy.OpenAsync(token); await using var command = legacy.CreateCommand();
            command.CommandText = "CREATE TABLE Legacy (Name TEXT); INSERT INTO Legacy VALUES ('Preserved');";
            await command.ExecuteNonQueryAsync(token);
        }
        DatabaseRebuildResult prepared;
        await using (var oldServices = new ServiceCollection().AddKoukeiApplication(source).BuildServiceProvider())
        {
            using var oldScope = oldServices.CreateScope();
            prepared = await oldScope.ServiceProvider.GetRequiredService<IDatabaseArchiveBus>().PrepareRebuildAsync(
                Path.Combine(temp.Path, "archive"), Path.Combine(temp.Path, "new"), cancellationToken: token);
        }
        await using var currentServices = new ServiceCollection().AddKoukeiApplication(Path.Combine(prepared.DestinationDirectory, "koukei.db")).BuildServiceProvider();
        using var currentScope = currentServices.CreateScope();
        await currentScope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var currentArchives = currentScope.ServiceProvider.GetRequiredService<IDatabaseArchiveBus>();
        Assert.True((await currentArchives.GetRetirementInfoAsync(token))!.SourceExists);
        Assert.Equal(source, await currentArchives.RetireRebuiltSourceAsync(token));
        Assert.False((await currentArchives.GetRetirementInfoAsync(token))!.SourceExists);
        Assert.False(File.Exists(source));
        Assert.True(File.Exists(Path.Combine(prepared.ArchiveDirectory, "koukei.db")));
    }


    [Fact]
    public async Task Restoring_a_snapshot_does_not_switch_or_overwrite_the_active_database()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("archive-bus");
        var database = Path.Combine(temp.Path, "live.db");
        await using var services = new ServiceCollection().AddKoukeiApplication(database).BuildServiceProvider();
        using var scope = services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var person = new Person { Name = "Before archive" }; db.Add(person); await db.SaveChangesAsync(token);
        var archive = scope.ServiceProvider.GetRequiredService<IDatabaseArchiveBus>();
        var snapshot = await archive.CreateAsync(Path.Combine(temp.Path, "archive"), cancellationToken: token);
        person.Name = "After archive"; await db.SaveChangesAsync(token);
        var restoredPath = await archive.RestoreToNewDirectoryAsync(snapshot, Path.Combine(temp.Path, "restored"), token);
        await using var restored = new KoukeiDbContext(new DbContextOptionsBuilder<KoukeiDbContext>()
            .UseSqlite($"Data Source={Path.Combine(restoredPath, "koukei.db")};Pooling=False").Options);
        Assert.Equal("Before archive", (await restored.People.SingleAsync(token)).Name);
        Assert.Equal("After archive", (await db.People.AsNoTracking().SingleAsync(token)).Name);
        Assert.Equal((await db.DatabaseIdentities.SingleAsync(token)).OriginId, (await restored.DatabaseIdentities.SingleAsync(token)).OriginId);
        await Assert.ThrowsAsync<IOException>(() => archive.RestoreToNewDirectoryAsync(snapshot, temp.Path, token));
        Assert.True(File.Exists(database));
    }
}
