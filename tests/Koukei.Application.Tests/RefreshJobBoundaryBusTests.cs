using Koukei.Metadata.Infrastructure;
using Koukei.Metadata.Local;
using Koukei.Metadata.Matching;
using Koukei.Metadata.Merging;
using Koukei.Metadata.Providers;
using Koukei.Application;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.Data;
using Koukei.Data.Dtos;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Koukei.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.Application.Tests;

public sealed class RefreshJobBoundaryBusTests
{
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Public_review_retries_and_borrows_transaction_without_media_revision_or_notification(bool borrow)
    {
        var token = TestContext.Current.CancellationToken; using var directory = new TempDirectory("job-review-boundary");
        using var http = new HttpClient();
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, "db.sqlite"))
            .AddSingleton<MetadataProviderRegistry>().AddSingleton<MetadataCandidateScorer>().AddSingleton<MetadataMergePlanner>()
            .AddSingleton<LocalImageDiscovery>().AddSingleton<IMetadataCredentialProvider, EmptyCredentials>()
            .AddSingleton<IMetadataImageStore>(new MetadataImageStore(http, Path.Combine(directory.Path, "Assets", "Images"))).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope(); await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>(); var movie = new Movie { Name = "Movie" };
        db.Add(movie); await db.SaveChangesAsync(token); var revision = movie.Revision;
        var store = scope.ServiceProvider.GetRequiredService<MetadataStore>();
        var job = await store.CreateRefreshJobAsync(new(null, Koukei.Data.Enums.MetadataRefreshTrigger.Manual, MetadataRefreshMode.FillMissing, [movie.Id]), token);
        await store.StartRefreshJobAsync(job.Id, token);
        await store.UpdateRefreshJobItemAsync(job.Id, new(movie.Id, MetadataRefreshItemStatus.AwaitingConfirmation), token);
        await store.CompleteRefreshJobAsync(job.Id, Koukei.Data.Enums.MetadataRefreshJobStatus.CompletedWithErrors, cancellationToken: token);
        var bus = scope.ServiceProvider.GetRequiredService<IMetadataScraperBus>();
        var result = new MetadataApplyResult { ItemId = movie.Id, ChangedFieldCount = 1, AppliedAt = DateTimeOffset.UtcNow };
        var changes = services.GetRequiredService<MediaContentChangeNotifier>(); var baseline = changes.Revision;
        await using var outer = borrow ? await db.Database.BeginTransactionAsync(token) : null;
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectReviewBus BEFORE UPDATE ON MetadataRefreshJobs BEGIN SELECT RAISE(ABORT, 'failure'); END", token);
        var error = await Assert.ThrowsAsync<DbUpdateException>(() => bus.CompleteJobItemReviewAsync(job.Id, movie.Id, result, token));
        Assert.Contains("failure", error.InnerException!.Message); Assert.False(db.HasPendingChanges);
        Assert.Equal(1, (await bus.GetJobAsync(job.Id, token))!.Summary.AwaitingConfirmationCount);
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectReviewBus", token);
        Assert.True(await bus.CompleteJobItemReviewAsync(job.Id, movie.Id, result, token));
        var detail = (await bus.GetJobAsync(job.Id, token))!; Assert.Equal(1, detail.Summary.CompletedCount); Assert.Equal(0, detail.Summary.AwaitingConfirmationCount);
        Assert.False(await bus.CompleteJobItemReviewAsync(job.Id, movie.Id, result, token));
        Assert.Equal(revision, await db.Movies.AsNoTracking().Select(x => x.Revision).SingleAsync(token));
        Assert.Equal(baseline, changes.Revision);
        if (outer is not null)
        {
            await outer.RollbackAsync(token);
            Assert.Equal(1, (await bus.GetJobAsync(job.Id, token))!.Summary.AwaitingConfirmationCount);
            Assert.Equal(baseline, changes.Revision);
        }
    }
    private sealed class EmptyCredentials : IMetadataCredentialProvider
    {
        public ValueTask<string?> GetCredentialAsync(string providerKey, CancellationToken cancellationToken = default) => ValueTask.FromResult<string?>(null);
    }

}
