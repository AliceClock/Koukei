using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class CreditTransactionBoundaryTests
{
    [Theory]
    [InlineData("person", false)] [InlineData("person", true)]
    [InlineData("studio", false)] [InlineData("studio", true)]
    [InlineData("association", false)] [InlineData("association", true)]
    public async Task Final_failure_rolls_back_only_this_save_and_original_request_can_retry(string kind, bool borrow)
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var person = new Person { Name = "Existing" }; var studio = new Studio { Name = "Company" };
        var movie = new Movie { Name = "Movie" };
        movie.RelatedPeople.Add(new() { Person = person, Role = RoleKind.Actor, RoleName = "Old role" });
        db.AddRange(movie, studio); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var version = movie.Revision; var oldCredit = await db.ItemPeople.AsNoTracking().SingleAsync();
        var newId = Guid.NewGuid(); var store = new CreditMetadataStore(db); var associations = new MediaCreditAssociationStore(db);
        var write = new CreditProfileWrite(0, new HashSet<int> { 0, 1 }, "Biography",
            [new("Site", "https://example.com")], null, null, new Dictionary<int, bool> { [0] = true },
            new("tmdb", kind == "person" ? "person" : "company", "42", "https://example.com/42"));
        Task Save() => kind == "association" ? associations.SaveAsync(movie.Id, version,
            [new(newId, "New person", RoleKind.Actor, "New role", "Alias")], default)
            : store.SaveAsync(kind == "person", kind == "person" ? person.Id : studio.Id, write);
        await using var outer = borrow ? await db.Database.BeginTransactionAsync() : null;
        var sentinel = new MediaLibrary { Name = "Prior work" }; db.Add(sentinel); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var table = kind == "association" ? "MediaMetadataFieldLocks" : "CreditFieldStates";
        await db.Database.ExecuteSqlRawAsync($"CREATE TRIGGER RejectCreditSave BEFORE INSERT ON {table} BEGIN SELECT RAISE(ABORT, 'failure'); END");
        var failure = await Assert.ThrowsAsync<DbUpdateException>(Save);
        Assert.Contains("failure", failure.InnerException!.Message);
        Assert.Same(outer, db.Database.CurrentTransaction); Assert.Empty(db.ChangeTracker.Entries());
        Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id));
        Assert.Equal(version, await db.MediaItems.Where(x => x.Id == movie.Id).Select(x => x.Revision).SingleAsync());
        Assert.Empty(await db.Set<CreditMetadataProfile>().ToArrayAsync());
        Assert.False(await db.People.AnyAsync(x => x.Id == newId));
        var restored = Assert.Single(await db.ItemPeople.AsNoTracking().ToArrayAsync());
        Assert.Equal(oldCredit.CreditId, restored.CreditId); Assert.Equal("Old role", restored.RoleName);
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectCreditSave");
        await Save(); Assert.Empty(db.ChangeTracker.Entries());
        if (kind == "association")
        {
            Assert.True(await db.People.AnyAsync(x => x.Id == newId));
            Assert.Equal("Alias", (await db.ItemPeople.AsNoTracking().SingleAsync()).CreditedAs);
            Assert.True(await db.MediaMetadataFieldLocks.AnyAsync());
        }
        else
        {
            var profile = Assert.Single(await db.Set<CreditMetadataProfile>().AsNoTracking().ToArrayAsync());
            Assert.Equal("Biography", profile.Overview); Assert.True(profile.Revision > 0);
            Assert.Single(await db.Set<CreditExternalIdentity>().ToArrayAsync());
        }
        if (outer is not null)
        {
            await outer.RollbackAsync(); db.ChangeTracker.Clear();
            Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id));
            Assert.False(await db.People.AnyAsync(x => x.Id == newId));
            Assert.Empty(await db.Set<CreditMetadataProfile>().ToArrayAsync());
            Assert.Equal("Old role", (await db.ItemPeople.AsNoTracking().SingleAsync()).RoleName);
            Assert.Equal(version, await db.MediaItems.Where(x => x.Id == movie.Id).Select(x => x.Revision).SingleAsync());
        }
    }

    [Theory]
    [InlineData("person")] [InlineData("studio")] [InlineData("association")]
    public async Task Unrelated_pending_draft_is_neither_saved_nor_discarded(string kind)
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var person = new Person { Name = "Person" }; var studio = new Studio { Name = "Company" }; var movie = new Movie { Name = "Movie" };
        var library = new MediaLibrary { Name = "Original" }; db.AddRange(person, studio, movie, library); await db.SaveChangesAsync();
        library.Name = "Unsaved draft";
        if (kind == "association") await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new MediaCreditAssociationStore(db).SaveAsync(movie.Id, movie.Revision, [], default));
        else await Assert.ThrowsAsync<InvalidOperationException>(() => new CreditMetadataStore(db).SaveAsync(kind == "person",
            kind == "person" ? person.Id : studio.Id, new(0, new HashSet<int> { 0 }, "Biography", [], null, null, new Dictionary<int, bool>())));
        Assert.True(db.HasPendingChanges); Assert.Equal("Unsaved draft", library.Name);
        Assert.Equal("Original", await db.MediaLibraries.AsNoTracking().Select(x => x.Name).SingleAsync());
        Assert.Empty(await db.Set<CreditMetadataProfile>().AsNoTracking().ToArrayAsync());
    }
}
