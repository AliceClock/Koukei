using Koukei.Application;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.Data;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.Application.Tests;

public sealed class PlaylistCommitNotificationTests
{
    [Fact]
    public async Task Direct_and_lifecycle_writes_notify_once_only_for_committed_changes()
    {
        var token = TestContext.Current.CancellationToken; using var directory = new TempDirectory("playlist-notifications");
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, "koukei.db")).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var first = new Movie { Name = "First" }; var second = new Movie { Name = "Second" };
        db.AddRange(first, second); await db.SaveChangesAsync(token);
        var bus = scope.ServiceProvider.GetRequiredService<IPlaylistBus>();
        var lifecycle = scope.ServiceProvider.GetRequiredService<IMediaLifecycleBus>();
        var changes = services.GetRequiredService<MediaContentChangeNotifier>(); var baseline = changes.Revision;
        var direct = await bus.CreateAsync("Direct", cancellationToken: token); Assert.Equal(baseline + 1, changes.Revision);
        var list = await lifecycle.CreatePlaylistAsync("List", cancellationToken: token); Assert.Equal(baseline + 2, changes.Revision);
        var unchanged = await bus.UpdateAsync(list.Id, list.Revision, list.Name, list.Description, token);
        Assert.Equal(list.Revision, unchanged.Revision); Assert.Equal(baseline + 2, changes.Revision);
        var updated = await bus.UpdateAsync(list.Id, list.Revision, "Renamed", cancellationToken: token);
        Assert.Equal(baseline + 3, changes.Revision);
        var added = await bus.AddItemsAsync(list.Id, [first.Id, second.Id], updated.Revision, token);
        Assert.Equal(baseline + 4, changes.Revision);
        await bus.AddItemsAsync(list.Id, [first.Id], added.Revision, token);
        Assert.Equal(baseline + 4, changes.Revision);
        await Assert.ThrowsAsync<PlaylistConflictException>(() => bus.AddItemsAsync(list.Id, [], updated.Revision, token));
        Assert.Equal(baseline + 4, changes.Revision);
        var entries = await db.PlaylistItems.AsNoTracking().OrderBy(x => x.SortOrder).ToArrayAsync(token);
        Assert.False(await bus.MoveItemAsync(entries[0].Id, 0, added.Revision, token));
        Assert.Equal(baseline + 4, changes.Revision);
        Assert.True(await bus.MoveItemAsync(entries[0].Id, 1, added.Revision, token));
        Assert.Equal(baseline + 5, changes.Revision);
        var current = (await bus.GetAsync(list.Id, token))!;
        Assert.True(await bus.RemoveItemAsync(entries[0].Id, current.Revision, token)); Assert.Equal(baseline + 6, changes.Revision);
        Assert.False(await bus.RemoveItemAsync(entries[0].Id, current.Revision, token)); Assert.Equal(baseline + 6, changes.Revision);
        current = (await bus.GetAsync(list.Id, token))!;
        Assert.Equal(1, await bus.ClearAsync(list.Id, current.Revision, token)); Assert.Equal(baseline + 7, changes.Revision);
        current = (await bus.GetAsync(list.Id, token))!;
        Assert.Equal(0, await bus.ClearAsync(list.Id, current.Revision, token)); Assert.Equal(baseline + 7, changes.Revision);
        Assert.True(await bus.DeleteAsync(list.Id, current.Revision, token)); Assert.Equal(baseline + 8, changes.Revision);
        Assert.False(await bus.DeleteAsync(list.Id, current.Revision, token)); Assert.Equal(baseline + 8, changes.Revision);
        await using (var transaction = await db.Database.BeginTransactionAsync(token))
        {
            await lifecycle.CreatePlaylistAsync("Uncommitted", cancellationToken: token);
            await bus.AddItemsAsync(direct.Id, [first.Id], direct.Revision, token);
            Assert.Equal(baseline + 8, changes.Revision); await transaction.RollbackAsync(token);
        }
        db.ChangeTracker.Clear(); Assert.Single(await db.Playlists.ToArrayAsync(token));
        Assert.Equal(direct.Revision, (await bus.GetAsync(direct.Id, token))!.Revision);
        Assert.Empty(await db.PlaylistItems.ToArrayAsync(token));
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectEntry BEFORE INSERT ON PlaylistItems BEGIN SELECT RAISE(ABORT, 'Injected failure'); END;", token);
        await Assert.ThrowsAsync<DbUpdateException>(() => bus.AddItemsAsync(direct.Id, [first.Id], direct.Revision, token));
        Assert.Equal(baseline + 8, changes.Revision); Assert.Empty(await db.PlaylistItems.ToArrayAsync(token));
    }
}
