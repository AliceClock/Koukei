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

public sealed class MediaBrowseReadBoundaryTests
{
    public static IEnumerable<object[]> Cases() =>
        from operation in new[] { "search", "detail", "playback", "similar", "summary", "cards",
            "people-search", "people-detail", "people-works", "company-search", "company-detail", "company-works" }
        from borrow in new[] { false, true }
        select new object[] { operation, borrow };

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Related_reads_share_snapshot_and_preserve_drafts_and_outer_work(string operation, bool borrow)
    {
        var token = TestContext.Current.CancellationToken;
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync(token);
        var observer = new Observer();
        await using var db = new KoukeiDbContext(new DbContextOptionsBuilder<KoukeiDbContext>().UseSqlite(connection).AddInterceptors(observer).Options);
        await TestDatabase.CopyTemplateIntoAsync(connection, token);
        var person = new Person { Name = "Identity" }; var company = new Studio { Name = "Identity" };
        var movie = new Movie { Name = "Movie" }; var other = new Movie { Name = "Movie 2" };
        movie.RelatedPeople.Add(new() { Person = person, Role = RoleKind.Actor });
        movie.Studios.Add(new() { Studio = company });
        var library = new MediaLibrary { Name = "Original" };
        db.AddRange(movie, other, library);
        db.LibraryMemberships.AddRange(new LibraryMembership { Library = library, Item = movie }, new LibraryMembership { Library = library, Item = other });
        await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var media = new MediaLibraryService(db); var credits = new MediaCreditsService(db);
        await using var outer = borrow ? await db.Database.BeginTransactionAsync(token) : null;
        var sentinel = new MediaLibrary { Name = "Prior work" };
        if (borrow) { db.Add(sentinel); await db.SaveChangesAsync(token); }
        var draft = await db.MediaLibraries.SingleAsync(x => x.Id == library.Id, token); draft.Name = "Unsaved";
        async Task Read()
        {
            switch (operation)
            {
                case "search": Assert.Equal(2, (await media.SearchAsync(new(), token)).TotalCount); break;
                case "detail": Assert.Equal(movie.Id, (await media.GetAsync(movie.Id, cancellationToken: token))!.Id); break;
                case "playback": await media.GetPlaybackItemsAsync(new(), token); break;
                case "similar": await media.GetSimilarAsync(movie.Id, cancellationToken: token); break;
                case "summary": Assert.Equal(2, Assert.Single(await media.GetKindSummariesAsync([MediaItemKind.Movie], cancellationToken: token)).ItemCount); break;
                case "cards": Assert.Equal(movie.Id, Assert.Single(await new MediaLibraryCardQuery(db).ReadAsync([movie.Id], token)).Id); break;
                default:
                    var people = operation.StartsWith("people"); var id = people ? person.Id : company.Id;
                    if (operation.EndsWith("search")) Assert.Equal(id, Assert.Single((await credits.SearchAsync(people, new(), token)).Items).Id);
                    else if (operation.EndsWith("detail")) Assert.Equal(id, (await credits.GetAsync(people, id, token))!.Id);
                    else Assert.Equal(1, (await credits.GetWorksAsync(people, id, new(), token)).TotalCount);
                    break;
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
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Detail_reads_persisted_identity_without_returning_or_saving_a_tracked_draft(bool details)
    {
        var token = TestContext.Current.CancellationToken;
        await using var database = await Koukei.Core.Tests.Infrastructure.TestDatabase.CreateAsync();
        var db = database.Context; var movie = new Movie { Name = "Persisted" };
        db.Add(movie); await db.SaveChangesAsync(token);
        movie.Name = "Unsaved draft";
        var result = await new MediaLibraryService(db).GetAsync(movie.Id, details, token);
        Assert.NotNull(result); Assert.NotSame(movie, result); Assert.Equal("Persisted", result.Name);
        Assert.Equal("Unsaved draft", movie.Name); Assert.True(db.HasPendingChanges);
        Assert.Equal("Persisted", await db.MediaItems.AsNoTracking().Where(x => x.Id == movie.Id).Select(x => x.Name).SingleAsync(token));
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
