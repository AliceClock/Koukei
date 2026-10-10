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

public sealed class BackgroundStateBoundaryBusTests
{
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Queue_and_user_state_use_caller_transaction_without_touching_media_revision(bool borrow)
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("background-state-boundary");
        await using var provider = new ServiceCollection().AddKoukeiApplication(Path.Combine(temp.Path, "db.sqlite")).BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var movie = new Movie { Name = "Runtime" }; db.Add(movie); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var queue = scope.ServiceProvider.GetRequiredService<IMediaOrganizationSuggestionQueueBus>();
        var media = scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>();
        await using var outer = borrow ? await db.Database.BeginTransactionAsync(token) : null;
        var task = await queue.EnqueueAsync(MediaOrganizationSuggestionTrigger.Manual, [movie.Id], token);
        Assert.Equal(task.TaskId, (await queue.EnqueueAsync(MediaOrganizationSuggestionTrigger.Manual, [movie.Id], token)).TaskId);
        var work = await queue.ClaimNextAsync(token); Assert.NotNull(work); Assert.Equal(task.TaskId, work.TaskId);
        await queue.CompleteAsync(task.TaskId, MediaOrganizationSuggestionTaskStatus.Completed, cancellationToken: token);
        await media.SetFavoriteAsync(movie.Id, true, token); await media.SetUserRatingAsync(movie.Id, 4, token);
        await media.RecordPlayedAsync(movie.Id, cancellationToken: token);
        Assert.Same(outer, db.Database.CurrentTransaction); Assert.False(db.HasPendingChanges);
        Assert.Equal(movie.Revision, await db.MediaItems.Where(x => x.Id == movie.Id).Select(x => x.Revision).SingleAsync(token));
        var saved = await db.UserMediaStates.AsNoTracking().SingleAsync(token);
        Assert.True(saved.IsFavorite); Assert.Equal(4, saved.UserRating); Assert.Equal(1, saved.PlayCount);
        if (outer is not null)
        {
            await outer.RollbackAsync(token); db.ChangeTracker.Clear();
            Assert.Empty(await db.UserMediaStates.ToArrayAsync(token));
            Assert.Empty(await db.MediaOrganizationSuggestionTasks.ToArrayAsync(token));
        }
        var draft = new MediaLibrary { Name = "Unsaved" }; db.Add(draft);
        await Assert.ThrowsAsync<InvalidOperationException>(() => media.SetFavoriteAsync(movie.Id, false, token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => queue.EnqueueAsync(MediaOrganizationSuggestionTrigger.Manual, [movie.Id], token));
        Assert.Equal(EntityState.Added, db.Entry(draft).State);
        Assert.False(await db.MediaLibraries.AsNoTracking().AnyAsync(x => x.Id == draft.Id, token));
    }
}
