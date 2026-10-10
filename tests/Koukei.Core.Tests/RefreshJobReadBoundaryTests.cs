using System.Data.Common;
using Koukei.Data;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Koukei.Core.Tests;

public sealed class RefreshJobReadBoundaryTests
{
    [Theory]
    [InlineData(false, false)] [InlineData(false, true)]
    [InlineData(true, false)] [InlineData(true, true)]
    public async Task Multi_query_reads_use_one_snapshot_and_keep_outer_work_and_drafts(bool list, bool borrow)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        var observer = new Observer();
        await using var db = new KoukeiDbContext(new DbContextOptionsBuilder<KoukeiDbContext>().UseSqlite(connection).AddInterceptors(observer).Options);
        await db.Database.MigrateAsync(); var movie = new Movie { Name = "Movie" }; var library = new MediaLibrary { Name = "Original" };
        db.AddRange(movie, library); await db.SaveChangesAsync(); var store = new MetadataStore(db);
        var job = await store.CreateRefreshJobAsync(new(null, MetadataRefreshTrigger.Manual, MetadataRefreshMode.FillMissing, [movie.Id]));
        await store.StartRefreshJobAsync(job.Id); db.ChangeTracker.Clear();
        await using var outer = borrow ? await db.Database.BeginTransactionAsync() : null;
        var sentinel = new MediaLibrary { Name = "Prior work" };
        if (borrow) { db.Add(sentinel); await db.SaveChangesAsync(); }
        var draft = await db.MediaLibraries.SingleAsync(x => x.Id == library.Id); draft.Name = "Unsaved";
        async Task Read()
        {
            if (list)
            {
                var page = await store.GetRefreshJobsAsync(take: 60); Assert.Equal(1, page.TotalCount); Assert.Equal(job.Id, Assert.Single(page.Items).Id);
            }
            else
            {
                var value = (await store.GetRefreshJobAsync(job.Id))!; Assert.Equal(MetadataRefreshJobStatus.Running, value.Status);
                Assert.Equal(movie.Id, Assert.Single(value.Items).ItemId);
            }
        }
        foreach (var injectFailure in new[] { false, true, false })
        {
            observer.Commands = 0;
            observer.Transactions.Clear();
            observer.FailAt = injectFailure ? 2 : null;
            observer.Enabled = true;
            if (injectFailure) await Assert.ThrowsAsync<InjectedFailure>(Read); else await Read();
            observer.Enabled = false;
            Assert.True(observer.Commands >= 2);
            Assert.Single(observer.Transactions);
            Assert.DoesNotContain(null, observer.Transactions);
            Assert.Same(outer, db.Database.CurrentTransaction);
            Assert.True(db.HasPendingChanges);
            Assert.Equal("Unsaved", draft.Name);
            Assert.Equal("Original", await db.MediaLibraries.AsNoTracking().Where(x => x.Id == library.Id).Select(x => x.Name).SingleAsync());
            if (borrow) Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id));
        }
        if (outer is not null)
        {
            Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id)); await outer.RollbackAsync();
            Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id));
        }
        Assert.Null(db.Database.CurrentTransaction); Assert.Null(await store.GetRefreshJobAsync(Guid.NewGuid()));
        Assert.Null(db.Database.CurrentTransaction);
    }
    private sealed class InjectedFailure : Exception;
    private sealed class Observer : DbCommandInterceptor
    {
        public bool Enabled; public int Commands; public int? FailAt;
        public HashSet<DbTransaction?> Transactions { get; } = [];
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (Enabled) { Transactions.Add(command.Transaction); if (++Commands == FailAt) throw new InjectedFailure(); }
            return ValueTask.FromResult(result);
        }
    }
}
