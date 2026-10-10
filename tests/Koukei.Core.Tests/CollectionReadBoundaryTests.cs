using Koukei.Core.Tests.Infrastructure;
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

public sealed class CollectionReadBoundaryTests
{
    public static IEnumerable<object[]> Cases() =>
        from operation in new[] { "search", "detail", "items" }
        from borrow in new[] { false, true }
        select new object[] { operation, borrow };

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Collection_reads_share_snapshot_and_preserve_drafts_and_outer_work(string operation, bool borrow)
    {
        var token = TestContext.Current.CancellationToken;
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync(token);
        var observer = new Observer();
        await using var db = new KoukeiDbContext(new DbContextOptionsBuilder<KoukeiDbContext>().UseSqlite(connection).AddInterceptors(observer).Options);
        await TestDatabase.CopyTemplateIntoAsync(connection, token);
        var collection = new MovieSeries { Name = "Collection" };
        var movie = new Movie { Name = "Movie", Membership = MediaMembership.ForParent(collection) };
        var library = new MediaLibrary { Name = "Original" };
        db.AddRange(collection, movie, library); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var service = new MediaCollectionService(db);
        await using var outer = borrow ? await db.Database.BeginTransactionAsync(token) : null;
        var sentinel = new MediaLibrary { Name = "Prior work" };
        if (borrow) { db.Add(sentinel); await db.SaveChangesAsync(token); }
        var draft = await db.MediaLibraries.SingleAsync(x => x.Id == library.Id, token); draft.Name = "Unsaved";
        async Task Read()
        {
            switch (operation)
            {
                case "search":
                    var page = await service.SearchAsync(new() { Kind = MediaItemKind.MovieSeries }, token);
                    Assert.Equal(1, page.TotalCount); Assert.Equal(collection.Id, Assert.Single(page.Items).Id);
                    Assert.Equal(1, Assert.Single(page.Items).ItemCount); break;
                case "detail":
                    var detail = await service.GetAsync(collection.Id, token);
                    Assert.NotNull(detail); Assert.Equal(collection.Id, detail.Id); Assert.Equal(1, detail.ItemCount); break;
                default:
                    var items = await service.GetItemsAsync(new() { CollectionId = collection.Id }, token);
                    Assert.Equal(1, items.TotalCount); Assert.Equal(movie.Id, Assert.Single(items.Items).Id); break;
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
            Assert.Equal("Original", await db.MediaLibraries.AsNoTracking().Where(x => x.Id == library.Id).Select(x => x.Name).SingleAsync(token));
            if (borrow) Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
        }
        if (outer is not null)
        {
            Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token)); await outer.RollbackAsync(token);
            Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
        }
        Assert.Null(db.Database.CurrentTransaction);
        Assert.Null(await service.GetAsync(Guid.NewGuid(), token));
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
