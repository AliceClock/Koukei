using System.Diagnostics;
using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Koukei.Core.Tests;

public sealed class TestDatabaseTemplateTests(ITestOutputHelper output)
{
    [Fact]
    public async Task CopiesHaveIndependentIdentityDataTransactionsAndForeignKeys()
    {
        var token = TestContext.Current.CancellationToken;
        var copies = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => TestDatabase.CreateFromTemplateAsync(token)));
        try {
            var origins = new List<Guid>();
            foreach (var copy in copies) {
                origins.Add((await copy.Context.DatabaseIdentities.SingleAsync(token)).OriginId);
                Assert.Empty(await copy.Context.Database.GetPendingMigrationsAsync(token));
                Assert.False(copy.Context.Database.HasPendingModelChanges());
                await using var command = copy.Context.Database.GetDbConnection().CreateCommand();
                command.CommandText = "PRAGMA foreign_keys";
                Assert.Equal(1L, await command.ExecuteScalarAsync(token));
                command.CommandText = "PRAGMA foreign_key_check";
                Assert.Null(await command.ExecuteScalarAsync(token));
            }
            Assert.Equal(3, origins.Distinct().Count());
            await using (var transaction = await copies[0].Context.Database.BeginTransactionAsync(token)) {
                copies[0].Context.Add(new Person { Name = "Only first copy" });
                await copies[0].Context.SaveChangesAsync(token);
                Assert.Empty(await copies[1].Context.People.ToListAsync(token));
                await transaction.RollbackAsync(token);
            }
            copies[0].Context.ChangeTracker.Clear();
            Assert.Empty(await copies[0].Context.People.ToListAsync(token));
            copies[1].Context.Add(new Person { Name = "Only second copy" });
            await copies[1].Context.SaveChangesAsync(token);
            Assert.Empty(await copies[2].Context.People.ToListAsync(token));
            await using var later = await TestDatabase.CreateFromTemplateAsync(token);
            Assert.Empty(await later.Context.People.ToListAsync(token));
            Assert.DoesNotContain((await later.Context.DatabaseIdentities.SingleAsync(token)).OriginId, origins);
        } finally { foreach (var copy in copies) await copy.DisposeAsync(); }
    }

    [Fact]
    [Trait("Category", "Performance")]
    public async Task ReportInitializationCostWithoutATimingPassThreshold()
    {
        await using (var warmup = await TestDatabase.CreateFromTemplateAsync(TestContext.Current.CancellationToken)) { }
        var watch = Stopwatch.StartNew();
        for (var i = 0; i < 5; i++) await using (var db = await TestDatabase.CreateAsync()) { }
        var migration = watch.Elapsed;
        watch.Restart();
        for (var i = 0; i < 5; i++) await using (var db = await TestDatabase.CreateFromTemplateAsync(TestContext.Current.CancellationToken)) { }
        output.WriteLine($"Five isolated databases: migrations={migration.TotalMilliseconds:F0} ms; template copies={watch.Elapsed.TotalMilliseconds:F0} ms.");
    }
}
