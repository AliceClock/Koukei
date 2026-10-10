using Koukei.Application;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.Data;
using Koukei.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.Application.Tests;

public sealed class CollectionCreationConcurrencyBusTests
{
    [Fact]
    public async Task Parent_version_and_creation_notification_have_one_commit_owner()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("collection-create-concurrency");
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, "koukei.db")).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var bus = scope.ServiceProvider.GetRequiredService<IMediaCollectionBus>();
        var lifecycle = scope.ServiceProvider.GetRequiredService<IMediaLifecycleBus>();
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var changes = services.GetRequiredService<MediaContentChangeNotifier>(); var baseline = changes.Revision;
        var series = await lifecycle.CreateCollectionAsync(MediaCollectionKind.TvSeries, "Series", cancellationToken: token);
        Assert.True(series.Revision > 0); Assert.Equal(baseline + 1, changes.Revision);
        await Assert.ThrowsAsync<MediaRelationConflictException>(() => bus.CreateAsync(MediaCollectionKind.TvSeason, "Missing", parentCollectionId: series.Id, cancellationToken: token));
        var first = await bus.CreateAsync(MediaCollectionKind.TvSeason, "First", parentCollectionId: series.Id, expectedParentRevision: series.Revision, indexNumber: 1, cancellationToken: token);
        Assert.True(first.Revision > 0); Assert.Equal(baseline + 2, changes.Revision);
        await Assert.ThrowsAsync<MediaRelationConflictException>(() => lifecycle.CreateCollectionAsync(MediaCollectionKind.TvSeason, "Stale", parentCollectionId: series.Id, expectedParentRevision: series.Revision, indexNumber: 2, cancellationToken: token));
        Assert.Equal(baseline + 2, changes.Revision); Assert.Single(await db.TvSeasons.ToArrayAsync(token));
        var current = (await bus.GetAsync(series.Id, token))!;
        await using (var transaction = await db.Database.BeginTransactionAsync(token))
        {
            await lifecycle.CreateCollectionAsync(MediaCollectionKind.TvSeason, "Uncommitted", parentCollectionId: series.Id, expectedParentRevision: current.Revision, indexNumber: 2, cancellationToken: token);
            Assert.Equal(baseline + 2, changes.Revision); await transaction.RollbackAsync(token);
        }
        Assert.Single(await db.TvSeasons.ToArrayAsync(token)); Assert.Equal(current.Revision, (await bus.GetAsync(series.Id, token))!.Revision);
        await lifecycle.CreateCollectionAsync(MediaCollectionKind.TvSeason, "Second", parentCollectionId: series.Id, expectedParentRevision: current.Revision, indexNumber: 2, cancellationToken: token);
        Assert.Equal(baseline + 3, changes.Revision);
    }
}
