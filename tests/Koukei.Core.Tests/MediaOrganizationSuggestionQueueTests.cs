using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Entities.Audio.Music;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;
using VideoItem = Koukei.Data.Entities.Video.Video;

namespace Koukei.Core.Tests;

public sealed class MediaOrganizationSuggestionQueueTests
{
    [Fact]
    public async Task Queue_is_durable_deduplicated_claimable_and_terminal()
    {
        await using var database = await TestDatabase.CreateAsync();
        var track = new Music { Name = "Queued track" };
        database.Context.Add(track);
        await database.Context.SaveChangesAsync();
        database.Context.ChangeTracker.Clear();
        var queue = new MediaOrganizationSuggestionTaskQueue(database.Context);

        var first = await queue.EnqueueAsync(
            MediaOrganizationSuggestionTrigger.Manual,
            [track.Id]);
        var duplicate = await queue.EnqueueAsync(
            MediaOrganizationSuggestionTrigger.Manual,
            [track.Id]);

        Assert.Equal(first.TaskId, duplicate.TaskId);
        Assert.Equal(MediaOrganizationSuggestionTaskStatus.Pending, first.Status);
        Assert.Single(await database.Context.MediaOrganizationSuggestionTasks.ToListAsync());
        var work = Assert.IsType<Koukei.Data.Dtos.MediaOrganizationSuggestionQueueWorkItem>(
            await queue.ClaimNextAsync());
        Assert.Equal(first.TaskId, work.TaskId);
        Assert.Equal([track.Id], work.ItemIds);

        await queue.CompleteAsync(
            work.TaskId,
            MediaOrganizationSuggestionTaskStatus.Canceled,
            "Canceled by test");
        var task = await database.Context.MediaOrganizationSuggestionTasks
            .AsNoTracking()
            .Include(value => value.Items)
            .SingleAsync();
        Assert.Equal(MediaOrganizationSuggestionTaskStatus.Canceled, task.Status);
        Assert.Equal(MediaOrganizationSuggestionItemStatus.Canceled, Assert.Single(task.Items).Status);
        Assert.NotNull(task.CompletedAt);
    }

    [Fact]
    public async Task Interrupted_items_are_requeued_as_a_new_immutable_task()
    {
        await using var database = await TestDatabase.CreateAsync();
        var track = new Music { Name = "Interrupted track" };
        database.Context.Add(track);
        await database.Context.SaveChangesAsync();
        database.Context.ChangeTracker.Clear();
        var queue = new MediaOrganizationSuggestionTaskQueue(database.Context);
        var original = await queue.EnqueueAsync(
            MediaOrganizationSuggestionTrigger.Manual,
            [track.Id]);
        _ = await queue.ClaimNextAsync();
        await queue.CompleteAsync(
            original.TaskId,
            MediaOrganizationSuggestionTaskStatus.Interrupted,
            "Simulated process exit");

        Assert.Equal(1, await queue.RequeueInterruptedAsync());

        var tasks = await database.Context.MediaOrganizationSuggestionTasks.AsNoTracking()
            .OrderBy(value => value.DateCreated)
            .ToListAsync();
        Assert.Equal(2, tasks.Count);
        Assert.Equal(MediaOrganizationSuggestionTaskStatus.Interrupted, tasks[0].Status);
        Assert.Equal(MediaOrganizationSuggestionTaskStatus.Pending, tasks[1].Status);

        var retry = Assert.IsType<Koukei.Data.Dtos.MediaOrganizationSuggestionQueueWorkItem>(
            await queue.ClaimNextAsync());
        await queue.CompleteAsync(
            retry.TaskId,
            MediaOrganizationSuggestionTaskStatus.Completed);
        Assert.Equal(0, await queue.RequeueInterruptedAsync());
        Assert.Equal(2, await database.Context.MediaOrganizationSuggestionTasks.CountAsync());
    }
}
