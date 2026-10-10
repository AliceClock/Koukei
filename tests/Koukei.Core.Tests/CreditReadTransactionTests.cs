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

public sealed class CreditReadTransactionTests
{
    [Theory]
    [InlineData("person", false, false)] [InlineData("person", true, false)]
    [InlineData("studio", false, false)] [InlineData("studio", true, false)]
    [InlineData("association", false, false)] [InlineData("association", true, false)]
    [InlineData("candidates", false, false)] [InlineData("candidates", true, false)]
    [InlineData("person", false, true)] [InlineData("person", true, true)]
    [InlineData("studio", false, true)] [InlineData("studio", true, true)]
    [InlineData("association", false, true)] [InlineData("association", true, true)]
    [InlineData("candidates", false, true)] [InlineData("candidates", true, true)]
    public async Task Entire_read_uses_one_snapshot_without_committing_or_discarding_outer_work_or_drafts(string kind, bool borrow, bool fail)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        var observer = new ReadObserver();
        await using var db = new KoukeiDbContext(new DbContextOptionsBuilder<KoukeiDbContext>().UseSqlite(connection).AddInterceptors(observer).Options);
        await db.Database.MigrateAsync();
        var person = new Person { Name = "Person" }; var zero = new Person { Name = "Zero works" }; var studio = new Studio { Name = "Company" };
        var movie = new Movie { Name = "Movie" }; var library = new MediaLibrary { Name = "Original" };
        movie.RelatedPeople.Add(new() { Person = person, Role = RoleKind.Actor, CreditedAs = "Alias" });
        db.AddRange(movie, zero, studio, library);
        CreditMetadataProfile Profile(bool isPerson) => new() { PersonId = isPerson ? person.Id : null, StudioId = isPerson ? null : studio.Id,
            Revision = 3, Overview = "Biography", Links = [new() { Label = "Site", Url = "https://example.com" }],
            Identities = [new() { ProviderKey = "tmdb", ResourceType = isPerson ? "person" : "company", ExternalId = "42", CanonicalUrl = "https://example.com/42" }],
            Fields = [new() { Field = 0, IsLocked = true, IsManual = true }] };
        db.AddRange(Profile(true), Profile(false)); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        await using var outer = borrow ? await db.Database.BeginTransactionAsync() : null;
        var sentinel = new MediaLibrary { Name = "Prior work" };
        if (borrow) { db.Add(sentinel); await db.SaveChangesAsync(); db.ChangeTracker.Clear(); }
        var draft = await db.MediaLibraries.SingleAsync(x => x.Id == library.Id); draft.Name = "Unsaved draft";
        async Task Read()
        {
            if (kind is "person" or "studio")
            {
                var value = await new CreditMetadataStore(db).ReadAsync(kind == "person", kind == "person" ? person.Id : studio.Id);
                Assert.NotNull(value); Assert.Equal(3, value.Revision); Assert.Equal("Biography", value.Overview);
                Assert.Single(value.Links); Assert.Single(value.Identities); Assert.True(Assert.Single(value.Fields).IsLocked);
            }
            else if (kind == "association")
            {
                var value = await new MediaCreditAssociationStore(db).ReadAsync(movie.Id, default);
                Assert.Equal(movie.Revision, value.Revision); Assert.Equal("Alias", Assert.Single(value.Credits).CreditedAs);
            }
            else
            {
                var page = await new MediaCreditAssociationStore(db).SearchAsync(null, null, 60, default);
                Assert.Equal(2, page.TotalCount); Assert.Equal(2, page.Items.Count);
                var candidate = Assert.Single(page.Items, x => x.Id == person.Id);
                Assert.Equal("Movie", Assert.Single(candidate.Works)); Assert.Single(candidate.Identities);
                Assert.Equal(0, Assert.Single(page.Items, x => x.Id == zero.Id).WorkCount);
            }
        }
        observer.Enabled = true; observer.FailAt = fail ? 2 : null;
        if (fail) await Assert.ThrowsAsync<InjectedFailure>(Read); else await Read();
        observer.Enabled = false;
        Assert.True(observer.Commands >= 2); Assert.Single(observer.Transactions); Assert.DoesNotContain(null, observer.Transactions);
        Assert.Same(outer, db.Database.CurrentTransaction);
        Assert.True(db.HasPendingChanges); Assert.Equal("Unsaved draft", draft.Name);
        Assert.Equal("Original", await db.MediaLibraries.AsNoTracking().Where(x => x.Id == library.Id).Select(x => x.Name).SingleAsync());
        await Read(); // Failure must not poison the context or dispose the caller's transaction.
        db.ChangeTracker.Clear();
        if (outer is not null)
        {
            Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id));
            await outer.RollbackAsync(); db.ChangeTracker.Clear();
            Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id));
        }
        Assert.Null(db.Database.CurrentTransaction);
        Assert.Null(await new CreditMetadataStore(db).ReadAsync(true, Guid.NewGuid()));
        await Assert.ThrowsAsync<CreditAssociationException>(() => new MediaCreditAssociationStore(db).ReadAsync(Guid.NewGuid(), default));
        Assert.Empty((await new MediaCreditAssociationStore(db).SearchAsync("not found", null, 60, default)).Items);
        Assert.Null(db.Database.CurrentTransaction);
    }

    private sealed class InjectedFailure : Exception;
    private sealed class ReadObserver : DbCommandInterceptor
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
