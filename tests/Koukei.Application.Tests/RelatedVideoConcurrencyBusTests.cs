using Koukei.Application;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.Data;
using Koukei.Data.Entities.Video;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.Application.Tests;

public sealed class RelatedVideoConcurrencyBusTests
{
    [Fact]
    public async Task Only_committed_related_video_changes_publish_and_stale_edits_keep_the_winner()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("related-video-concurrency");
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, "koukei.db")).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var owner = new Movie { Name = "Owner" }; var other = new Movie { Name = "Other" }; var video = new VideoRecording { Name = "Clip" };
        db.AddRange(owner, other, video); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var bus = scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>();
        var notifier = services.GetRequiredService<MediaContentChangeNotifier>(); var baseline = notifier.Revision;
        async Task<Dictionary<Guid, long>> Read() => await db.MediaItems.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Revision, token);
        var original = await Read();
        await bus.SetRelatedVideoAsync(video.Id, owner.Id, MediaRelatedVideoKind.Trailer, original, cancellationToken: token);
        Assert.Equal(baseline + 1, notifier.Revision);
        var current = await Read();
        await Assert.ThrowsAsync<MediaRelationConflictException>(() => bus.SetRelatedVideoAsync(video.Id, other.Id,
            MediaRelatedVideoKind.Other, original, allowReassign: true, cancellationToken: token));
        await Assert.ThrowsAsync<MediaRelationConflictException>(() => bus.RemoveRelatedVideoAsync(video.Id, original, token));
        await bus.SetRelatedVideoAsync(video.Id, owner.Id, MediaRelatedVideoKind.Trailer, current, cancellationToken: token);
        Assert.Equal(baseline + 1, notifier.Revision);
        await using (var transaction = await db.Database.BeginTransactionAsync(token))
        {
            await bus.SetRelatedVideoAsync(video.Id, other.Id, MediaRelatedVideoKind.Other, current, allowReassign: true, cancellationToken: token);
            Assert.Equal(baseline + 1, notifier.Revision);
            await transaction.RollbackAsync(token);
        }
        db.ChangeTracker.Clear();
        Assert.Equal(owner.Id, (await db.MediaRelatedVideos.AsNoTracking().SingleAsync(token)).OwnerItemId);
        Assert.True(await bus.RemoveRelatedVideoAsync(video.Id, current, token));
        Assert.Equal(baseline + 2, notifier.Revision);
        Assert.False(await bus.RemoveRelatedVideoAsync(video.Id, await Read(), token));
        Assert.Equal(baseline + 2, notifier.Revision);
    }
}
