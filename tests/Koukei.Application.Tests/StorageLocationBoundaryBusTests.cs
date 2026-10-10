using Koukei.Application;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.Application.Tests;

public sealed class StorageLocationBoundaryBusTests
{
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Storage_notifications_follow_actual_own_commit_and_outer_rollback(bool borrow)
    {
        var token = TestContext.Current.CancellationToken; using var temp = new TempDirectory("storage-write-boundary");
        await using var provider = new ServiceCollection().AddKoukeiApplication(Path.Combine(temp.Path, "db.sqlite")).BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope(); await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>(); var bus = scope.ServiceProvider.GetRequiredService<IStorageLocationBus>();
        var changes = provider.GetRequiredService<MediaContentChangeNotifier>(); var before = changes.Revision;
        var source = Path.Combine(temp.Path, "source"); var destination = Path.Combine(temp.Path, "destination");
        await using var outer = borrow ? await db.Database.BeginTransactionAsync(token) : null;
        var sentinel = new MediaLibrary { Name = "Prior" }; db.Add(sentinel); await db.SaveChangesAsync(token);
        var registered = await bus.RegisterAsync(source, token); var afterRegister = before + (borrow ? 0 : 1);
        Assert.Equal(afterRegister, changes.Revision);
        Assert.Equal(registered.Id, (await bus.RegisterAsync(source, token)).Id); Assert.Equal(afterRegister, changes.Revision);
        await bus.RelocateFixtureAsync(registered.Id, registered.Revision, registered.Path, token); Assert.Equal(afterRegister, changes.Revision);
        var original = await bus.ConfirmRelocationAsync(registered.Original!, destination, token);
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectStorageBus BEFORE UPDATE ON StorageRoots BEGIN SELECT RAISE(ABORT, 'storage failure'); END", token);
        await Assert.ThrowsAsync<StorageLocationConflictException>(() => bus.RelocateAsync(original, token));
        Assert.Equal(afterRegister, changes.Revision); Assert.False(db.HasPendingChanges); Assert.Same(outer, db.Database.CurrentTransaction);
        Assert.Equal(registered.Path, await db.StorageRoots.Where(x => x.Id == registered.Id).Select(x => x.Path).SingleAsync(token));
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectStorageBus", token);
        var moved = await bus.RelocateAsync(original, token);
        Assert.Equal(before + (borrow ? 0 : 2), changes.Revision); Assert.Equal(registered.Revision + 1, moved.Revision);
        await bus.RelocateFixtureAsync(moved.Id, moved.Revision, moved.Path, token); Assert.Equal(before + (borrow ? 0 : 2), changes.Revision);
        if (outer is not null)
        {
            await outer.RollbackAsync(token); db.ChangeTracker.Clear();
            Assert.False(await db.StorageRoots.AnyAsync(x => x.Id == registered.Id, token));
            Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token)); Assert.Equal(before, changes.Revision);
        }
    }
}
