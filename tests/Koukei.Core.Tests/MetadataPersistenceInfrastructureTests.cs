using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class MetadataPersistenceInfrastructureTests
{
    [Fact]
    public async Task Provider_cache_honors_expiration_supports_stale_reads_and_upserts_by_request_identity()
    {
        await using var database = await TestDatabase.CreateAsync();
        var store = new MetadataStore(database.Context);
        var expiredAt = DateTimeOffset.UtcNow.AddMinutes(-1);
        await store.PutProviderCacheAsync(new MetadataProviderCacheValue(
            "TMDB", "movie:123", "zh-CN", "{\"title\":\"old\"}", expiredAt, "old-etag"));

        Assert.Null(await store.GetProviderCacheAsync("tmdb", "movie:123", "zh-CN"));
        var stale = await store.GetProviderCacheAsync("TMDB", "movie:123", "zh-CN", allowExpired: true);
        Assert.NotNull(stale);
        Assert.True(stale.IsExpired);

        var future = DateTimeOffset.UtcNow.AddHours(1);
        await store.PutProviderCacheAsync(new MetadataProviderCacheValue(
            "tmdb", "movie:123", "zh-CN", "{\"title\":\"new\"}", future, "new-etag"));
        database.Context.ChangeTracker.Clear();

        var current = await store.GetProviderCacheAsync("tmdb", "movie:123", "zh-CN");
        Assert.NotNull(current);
        Assert.Equal("{\"title\":\"new\"}", current.PayloadJson);
        Assert.Equal("new-etag", current.ETag);
        Assert.False(current.IsExpired);
        Assert.Equal(1, await database.Context.MetadataProviderCaches.CountAsync());
    }

    [Fact]
    public async Task Refresh_job_lifecycle_persists_progress_cancel_and_restart_interruption()
    {
        await using var database = await TestDatabase.CreateAsync();
        var first = new Movie { Name = "First" };
        var second = new Movie { Name = "Second" };
        database.Context.Movies.AddRange(first, second);
        await database.Context.SaveChangesAsync();
        var store = new MetadataStore(database.Context);

        var job = await store.CreateRefreshJobAsync(new MetadataRefreshJobCreate(
            null,
            MetadataRefreshTrigger.Manual,
            MetadataRefreshMode.UpdateIdentified,
            [first.Id, second.Id, first.Id],
            "zh-CN",
            "CN"));
        Assert.Equal(2, job.TotalItems);
        await store.StartRefreshJobAsync(job.Id);
        await store.UpdateRefreshJobItemAsync(job.Id, new MetadataRefreshJobItemUpdate(
            first.Id,
            MetadataRefreshItemStatus.Completed,
            "tmdb",
            "123",
            1,
            "{\"changed\":[\"Name\"]}"));
        await store.UpdateRefreshJobItemAsync(job.Id, new MetadataRefreshJobItemUpdate(
            second.Id,
            MetadataRefreshItemStatus.AwaitingConfirmation,
            "tmdb",
            null,
            0.72));

        database.Context.ChangeTracker.Clear();
        var progress = await store.GetRefreshJobAsync(job.Id);
        Assert.NotNull(progress);
        Assert.Equal(MetadataRefreshJobStatus.Running, progress.Status);
        Assert.Equal(1, progress.CompletedItems);
        Assert.Equal(1, progress.AmbiguousItems);

        var canceled = await store.CancelRefreshJobAsync(job.Id);
        Assert.Equal(MetadataRefreshJobStatus.Canceled, canceled.Status);
        Assert.NotNull(canceled.CancellationRequestedAt);
        MetadataRefreshItemStatus[] expectedStatuses =
        [
            MetadataRefreshItemStatus.Completed,
            MetadataRefreshItemStatus.Canceled
        ];
        Assert.All(canceled.Items, item => Assert.Contains(item.Status, expectedStatuses));

        var interruptedJob = await store.CreateRefreshJobAsync(new MetadataRefreshJobCreate(
            null,
            MetadataRefreshTrigger.Startup,
            MetadataRefreshMode.FillMissing,
            [first.Id]));
        await store.StartRefreshJobAsync(interruptedJob.Id);
        Assert.Equal(1, await store.InterruptActiveRefreshJobsAsync());
        database.Context.ChangeTracker.Clear();

        var interrupted = await store.GetRefreshJobAsync(interruptedJob.Id);
        Assert.NotNull(interrupted);
        Assert.Equal(MetadataRefreshJobStatus.Interrupted, interrupted.Status);
        Assert.Equal(MetadataRefreshItemStatus.Canceled, Assert.Single(interrupted.Items).Status);

        var history = await store.GetRefreshJobsAsync(take: 1);
        Assert.Equal(2, history.TotalCount);
        Assert.Single(history.Items);
        Assert.Equal(0, history.Skip);
        Assert.Equal(1, history.Take);
    }
}
