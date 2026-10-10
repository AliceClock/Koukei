using System.Data.Common;
using Koukei.Data;
using Koukei.Data.Dtos;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Koukei.Core.Tests;

public sealed class OrganizationSuggestionBatchTests
{
    [Fact]
    public async Task Refresh_batches_evidence_and_deletes_without_partial_failure_or_touching_other_works()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var observer = new BatchObserver();
        await using var db = new KoukeiDbContext(new DbContextOptionsBuilder<KoukeiDbContext>()
            .UseSqlite(connection).EnableServiceProviderCaching(false).AddInterceptors(observer).Options);
        await db.Database.MigrateAsync();
        var works = Enumerable.Range(0, 451).Select(i => new Movie { Name = "Work " + i }).ToArray();
        db.AddRange(works);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var service = new MediaOrganizationService(db);
        var outside = await service.RefreshSuggestionsAsync(new()
        {
            Items = [Input(works[^1].Id, "outside")]
        });
        var batch = works.Take(450).Select(work => Input(work.Id, "old")).ToArray();
        observer.Reset();
        var task = await service.RefreshSuggestionsAsync(new() { Items = batch, CompleteTask = false });
        Assert.Equal(2, observer.EvidenceReads);
        Assert.Equal(2, observer.Deletes);
        var evidenceDates = await db.MediaOrganizationEvidences.AsNoTracking().ToDictionaryAsync(row => row.ItemId, row => row.DateObserved);
        var taskItemIds = batch.Select(row => row.ItemId).ToHashSet();
        var changed = works.Take(450).Select(work => Input(work.Id, "new")).ToArray();
        observer.Reset(failSecondDelete: true);
        await Assert.ThrowsAsync<InjectedFailure>(() => service.RefreshSuggestionsAsync(new()
        {
            TaskId = task.TaskId, Items = changed
        }));
        observer.Reset();
        Assert.Empty(db.ChangeTracker.Entries());
        Assert.Equal(451, await db.MediaOrganizationSuggestions.CountAsync());
        Assert.Equal(450, await db.MediaOrganizationEvidences.CountAsync(row => row.Fingerprint == "old"));
        Assert.All(await db.MediaOrganizationEvidences.AsNoTracking().ToListAsync(),
            row => Assert.Equal(evidenceDates[row.ItemId], row.DateObserved));
        Assert.Equal(MediaOrganizationSuggestionTaskStatus.Running,
            (await db.MediaOrganizationSuggestionTasks.AsNoTracking().SingleAsync(row => row.Id == task.TaskId)).Status);
        using (var cancellation = new CancellationTokenSource())
        {
            observer.Reset(cancelSecondDelete: cancellation);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.RefreshSuggestionsAsync(new()
            {
                TaskId = task.TaskId, Items = changed
            }, cancellation.Token));
            Assert.Equal(2, observer.Deletes);
        }
        observer.Reset();
        Assert.Empty(db.ChangeTracker.Entries());
        Assert.Equal(451, await db.MediaOrganizationSuggestions.CountAsync());
        Assert.Equal(450, await db.MediaOrganizationEvidences.CountAsync(row => row.Fingerprint == "old"));
        var invalid = changed.ToArray();
        invalid[^1] = new() { ItemId = works[449].Id, EvidenceFingerprint = "new", EvidencePayloadJson = "broken" };
        observer.Reset();
        await Assert.ThrowsAsync<ArgumentException>(() => service.RefreshSuggestionsAsync(new()
        {
            TaskId = task.TaskId, Items = invalid
        }));
        Assert.Equal(0, observer.Deletes);
        Assert.Equal(451, await db.MediaOrganizationSuggestions.CountAsync());

        changed[^1] = Input(works[449].Id, "new", "provider unavailable");
        observer.Reset();
        var result = await service.RefreshSuggestionsAsync(new() { TaskId = task.TaskId, Items = changed });
        Assert.Equal(2, observer.EvidenceReads);
        Assert.Equal(2, observer.Deletes);
        Assert.Equal(449, result.ProcessedCount);
        Assert.Equal(1, result.FailedCount);
        Assert.Equal(MediaOrganizationSuggestionTaskStatus.CompletedWithErrors, result.Status);
        Assert.Equal(450, await db.MediaOrganizationEvidences.CountAsync(row => row.Fingerprint == "new"));
        Assert.Equal(451, await db.MediaOrganizationSuggestions.CountAsync());
        var outsideId = works[^1].Id;
        Assert.Equal("outside", (await db.MediaOrganizationEvidences.SingleAsync(row => row.ItemId == outsideId)).Fingerprint);
        Assert.Equal(MediaOrganizationSuggestionTaskStatus.Completed,
            (await db.MediaOrganizationSuggestionTasks.SingleAsync(row => row.Id == outside.TaskId)).Status);
        var persistedTaskItems = await db.MediaOrganizationSuggestionTaskItems.AsNoTracking()
            .Where(row => row.MediaOrganizationSuggestionTaskId == task.TaskId).ToListAsync();
        Assert.Equal(450, persistedTaskItems.Count);
        Assert.True(taskItemIds.SetEquals(persistedTaskItems.Select(row => row.ItemId)));
    }

    private static MediaOrganizationSuggestionRefreshItem Input(Guid id, string fingerprint, string? error = null) => new()
    {
        ItemId = id, EvidenceFingerprint = fingerprint, ErrorMessage = error,
        Suggestions = [new() { TargetKind = MediaItemKind.Movie, Reason = fingerprint, Confidence = MediaOrganizationConfidence.High }]
    };
    private sealed class InjectedFailure : Exception;
    private sealed class BatchObserver : DbCommandInterceptor
    {
        public int EvidenceReads;
        public int Deletes;
        private bool failSecondDelete;
        private CancellationTokenSource? cancelSecondDelete;
        public void Reset(bool failSecondDelete = false, CancellationTokenSource? cancelSecondDelete = null)
        { EvidenceReads = 0; Deletes = 0; this.failSecondDelete = failSecondDelete; this.cancelSecondDelete = cancelSecondDelete; }
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("FROM \"MediaOrganizationEvidences\" AS", StringComparison.Ordinal)) EvidenceReads++;
            return ValueTask.FromResult(result);
        }
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.StartsWith("DELETE FROM \"MediaOrganizationSuggestions\"", StringComparison.Ordinal))
            {
                Deletes++;
                if (failSecondDelete && Deletes == 2) throw new InjectedFailure();
                if (Deletes == 2 && cancelSecondDelete is { } cancellation)
                {
                    cancellation.Cancel();
                    cancellation.Token.ThrowIfCancellationRequested();
                }
            }
            return ValueTask.FromResult(result);
        }
    }
}
