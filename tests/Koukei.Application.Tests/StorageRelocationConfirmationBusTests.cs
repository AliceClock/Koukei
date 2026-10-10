using Koukei.Application;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.Application.Tests;

public sealed class StorageRelocationConfirmationBusTests
{
    [Fact]
    public async Task Listed_source_cannot_be_reconfirmed_after_related_scan_changes()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("relocation-original");
        await using var provider = new ServiceCollection().AddKoukeiApplication(Path.Combine(temp.Path, "db.sqlite")).BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var bus = scope.ServiceProvider.GetRequiredService<IStorageLocationBus>();
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var root = await bus.RegisterAsync(Path.Combine(temp.Path, "source"), token);
        var listed = Assert.Single((await bus.GetAsync(cancellationToken: token)).Items);
        Assert.NotNull(listed.Original);
        var changes = provider.GetRequiredService<MediaContentChangeNotifier>();
        var before = changes.Revision;
        db.Add(new MediaLibraryRoot { Path = root.Path, MediaLibrary = new MediaLibrary { Name = "Scan" } });
        await db.SaveChangesAsync(token);
        await Assert.ThrowsAsync<StorageLocationConflictException>(() => bus.ConfirmRelocationAsync(listed.Original, Path.Combine(temp.Path, "target"), token));
        Assert.Equal(before, changes.Revision);
        Assert.Equal(root.Path, await db.StorageRoots.Where(x => x.Id == root.Id).Select(x => x.Path).SingleAsync(token));
    }

    [Fact]
    public async Task Confirmed_destination_rejects_late_inventory_and_foreign_database_without_notification()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("relocation-target");
        await using var provider = new ServiceCollection().AddKoukeiApplication(Path.Combine(temp.Path, "db.sqlite")).BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var bus = scope.ServiceProvider.GetRequiredService<IStorageLocationBus>();
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var root = await bus.RegisterAsync(Path.Combine(temp.Path, "source"), token);
        db.Add(new MediaFile { Path = Path.Combine(root.Path, "movie.mkv") });
        await db.SaveChangesAsync(token);
        var current = Assert.Single((await bus.GetAsync(cancellationToken: token)).Items);
        var destination = Path.Combine(temp.Path, "target");
        var original = await bus.ConfirmRelocationAsync(current.Original!, destination, token);
        var changes = provider.GetRequiredService<MediaContentChangeNotifier>();
        var before = changes.Revision;
        db.Add(new MediaFile { Path = Path.Combine(destination, "movie.mkv") });
        await db.SaveChangesAsync(token);
        await Assert.ThrowsAsync<StorageLocationConflictException>(() => bus.RelocateAsync(original, token));
        await Assert.ThrowsAsync<StorageLocationConflictException>(() => bus.RelocateAsync(original, token));
        Assert.Equal(before, changes.Revision);
        Assert.False(db.HasPendingChanges);
        Assert.Equal(root.Path, await db.StorageRoots.Where(x => x.Id == root.Id).Select(x => x.Path).SingleAsync(token));
        await using var foreign = new ServiceCollection().AddKoukeiApplication(Path.Combine(temp.Path, "foreign.sqlite")).BuildServiceProvider();
        await using var foreignScope = foreign.CreateAsyncScope();
        await foreignScope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => foreignScope.ServiceProvider.GetRequiredService<IStorageLocationBus>().RelocateAsync(original, token));
        Assert.Equal(0, foreign.GetRequiredService<MediaContentChangeNotifier>().Revision);
        Assert.Empty(await foreignScope.ServiceProvider.GetRequiredService<KoukeiDbContext>().StorageRoots.ToArrayAsync(token));
    }
}
