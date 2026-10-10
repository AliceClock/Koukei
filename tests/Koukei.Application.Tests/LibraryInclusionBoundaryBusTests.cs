using Koukei.Application;
using Koukei.Application.Services;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Document.Book;
using Koukei.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.Application.Tests;

public sealed class LibraryInclusionBoundaryBusTests
{
    [Theory]
    [InlineData(false, false)] [InlineData(false, true)] [InlineData(true, false)] [InlineData(true, true)]
    public async Task Inclusion_and_removal_roll_back_both_versions_then_retry_original_without_early_notification(bool remove, bool borrow)
    {
        var token = TestContext.Current.CancellationToken; using var temp = new TempDirectory("inclusion-boundary");
        await using var provider = new ServiceCollection().AddKoukeiApplication(Path.Combine(temp.Path, "db.sqlite")).BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope(); await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>(); var bus = scope.ServiceProvider.GetRequiredService<ILibraryMembershipBus>();
        var changes = provider.GetRequiredService<MediaContentChangeNotifier>();
        var library = new MediaLibrary { Name = "Library" }; var book = new Book { Name = "Book" };
        db.AddRange(library, book); await db.SaveChangesAsync(token);
        var initial = await bus.GetAsync(library.Id, book.Id, token);
        Assert.False(initial.Included);
        if (remove) await bus.SetIncludedAsync(initial, true, token);
        var original = await bus.GetAsync(library.Id, book.Id, token); var notification = changes.Revision;
        var date = await db.LibraryMemberships.Where(x => x.LibraryId == library.Id && x.ItemId == book.Id).Select(x => (DateTimeOffset?)x.DateAdded).SingleOrDefaultAsync(token);
        await using var outer = borrow ? await db.Database.BeginTransactionAsync(token) : null;
        var sentinel = new MediaLibrary { Name = "Prior" }; db.Add(sentinel); await db.SaveChangesAsync(token);
        // The relation and library version have already changed when the final media update fails.
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectInclusion BEFORE UPDATE ON MediaItems BEGIN SELECT RAISE(ABORT, 'inclusion failure'); END", token);
        await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() => bus.SetIncludedAsync(original, !remove, token));
        Assert.Equal(original, await bus.GetAsync(library.Id, book.Id, token)); Assert.Equal(notification, changes.Revision);
        Assert.Equal(date, await db.LibraryMemberships.Where(x => x.LibraryId == library.Id && x.ItemId == book.Id).Select(x => (DateTimeOffset?)x.DateAdded).SingleOrDefaultAsync(token));
        Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token)); Assert.False(db.HasPendingChanges); Assert.Same(outer, db.Database.CurrentTransaction);
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectInclusion", token);
        await bus.SetIncludedAsync(original, !remove, token);
        var saved = await bus.GetAsync(library.Id, book.Id, token);
        Assert.Equal(!remove, saved.Included); Assert.Equal(original.LibraryRevision + 1, saved.LibraryRevision); Assert.Equal(original.ItemRevision + 1, saved.ItemRevision);
        var committedNotification = notification + (borrow ? 0 : 1); Assert.Equal(committedNotification, changes.Revision);
        await bus.SetIncludedAsync(saved, !remove, token);
        Assert.Equal(saved, await bus.GetAsync(library.Id, book.Id, token)); Assert.Equal(committedNotification, changes.Revision);
        // Stale versions are rejected even when the requested relationship already exists.
        await Assert.ThrowsAsync<LibraryInclusionConflictException>(() => bus.SetIncludedAsync(original, !remove, token));
        Assert.Equal(committedNotification, changes.Revision);
        if (outer is not null)
        {
            await outer.RollbackAsync(token); db.ChangeTracker.Clear();
            Assert.Equal(original, await bus.GetAsync(library.Id, book.Id, token)); Assert.Equal(notification, changes.Revision);
            Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
        }
    }

    [Fact]
    public async Task Draft_and_deleted_entity_failures_preserve_relationships_and_do_not_notify()
    {
        var token = TestContext.Current.CancellationToken; using var temp = new TempDirectory("inclusion-guards");
        await using var provider = new ServiceCollection().AddKoukeiApplication(Path.Combine(temp.Path, "db.sqlite")).BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope(); await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>(); var bus = scope.ServiceProvider.GetRequiredService<ILibraryMembershipBus>();
        var changes = provider.GetRequiredService<MediaContentChangeNotifier>(); var notification = changes.Revision;
        var library = new MediaLibrary { Name = "Library" }; var book = new Book { Name = "Book" }; db.AddRange(library, book); await db.SaveChangesAsync(token);
        var original = await bus.GetAsync(library.Id, book.Id, token);
        var draft = new MediaLibrary { Name = "Draft" }; db.Add(draft);
        await Assert.ThrowsAsync<InvalidOperationException>(() => bus.SetIncludedAsync(original, false, token));
        Assert.True(db.HasPendingChanges); Assert.Contains(db.ChangeTracker.Entries<MediaLibrary>(), x => x.Entity.Id == draft.Id); Assert.Equal(notification, changes.Revision);
        db.ChangeTracker.Clear();
        await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM MediaItems WHERE Id = {book.Id}", token);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => bus.SetIncludedAsync(original, true, token));
        Assert.Empty(await db.LibraryMemberships.ToArrayAsync(token)); Assert.Equal(notification, changes.Revision);
        Assert.Equal(original.LibraryRevision, await db.MediaLibraries.Where(x => x.Id == library.Id).Select(x => x.Revision).SingleAsync(token));
    }
}
