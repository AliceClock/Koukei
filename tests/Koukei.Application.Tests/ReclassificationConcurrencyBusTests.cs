using Koukei.Application;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.Application.Tests;

public sealed class ReclassificationConcurrencyBusTests
{
    [Fact]
    public async Task Conflicts_keep_the_saved_type_and_only_owned_changes_publish()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("reclassification-concurrency");
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, "koukei.db")).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var parent = new MovieSeries { Name = "Series" }; var movie = new Movie { Name = "Movie", Membership = MediaMembership.ForParent(parent) };
        db.AddRange(parent, movie); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var bus = scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>();
        var notifier = services.GetRequiredService<MediaContentChangeNotifier>(); var baseline = notifier.Revision;
        var original = await bus.ReadReclassificationRevisionsAsync([movie.Id], token); Assert.Equal(2, original.Count);
        IReadOnlyList<MediaCategoryAssignment> Request(MediaLibraryCategory category) => [new() { ItemId = movie.Id, Category = category }];
        await bus.ReclassifyAsync(Request(MediaLibraryCategory.Movie), original, token);
        Assert.Equal(baseline, notifier.Revision);
        await bus.ReclassifyAsync(Request(MediaLibraryCategory.VideoRecording), original, token);
        Assert.Equal(baseline + 1, notifier.Revision);
        Assert.True(await db.VideoRecordings.AnyAsync(item => item.Id == movie.Id, token));
        Assert.Empty(await db.MediaMemberships.ToArrayAsync(token));
        await Assert.ThrowsAsync<MediaRelationConflictException>(() => bus.ReclassifyAsync(Request(MediaLibraryCategory.Movie), original, token));
        Assert.Equal(baseline + 1, notifier.Revision);
        var current = await bus.ReadReclassificationRevisionsAsync([movie.Id], token);
        await using (var transaction = await db.Database.BeginTransactionAsync(token))
        {
            await bus.ReclassifyAsync(Request(MediaLibraryCategory.Movie), current, token);
            Assert.Equal(baseline + 1, notifier.Revision); Assert.True(await db.Movies.AnyAsync(item => item.Id == movie.Id, token));
            await transaction.RollbackAsync(token);
        }
        Assert.True(await db.VideoRecordings.AnyAsync(item => item.Id == movie.Id, token));
        await bus.ReclassifyAsync(Request(MediaLibraryCategory.Movie), current, token);
        Assert.Equal(baseline + 2, notifier.Revision);
    }
}
