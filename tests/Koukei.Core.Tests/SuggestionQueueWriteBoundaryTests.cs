using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Audio.Music;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class SuggestionQueueWriteBoundaryTests
{
    [Theory]
    [InlineData("enqueue", false)] [InlineData("enqueue", true)]
    [InlineData("claim", false)] [InlineData("claim", true)]
    [InlineData("complete", false)] [InlineData("complete", true)]
    [InlineData("requeue", false)] [InlineData("requeue", true)]
    [InlineData("interrupt", false)] [InlineData("interrupt", true)]
    public async Task Partial_write_failure_rolls_back_and_same_request_retries(string operation, bool borrow)
    {
        var token = TestContext.Current.CancellationToken;
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var item = new Music { Name = "Queued" }; db.Add(item); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var queue = new MediaOrganizationSuggestionTaskQueue(db);
        Guid taskId = Guid.Empty;
        if (operation != "enqueue")
        {
            taskId = (await queue.EnqueueAsync(MediaOrganizationSuggestionTrigger.Manual, [item.Id], token)).TaskId;
            if (operation == "requeue") await queue.CompleteAsync(taskId, MediaOrganizationSuggestionTaskStatus.Interrupted, cancellationToken: token);
        }
        var initialTasks = await db.MediaOrganizationSuggestionTasks.AsNoTracking().OrderBy(x => x.Id)
            .Select(x => new { x.Id, x.Status, x.StartedAt, x.CompletedAt, x.ProcessedCount, x.FailedCount }).ToArrayAsync(token);
        var initialItems = await db.MediaOrganizationSuggestionTaskItems.AsNoTracking().OrderBy(x => x.MediaOrganizationSuggestionTaskId).ThenBy(x => x.ItemId)
            .Select(x => new { x.MediaOrganizationSuggestionTaskId, x.ItemId, x.Status, x.DateModified, x.ErrorMessage }).ToArrayAsync(token);
        await using var outer = borrow ? await db.Database.BeginTransactionAsync(token) : null;
        var sentinel = new MediaLibrary { Name = "Prior work" }; db.Add(sentinel); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var action = operation is "enqueue" or "requeue" ? "INSERT" : "UPDATE";
        await db.Database.ExecuteSqlRawAsync($"CREATE TRIGGER RejectQueueWrite BEFORE {action} ON MediaOrganizationSuggestionTaskItems BEGIN SELECT RAISE(ABORT, 'queue failure'); END", token);
        async Task Save()
        {
            switch (operation)
            {
                case "enqueue": await queue.EnqueueAsync(MediaOrganizationSuggestionTrigger.Manual, [item.Id], token); break;
                case "claim": await queue.ClaimNextAsync(token); break;
                case "interrupt": await queue.InterruptActiveAsync(token); break;
                case "complete": await queue.CompleteAsync(taskId, MediaOrganizationSuggestionTaskStatus.Completed, cancellationToken: token); break;
                default: await queue.RequeueInterruptedAsync(token); break;
            }
        }
        var failure = await Assert.ThrowsAnyAsync<Exception>(Save);
        Assert.Contains("queue failure", failure.ToString());
        Assert.False(db.HasPendingChanges); Assert.Same(outer, db.Database.CurrentTransaction);
        Assert.Equal(initialTasks, await db.MediaOrganizationSuggestionTasks.AsNoTracking().OrderBy(x => x.Id)
            .Select(x => new { x.Id, x.Status, x.StartedAt, x.CompletedAt, x.ProcessedCount, x.FailedCount }).ToArrayAsync(token));
        Assert.Equal(initialItems, await db.MediaOrganizationSuggestionTaskItems.AsNoTracking().OrderBy(x => x.MediaOrganizationSuggestionTaskId).ThenBy(x => x.ItemId)
            .Select(x => new { x.MediaOrganizationSuggestionTaskId, x.ItemId, x.Status, x.DateModified, x.ErrorMessage }).ToArrayAsync(token));
        Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectQueueWrite", token);
        await Save();
        Assert.False(db.HasPendingChanges);
        Assert.Equal(item.Revision, await db.MediaItems.Where(x => x.Id == item.Id).Select(x => x.Revision).SingleAsync(token));
        if (operation == "claim") Assert.Equal(MediaOrganizationSuggestionTaskStatus.Running, await db.MediaOrganizationSuggestionTasks.Where(x => x.Id == taskId).Select(x => x.Status).SingleAsync(token));
        else if (operation == "interrupt")
        {
            Assert.Equal(MediaOrganizationSuggestionTaskStatus.Interrupted, await db.MediaOrganizationSuggestionTasks.Where(x => x.Id == taskId).Select(x => x.Status).SingleAsync(token));
            Assert.Equal(MediaOrganizationSuggestionItemStatus.Failed, await db.MediaOrganizationSuggestionTaskItems.Where(x => x.MediaOrganizationSuggestionTaskId == taskId).Select(x => x.Status).SingleAsync(token));
            Assert.Equal(0, await queue.InterruptActiveAsync(token));
        }
        else if (operation == "complete") Assert.Equal(MediaOrganizationSuggestionTaskStatus.Completed, await db.MediaOrganizationSuggestionTasks.Where(x => x.Id == taskId).Select(x => x.Status).SingleAsync(token));
        else Assert.Equal(initialTasks.Length + 1, await db.MediaOrganizationSuggestionTasks.CountAsync(token));
        if (outer is not null)
        {
            await outer.RollbackAsync(token); db.ChangeTracker.Clear();
            Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id, token));
            Assert.Equal(initialTasks, await db.MediaOrganizationSuggestionTasks.AsNoTracking().OrderBy(x => x.Id)
                .Select(x => new { x.Id, x.Status, x.StartedAt, x.CompletedAt, x.ProcessedCount, x.FailedCount }).ToArrayAsync(token));
            Assert.Equal(initialItems, await db.MediaOrganizationSuggestionTaskItems.AsNoTracking().OrderBy(x => x.MediaOrganizationSuggestionTaskId).ThenBy(x => x.ItemId)
                .Select(x => new { x.MediaOrganizationSuggestionTaskId, x.ItemId, x.Status, x.DateModified, x.ErrorMessage }).ToArrayAsync(token));
        }
    }

    [Fact]
    public async Task Startup_interruption_batches_active_tasks_and_preserves_terminal_work()
    {
        var token = TestContext.Current.CancellationToken;
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var pending = new Music { Name = "Pending" };
        var completed = new Music { Name = "Completed" };
        db.AddRange(pending, completed); await db.SaveChangesAsync(token);
        var before = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var tasks = Enumerable.Range(0, 401).Select(index => new MediaOrganizationSuggestionTask
        {
            Status = index % 2 == 0 ? MediaOrganizationSuggestionTaskStatus.Pending : MediaOrganizationSuggestionTaskStatus.Running,
            ProcessedCount = 1,
            Items = [
                new() { ItemId = pending.Id, Status = MediaOrganizationSuggestionItemStatus.Pending },
                new() { ItemId = completed.Id, Status = MediaOrganizationSuggestionItemStatus.Completed,
                    DateModified = before, ErrorMessage = "Preserved" }
            ]
        }).ToArray();
        var terminal = new MediaOrganizationSuggestionTask
        {
            Status = MediaOrganizationSuggestionTaskStatus.Completed, CompletedAt = before,
            Items = [new() { ItemId = pending.Id, Status = MediaOrganizationSuggestionItemStatus.Pending,
                DateModified = before, ErrorMessage = "Untouched" }]
        };
        db.AddRange(tasks); db.Add(terminal); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var queue = new MediaOrganizationSuggestionTaskQueue(db);
        Assert.Equal(401, await queue.InterruptActiveAsync(token));
        Assert.Equal(401, await db.MediaOrganizationSuggestionTasks.CountAsync(x => x.Status == MediaOrganizationSuggestionTaskStatus.Interrupted, token));
        Assert.Equal(401, await db.MediaOrganizationSuggestionTaskItems.CountAsync(x => x.Status == MediaOrganizationSuggestionItemStatus.Failed, token));
        Assert.Equal(401, await db.MediaOrganizationSuggestionTaskItems.CountAsync(x => x.Status == MediaOrganizationSuggestionItemStatus.Completed && x.DateModified == before && x.ErrorMessage == "Preserved", token));
        var untouched = await db.MediaOrganizationSuggestionTasks.AsNoTracking().Include(x => x.Items).SingleAsync(x => x.Id == terminal.Id, token);
        Assert.Equal(MediaOrganizationSuggestionTaskStatus.Completed, untouched.Status);
        Assert.Equal(before, untouched.CompletedAt);
        Assert.Equal(MediaOrganizationSuggestionItemStatus.Pending, Assert.Single(untouched.Items).Status);
        Assert.Equal("Untouched", Assert.Single(untouched.Items).ErrorMessage);
        var snapshot = await db.MediaOrganizationSuggestionTasks.AsNoTracking().OrderBy(x => x.Id).Select(x => new { x.Id, x.CompletedAt, x.ErrorMessage }).ToArrayAsync(token);
        Assert.Equal(0, await queue.InterruptActiveAsync(token));
        Assert.Equal(snapshot, await db.MediaOrganizationSuggestionTasks.AsNoTracking().OrderBy(x => x.Id).Select(x => new { x.Id, x.CompletedAt, x.ErrorMessage }).ToArrayAsync(token));
        Assert.Equal(pending.Revision, await db.MediaItems.Where(x => x.Id == pending.Id).Select(x => x.Revision).SingleAsync(token));
    }

    [Fact]
    public async Task Every_entry_rejects_and_retains_unrelated_draft()
    {
        var token = TestContext.Current.CancellationToken;
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var item = new Music { Name = "Queued" }; db.Add(item); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var queue = new MediaOrganizationSuggestionTaskQueue(db);
        var task = await queue.EnqueueAsync(MediaOrganizationSuggestionTrigger.Manual, [item.Id], token);
        var draft = new MediaLibrary { Name = "Unsaved" }; db.Add(draft);
        foreach (var operation in new[] { "enqueue", "claim", "complete", "requeue", "interrupt" })
        {
            async Task Save()
            {
                switch (operation)
                {
                    case "enqueue": await queue.EnqueueAsync(MediaOrganizationSuggestionTrigger.Manual, [item.Id], token); break;
                    case "claim": await queue.ClaimNextAsync(token); break;
                    case "interrupt": await queue.InterruptActiveAsync(token); break;
                    case "complete": await queue.CompleteAsync(task.TaskId, MediaOrganizationSuggestionTaskStatus.Completed, cancellationToken: token); break;
                    default: await queue.RequeueInterruptedAsync(token); break;
                }
            }
            await Assert.ThrowsAsync<InvalidOperationException>(Save);
            Assert.Equal(EntityState.Added, db.Entry(draft).State);
            Assert.False(await db.MediaLibraries.AsNoTracking().AnyAsync(x => x.Id == draft.Id, token));
            Assert.Equal(MediaOrganizationSuggestionTaskStatus.Pending, await db.MediaOrganizationSuggestionTasks.Where(x => x.Id == task.TaskId).Select(x => x.Status).SingleAsync(token));
        }
    }
}
