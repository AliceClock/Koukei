using Koukei.Application;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Audio.AudioBook;
using Koukei.Data.Entities.Document.Book;
using Koukei.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.Application.Tests;

public sealed class MediaRelationBoundaryBusTests
{
    [Theory]
    [InlineData(false, false)] [InlineData(false, true)]
    [InlineData(true, false)] [InlineData(true, true)]
    public async Task Relation_and_both_revisions_roll_back_and_only_actual_own_commit_notifies(bool borrow, bool remove)
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("relations-boundary");
        await using var provider = new ServiceCollection().AddKoukeiApplication(Path.Combine(temp.Path, "db.sqlite")).BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var audio = new AudioBook { Name = "Same" }; var book = new Book { Name = "Same" };
        db.AddRange(audio, book); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var bus = scope.ServiceProvider.GetRequiredService<IMediaRelationsBus>();
        var relation = new Koukei.Application.Models.MediaRelation(Guid.NewGuid(), audio.Id, book.Id, MediaRelationKind.AudioAdaptation, 0);
        if (remove) await bus.SaveAsync(new(audio.Id, [relation], new Dictionary<Guid, long> { [audio.Id] = audio.Revision, [book.Id] = book.Revision }), token);
        var original = await bus.GetAsync(audio.Id, token);
        var versions = await db.MediaItems.AsNoTracking().OrderBy(x => x.Id).Select(x => new { x.Id, x.Revision, x.DateLastSaved }).ToArrayAsync(token);
        var request = new MediaRelationSave(audio.Id, remove ? [] : [relation], versions.ToDictionary(x => x.Id, x => x.Revision));
        var changes = provider.GetRequiredService<MediaContentChangeNotifier>(); var before = changes.Revision;
        await using var outer = borrow ? await db.Database.BeginTransactionAsync(token) : null;
        var sentinel = new MediaLibrary { Name = "Prior" }; db.Add(sentinel); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectRelationRevision BEFORE UPDATE ON MediaItems WHEN (SELECT min(Revision) != max(Revision) FROM MediaItems) BEGIN SELECT RAISE(ABORT, 'relation failure'); END", token);
        var failure = await Assert.ThrowsAnyAsync<Exception>(() => bus.SaveAsync(request, token)); Assert.Contains("relation failure", failure.ToString());
        Assert.Equal(before, changes.Revision); Assert.False(db.HasPendingChanges); Assert.Same(outer, db.Database.CurrentTransaction);
        Assert.Equal(original.Relations, (await bus.GetAsync(audio.Id, token)).Relations);
        Assert.Equal(versions, await db.MediaItems.AsNoTracking().OrderBy(x => x.Id).Select(x => new { x.Id, x.Revision, x.DateLastSaved }).ToArrayAsync(token));
        Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectRelationRevision", token);
        await bus.SaveAsync(request, token); Assert.Equal(before + (borrow ? 0 : 1), changes.Revision);
        var current = await bus.GetAsync(audio.Id, token);
        Assert.Equal(request.Relations, current.Relations);
        Assert.Equal(request.Relations, (await bus.GetAsync(book.Id, token)).Relations);
        await bus.SaveAsync(new(audio.Id, current.Relations, current.Items.ToDictionary(x => x.Id, x => x.Revision)), token);
        Assert.Equal(before + (borrow ? 0 : 1), changes.Revision);
        await Assert.ThrowsAsync<MediaRelationConflictException>(() => bus.SaveAsync(request, token));
        Assert.Equal(before + (borrow ? 0 : 1), changes.Revision);
        if (outer is not null)
        {
            await outer.RollbackAsync(token); db.ChangeTracker.Clear();
            Assert.Equal(original.Relations, (await bus.GetAsync(audio.Id, token)).Relations);
            Assert.Equal(versions, await db.MediaItems.AsNoTracking().OrderBy(x => x.Id).Select(x => new { x.Id, x.Revision, x.DateLastSaved }).ToArrayAsync(token));
            Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token)); Assert.Equal(before, changes.Revision);
        }
        var draft = new MediaLibrary { Name = "Unsaved" }; db.Add(draft);
        await Assert.ThrowsAsync<InvalidOperationException>(() => bus.SaveAsync(request, token));
        Assert.Equal(EntityState.Added, db.Entry(draft).State); Assert.Equal(before + (borrow ? 0 : 1), changes.Revision);
        Assert.False(await db.MediaLibraries.AsNoTracking().AnyAsync(x => x.Id == draft.Id, token));
    }
}
