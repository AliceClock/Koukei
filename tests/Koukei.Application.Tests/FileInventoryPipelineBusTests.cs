using Koukei.Application;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.Application.Tests;

public sealed class FileInventoryPipelineBusTests
{
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Registration_and_media_creation_are_one_atomic_pipeline_with_outer_savepoint(bool borrow)
    {
        var token = TestContext.Current.CancellationToken; using var directory = new TempDirectory("inventory-pipeline");
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, "db.sqlite")).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope(); await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var library = new MediaLibrary { Name = "Library", ItemKind = Koukei.Data.Enums.MediaItemKind.Movie }; db.Add(library); await db.SaveChangesAsync(token);
        var bus = scope.ServiceProvider.GetRequiredService<IMediaFileBus>(); var path = Path.Combine(directory.Path, "movie.mkv");
        await File.WriteAllBytesAsync(path, [1, 2, 3], token);
        await using var outer = borrow ? await db.Database.BeginTransactionAsync(token) : null;
        var sentinel = new MediaLibrary { Name = "Prior" }; db.Add(sentinel); await db.SaveChangesAsync(token);
        Task Write() => bus.RegisterDiscoveredFileAsync(new() { Path = path, LibraryId = library.Id }, token);
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectInventoryPipeline BEFORE INSERT ON MediaItems BEGIN SELECT RAISE(ABORT, 'failure'); END", token);
        var error = await Assert.ThrowsAsync<DbUpdateException>(Write); Assert.Contains("failure", error.InnerException!.Message);
        Assert.False(db.HasPendingChanges); Assert.Same(outer, db.Database.CurrentTransaction);
        Assert.Empty(await db.MediaFiles.ToArrayAsync(token)); Assert.Empty(await db.MediaItems.ToArrayAsync(token)); Assert.Empty(await db.VersionParts.ToArrayAsync(token));
        Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectInventoryPipeline", token); await Write();
        Assert.Single(await db.MediaFiles.ToArrayAsync(token)); Assert.Single(await db.MediaItems.ToArrayAsync(token)); Assert.Single(await db.VersionParts.ToArrayAsync(token));
        Assert.Empty(await db.LibraryMemberships.ToArrayAsync(token));
        Assert.Equal(library.Revision, await db.MediaLibraries.Where(x => x.Id == library.Id).Select(x => x.Revision).SingleAsync(token));
        Assert.Equal(library.Id, (await db.MediaFiles.AsNoTracking().SingleAsync(token)).Discovery?.LibraryId);
        if (outer is not null)
        {
            await outer.RollbackAsync(token); db.ChangeTracker.Clear();
            Assert.Empty(await db.MediaFiles.ToArrayAsync(token)); Assert.Empty(await db.MediaItems.ToArrayAsync(token)); Assert.Empty(await db.VersionParts.ToArrayAsync(token));
            Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
        }
        Assert.True(File.Exists(path));
    }
}
