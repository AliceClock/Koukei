using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Enums;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Data.Services;

internal sealed class MediaOrganizationSuggestionTaskQueue(KoukeiDbContext context)
{
    public Task<MediaOrganizationSuggestionTaskResult> EnqueueAsync(
        MediaOrganizationSuggestionTrigger trigger, IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        var frozen = itemIds.ToArray();
        return WriteAsync(() => EnqueueCoreAsync(trigger, frozen, cancellationToken), cancellationToken);
    }

    public Task<MediaOrganizationSuggestionQueueWorkItem?> ClaimNextAsync(CancellationToken cancellationToken = default) =>
        WriteAsync(() => ClaimNextCoreAsync(cancellationToken), cancellationToken);

    public Task CompleteAsync(Guid taskId, MediaOrganizationSuggestionTaskStatus status,
        string? errorMessage = null, CancellationToken cancellationToken = default) =>
        WriteAsync(async () => { await CompleteCoreAsync(taskId, status, errorMessage, cancellationToken); return true; }, cancellationToken);

    public Task<int> RequeueInterruptedAsync(CancellationToken cancellationToken = default) =>
        WriteAsync(() => RequeueInterruptedCoreAsync(cancellationToken), cancellationToken);

    public Task<int> InterruptActiveAsync(CancellationToken cancellationToken = default) =>
        WriteAsync(() => InterruptActiveCoreAsync(cancellationToken), cancellationToken);

    private async Task<int> InterruptActiveCoreAsync(CancellationToken token)
    {
        var ids = await context.MediaOrganizationSuggestionTasks.AsNoTracking()
            .Where(task => task.Status == MediaOrganizationSuggestionTaskStatus.Pending ||
                task.Status == MediaOrganizationSuggestionTaskStatus.Running)
            .Select(task => task.Id).ToArrayAsync(token);
        var now = DateTimeOffset.UtcNow;
        foreach (var batch in ids.Chunk(400))
        {
            await context.MediaOrganizationSuggestionTasks.Where(task => batch.Contains(task.Id))
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(task => task.Status, MediaOrganizationSuggestionTaskStatus.Interrupted)
                    .SetProperty(task => task.CompletedAt, now)
                    .SetProperty(task => task.ErrorMessage, "The application stopped before the suggestion task completed."), token);
            await context.MediaOrganizationSuggestionTaskItems
                .Where(item => batch.Contains(item.MediaOrganizationSuggestionTaskId) &&
                    (item.Status == MediaOrganizationSuggestionItemStatus.Pending ||
                     item.Status == MediaOrganizationSuggestionItemStatus.Running))
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(item => item.Status, MediaOrganizationSuggestionItemStatus.Failed)
                    .SetProperty(item => item.DateModified, now)
                    .SetProperty(item => item.ErrorMessage, "The suggestion task was interrupted."), token);
        }
        return ids.Length;
    }

    private async Task<T> WriteAsync<T>(Func<Task<T>> write, CancellationToken token)
    {
        if (context.HasPendingChanges) throw new InvalidOperationException("Save pending edits before changing suggestion tasks.");
        context.ChangeTracker.Clear();
        await using var owned = context.Database.CurrentTransaction is null ? await context.Database.BeginTransactionAsync(token) : null;
        var transaction = owned ?? context.Database.CurrentTransaction!;
        var savepoint = "suggestion_" + Guid.NewGuid().ToString("N");
        if (owned is null) await transaction.CreateSavepointAsync(savepoint, token);
        try
        {
            var result = await write();
            if (owned is not null) await transaction.CommitAsync(token);
            else await transaction.ReleaseSavepointAsync(savepoint, token);
            return result;
        }
        catch
        {
            if (owned is not null) await transaction.RollbackAsync(CancellationToken.None);
            else
            {
                await transaction.RollbackToSavepointAsync(savepoint, CancellationToken.None);
                await transaction.ReleaseSavepointAsync(savepoint, CancellationToken.None);
            }
            throw;
        }
        finally { context.ChangeTracker.Clear(); }
    }

    private async Task<MediaOrganizationSuggestionTaskResult> EnqueueCoreAsync(
        MediaOrganizationSuggestionTrigger trigger,
        IReadOnlyCollection<Guid> itemIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        var ids = itemIds.Where(value => value != Guid.Empty).Distinct().ToArray();
        if (ids.Length == 0 || ids.Length != itemIds.Count)
        {
            throw new ArgumentException(
                "Suggestion queue item IDs must be non-empty and distinct.",
                nameof(itemIds));
        }

        var found = await context.MediaItems.AsNoTracking()
            .Where(item => ids.Contains(item.Id))
            .Select(item => item.Id)
            .ToArrayAsync(cancellationToken);
        if (found.Length != ids.Length)
        {
            throw new InvalidOperationException("One or more suggestion queue items no longer exist.");
        }

        var active = await context.MediaOrganizationSuggestionTaskItems.AsNoTracking()
            .Where(item => ids.Contains(item.ItemId) &&
                (item.Task.Status == MediaOrganizationSuggestionTaskStatus.Pending ||
                 item.Task.Status == MediaOrganizationSuggestionTaskStatus.Running))
            .Select(item => new { item.ItemId, item.MediaOrganizationSuggestionTaskId })
            .ToArrayAsync(cancellationToken);
        var activeIds = active.Select(value => value.ItemId).ToHashSet();
        var queuedIds = ids.Where(id => !activeIds.Contains(id)).ToArray();
        if (queuedIds.Length == 0)
        {
            var activeTaskId = active
                .OrderBy(value => value.MediaOrganizationSuggestionTaskId)
                .First().MediaOrganizationSuggestionTaskId;
            var activeTask = await context.MediaOrganizationSuggestionTasks.AsNoTracking()
                .SingleAsync(task => task.Id == activeTaskId, cancellationToken);
            return ToResult(activeTask);
        }

        var task = new MediaOrganizationSuggestionTask
        {
            Trigger = trigger,
            Status = MediaOrganizationSuggestionTaskStatus.Pending,
            Items = queuedIds.Select(itemId => new MediaOrganizationSuggestionTaskItem
            {
                ItemId = itemId,
                Status = MediaOrganizationSuggestionItemStatus.Pending
            }).ToList()
        };
        context.MediaOrganizationSuggestionTasks.Add(task);
        await context.SaveChangesAsync(cancellationToken);
        return ToResult(task);
    }

    private async Task<MediaOrganizationSuggestionQueueWorkItem?> ClaimNextCoreAsync(
        CancellationToken cancellationToken = default)
    {
        var taskId = await context.MediaOrganizationSuggestionTasks.AsNoTracking()
            .Where(task => task.Status == MediaOrganizationSuggestionTaskStatus.Pending)
            .OrderBy(task => task.DateCreated)
            .ThenBy(task => task.Id)
            .Select(task => (Guid?)task.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (taskId is null)
        {
            return null;
        }

        var now = DateTimeOffset.UtcNow;
        var claimed = await context.MediaOrganizationSuggestionTasks
            .Where(task => task.Id == taskId &&
                task.Status == MediaOrganizationSuggestionTaskStatus.Pending)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(task => task.Status, MediaOrganizationSuggestionTaskStatus.Running)
                .SetProperty(task => task.StartedAt, now),
                cancellationToken);
        if (claimed == 0)
        {
            return null;
        }

        await context.MediaOrganizationSuggestionTaskItems
            .Where(item => item.MediaOrganizationSuggestionTaskId == taskId &&
                item.Status == MediaOrganizationSuggestionItemStatus.Pending)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.Status, MediaOrganizationSuggestionItemStatus.Running)
                .SetProperty(item => item.DateModified, now),
                cancellationToken);
        var work = await context.MediaOrganizationSuggestionTasks.AsNoTracking()
            .Where(task => task.Id == taskId)
            .Select(task => new MediaOrganizationSuggestionQueueWorkItem
            {
                TaskId = task.Id,
                Trigger = task.Trigger,
                ItemIds = task.Items.Select(item => item.ItemId).ToList()
            })
            .SingleAsync(cancellationToken);
        return work;
    }

    private async Task CompleteCoreAsync(
        Guid taskId,
        MediaOrganizationSuggestionTaskStatus status,
        string? errorMessage = null,
        CancellationToken cancellationToken = default)
    {
        if (taskId == Guid.Empty)
        {
            throw new ArgumentException("Suggestion task ID cannot be empty.", nameof(taskId));
        }
        if (status is MediaOrganizationSuggestionTaskStatus.Pending or
            MediaOrganizationSuggestionTaskStatus.Running)
        {
            throw new ArgumentOutOfRangeException(nameof(status), "A terminal status is required.");
        }

        var task = await context.MediaOrganizationSuggestionTasks
            .Include(value => value.Items)
            .SingleOrDefaultAsync(value => value.Id == taskId, cancellationToken)
            ?? throw new InvalidOperationException($"Suggestion task '{taskId}' was not found.");
        if (task.Status is not (MediaOrganizationSuggestionTaskStatus.Pending or
            MediaOrganizationSuggestionTaskStatus.Running))
        {
            return;
        }

        var itemStatus = status switch
        {
            MediaOrganizationSuggestionTaskStatus.Canceled => MediaOrganizationSuggestionItemStatus.Canceled,
            MediaOrganizationSuggestionTaskStatus.Completed => MediaOrganizationSuggestionItemStatus.Completed,
            _ => MediaOrganizationSuggestionItemStatus.Failed
        };
        var now = DateTimeOffset.UtcNow;
        foreach (var item in task.Items.Where(value => value.Status is
                     MediaOrganizationSuggestionItemStatus.Pending or
                     MediaOrganizationSuggestionItemStatus.Running))
        {
            item.Status = itemStatus;
            item.ErrorMessage = string.IsNullOrWhiteSpace(errorMessage) ? null : errorMessage.Trim();
            item.DateModified = now;
        }
        task.Status = status;
        task.CompletedAt = now;
        task.ErrorMessage = string.IsNullOrWhiteSpace(errorMessage) ? null : errorMessage.Trim();
        task.ProcessedCount = task.Items.Count(value =>
            value.Status == MediaOrganizationSuggestionItemStatus.Completed);
        task.FailedCount = task.Items.Count(value =>
            value.Status is MediaOrganizationSuggestionItemStatus.Failed or
                MediaOrganizationSuggestionItemStatus.Canceled);
        await context.SaveChangesAsync(cancellationToken);
    }

    private async Task<int> RequeueInterruptedCoreAsync(CancellationToken cancellationToken = default)
    {
        var ids = await context.MediaOrganizationSuggestionTaskItems.AsNoTracking()
            .Where(item => item.Task.Status == MediaOrganizationSuggestionTaskStatus.Interrupted &&
                !context.MediaOrganizationSuggestionTaskItems.Any(later =>
                    later.ItemId == item.ItemId &&
                    later.MediaOrganizationSuggestionTaskId != item.MediaOrganizationSuggestionTaskId &&
                    later.Task.DateCreated >= item.Task.DateCreated))
            .Select(item => item.ItemId)
            .Distinct()
            .ToArrayAsync(cancellationToken);
        if (ids.Length == 0)
        {
            return 0;
        }

        await EnqueueCoreAsync(
            MediaOrganizationSuggestionTrigger.EvidenceChanged,
            ids,
            cancellationToken);
        return ids.Length;
    }

    private static MediaOrganizationSuggestionTaskResult ToResult(
        MediaOrganizationSuggestionTask task) => new()
    {
        TaskId = task.Id,
        Status = task.Status,
        ProcessedCount = task.ProcessedCount,
        FailedCount = task.FailedCount
    };
}
