using Koukei.Application;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.Application.Tests;

public sealed class DeletionContractBusTests
{
    [Fact]
    public async Task Deletion_uses_explicit_preview_and_only_owned_commits_publish()
    {
        Assert.Null(typeof(IMediaLibraryBus).GetMethod("DeleteAsync"));
        Assert.Null(typeof(IMediaCollectionBus).GetMethod("DeleteAsync"));
        Assert.Null(typeof(IMediaCollectionBus).GetMethod("DeleteAlbumWithTracksAsync"));
        Assert.Null(typeof(IMediaCollectionBus).GetMethod("RemoveItemsAsync"));
        var token = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("deletion-contract");
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, "koukei.db")).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var parent = new MovieSeries { Name = "Parent" }; var movie = new Movie { Name = "Movie", Membership = MediaMembership.ForParent(parent) };
        db.AddRange(parent, movie); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var bus = scope.ServiceProvider.GetRequiredService<IMediaLifecycleBus>();
        var changes = services.GetRequiredService<MediaContentChangeNotifier>(); var baseline = changes.Revision;
        var request = new MediaDeletionRequest { Operation = MediaDeletionOperation.CollectionMembership, OwnerId = parent.Id, Ids = [movie.Id] };
        var preview = await bus.PreviewDeleteAsync(request, token);
        await using (var transaction = await db.Database.BeginTransactionAsync(token))
        {
            await bus.DeleteAsync(request, preview.Token, token); Assert.Equal(baseline, changes.Revision);
            Assert.Empty(await db.MediaMemberships.ToArrayAsync(token)); await transaction.RollbackAsync(token);
        }
        Assert.Single(await db.MediaMemberships.ToArrayAsync(token));
        await bus.DeleteAsync(request, preview.Token, token); Assert.Equal(baseline + 1, changes.Revision);
        await Assert.ThrowsAsync<MediaDeletionChangedException>(() => bus.DeleteAsync(request, preview.Token, token));
        Assert.Equal(baseline + 1, changes.Revision); Assert.True(await db.Movies.AnyAsync(token));
        var records = new MediaDeletionRequest { Operation = MediaDeletionOperation.LibraryRecords, Ids = [movie.Id] };
        var recordPreview = await bus.PreviewDeleteAsync(records, token);
        await bus.DeleteAsync(records, recordPreview.Token, token); Assert.Equal(baseline + 2, changes.Revision);
        Assert.False(await db.Movies.AnyAsync(token)); Assert.True(await db.MovieSeries.AnyAsync(token));
    }
}
