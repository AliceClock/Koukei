using System.Data.Common;
using Koukei.Data;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Koukei.Core.Tests;

public sealed class MetadataSnapshotTransactionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Entire_snapshot_uses_one_transaction_and_preserves_outer_work(bool outer)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(); var observer = new SnapshotObserver();
        await using var db = new KoukeiDbContext(new DbContextOptionsBuilder<KoukeiDbContext>()
            .UseSqlite(connection).AddInterceptors(observer).Options);
        await db.Database.MigrateAsync(); var movie = new Movie { Name = "Movie" };
        db.Add(movie); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        await using var transaction = outer ? await db.Database.BeginTransactionAsync() : null;
        var sentinel = new Movie { Name = "Outer work" };
        if (outer) { db.Add(sentinel); await db.SaveChangesAsync(); }
        var store = new MetadataStore(db);
        foreach (var injectFailure in new[] { false, true, false })
        {
            observer.Commands = 0;
            observer.Transactions.Clear();
            observer.FailAt = injectFailure ? 2 : null;
            observer.Enabled = true;
            if (injectFailure)
                await Assert.ThrowsAsync<InjectedFailure>(() => store.GetItemSnapshotAsync(movie.Id));
            else
            {
                var snapshot = (await store.GetItemSnapshotAsync(movie.Id))!;
                Assert.Equal("Movie", snapshot.Name);
                Assert.Equal(movie.Revision, snapshot.Revision);
            }
            observer.Enabled = false;
            Assert.True(observer.Commands >= (injectFailure ? 2 : 6));
            Assert.Single(observer.Transactions);
            Assert.DoesNotContain(null, observer.Transactions);
            Assert.Same(transaction, db.Database.CurrentTransaction);
            if (outer) Assert.True(await db.Movies.AnyAsync(item => item.Id == sentinel.Id));
        }
        if (outer)
        {
            Assert.True(await db.Movies.AnyAsync(item => item.Id == sentinel.Id));
            await transaction!.RollbackAsync(); db.ChangeTracker.Clear();
            Assert.False(await db.Movies.AnyAsync(item => item.Id == sentinel.Id));
        }
        else
        {
            Assert.Null(await store.GetItemSnapshotAsync(Guid.NewGuid()));
            Assert.Null(db.Database.CurrentTransaction);
        }
    }

    private sealed class InjectedFailure : Exception;
    private sealed class SnapshotObserver : DbCommandInterceptor
    {
        public bool Enabled;
        public int Commands;
        public int? FailAt;
        public HashSet<DbTransaction?> Transactions { get; } = [];
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (Enabled)
            {
                Transactions.Add(command.Transaction);
                if (++Commands == FailAt) throw new InjectedFailure();
            }
            return ValueTask.FromResult(result);
        }
    }
}
