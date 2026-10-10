using Koukei.Application;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.Application.Tests;

public sealed class ThumbnailPreparedBusTests
{
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Public_thumbnail_preparation_freezes_facts_and_retries_atomic_write_without_notifications(bool borrow)
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("prepared-thumbnail");
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(temp.Path, "db.sqlite")).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var bus = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
        var changes = services.GetRequiredService<MediaContentChangeNotifier>();
        var movie = new Koukei.Data.Entities.Video.Movie.Movie { Name = "Movie" };
        db.Add(movie); await db.SaveChangesAsync(token);
        var path = Path.Combine(temp.Path, "derived.png");
        await File.WriteAllBytesAsync(path, [1, 2, 3], token);
        var prepared = await bus.PrepareThumbnailAsync(movie.Id, path, token);
        Assert.Equal(movie.Id, prepared.ItemId);
        Assert.Equal(movie.Revision, prepared.ExpectedRevision);
        Assert.Equal(new[] { "ExpectedRevision", "ItemId" }, typeof(ThumbnailPreparedWrite).GetProperties().Select(x => x.Name).Order().ToArray());
        File.Delete(path);
        await using var outer = borrow ? await db.Database.BeginTransactionAsync(token) : null;
        var sentinel = new MediaLibrary { Name = "Prior" };
        db.Add(sentinel); await db.SaveChangesAsync(token);
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectPreparedThumbnail BEFORE INSERT ON LinkedImages BEGIN SELECT RAISE(ABORT, 'thumbnail failure'); END", token);
        await Assert.ThrowsAsync<DbUpdateException>(() => bus.SavePreparedThumbnailAsync(prepared, token));
        Assert.Empty(await db.MediaFiles.ToArrayAsync(token));
        Assert.Empty(await db.LinkedImages.ToArrayAsync(token));
        Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
        Assert.Same(outer, db.Database.CurrentTransaction);
        Assert.Equal(0, changes.Revision);
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectPreparedThumbnail", token);
        var saved = await bus.SavePreparedThumbnailAsync(prepared, token);
        Assert.NotNull(saved);
        Assert.Equal(3, (await db.MediaFiles.AsNoTracking().SingleAsync(token)).FileSize);
        Assert.Equal(saved.Id, (await db.LinkedImages.AsNoTracking().SingleAsync(token)).MediaFileId);
        Assert.Equal(movie.Revision, await db.MediaItems.Where(x => x.Id == movie.Id).Select(x => x.Revision).SingleAsync(token));
        Assert.Equal(0, changes.Revision);
        if (outer is not null)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => bus.PrepareThumbnailAsync(movie.Id, path, token));
            await outer.RollbackAsync(token); db.ChangeTracker.Clear();
            Assert.Empty(await db.MediaFiles.ToArrayAsync(token));
            Assert.Empty(await db.LinkedImages.ToArrayAsync(token));
            Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
        }
    }
}
