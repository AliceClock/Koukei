using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class DataRetentionTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 27, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Expired_records_are_removed_but_active_pending_confirmation_provenance_and_undo_are_preserved()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("retention.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var movie = new Movie { Name = "Movie" };
        var expired = Cache("expired", Now.AddDays(-1));
        var negative = Cache("negative", Now.AddDays(-1)); negative.FailureUntil = Now.AddDays(1);
        var fresh = Cache("fresh", Now.AddDays(1));
        var old = new MetadataRefreshJob { Status = MetadataRefreshJobStatus.Completed, CompletedAt = Now.AddDays(-31) };
        old.Items.Add(new() { Item = movie, Status = MetadataRefreshItemStatus.Completed });
        var running = new MetadataRefreshJob { Status = MetadataRefreshJobStatus.Running, CompletedAt = Now.AddDays(-99) };
        var waiting = new MetadataRefreshJob { Status = MetadataRefreshJobStatus.CompletedWithErrors, CompletedAt = Now.AddDays(-99) };
        waiting.Items.Add(new() { Item = movie, Status = MetadataRefreshItemStatus.AwaitingConfirmation });
        var recent = new MetadataRefreshJob { Status = MetadataRefreshJobStatus.Completed, CompletedAt = Now.AddDays(-29) };
        var undated = new MetadataRefreshJob { Status = MetadataRefreshJobStatus.Completed };
        var unknown = new MetadataRefreshJob { Status = (MetadataRefreshJobStatus)99, CompletedAt = Now.AddDays(-99) };
        var suggestion = new MediaOrganizationSuggestionTask { Status = MediaOrganizationSuggestionTaskStatus.Failed, CompletedAt = Now.AddDays(-31) };
        suggestion.Items.Add(new() { Item = movie, Status = MediaOrganizationSuggestionItemStatus.Failed });
        var activeSuggestion = new MediaOrganizationSuggestionTask { Status = MediaOrganizationSuggestionTaskStatus.Completed, CompletedAt = Now.AddDays(-99) };
        activeSuggestion.Items.Add(new() { Item = movie, Status = MediaOrganizationSuggestionItemStatus.Running });
        var library = new MediaLibrary { Name = "Library" };
        var root = new MediaLibraryRoot { MediaLibrary = library, Path = temp.GetPath("media") };
        var run = Scan(library, root, MediaLibraryScanStatus.Completed);
        var activeRun = Scan(library, root, MediaLibraryScanStatus.Running);
        var source = new MediaMetadataFieldSource { Item = movie, Field = MetadataField.People, SourceKind = MetadataSourceKind.User };
        var history = new MediaOrganizationOperation { Kind = MediaOrganizationOperationKind.Organize, Status = MediaOrganizationOperationStatus.Completed, DateCreated = Now.AddYears(-1) };
        db.AddRange(movie, expired, negative, fresh, old, running, waiting, recent, undated, unknown, suggestion, activeSuggestion, run, activeRun, source, history);
        await db.SaveChangesAsync(); var revision = movie.Revision; db.ChangeTracker.Clear();
        var result = await new DataRetentionService(db).CollectAsync(Now);
        Assert.Equal(new DataRetentionResult(1, 1, 1, 1, 1, 1, 1, 1), result);
        Assert.Equal(2, await db.MetadataProviderCaches.CountAsync());
        Assert.Equal(5, await db.MetadataRefreshJobs.CountAsync());
        Assert.Equal(MetadataRefreshItemStatus.AwaitingConfirmation, (await db.MetadataRefreshJobItems.SingleAsync()).Status);
        Assert.Equal(activeSuggestion.Id, (await db.MediaOrganizationSuggestionTasks.SingleAsync()).Id);
        Assert.Equal(activeRun.Id, (await db.MediaLibraryScanRuns.SingleAsync()).Id);
        Assert.Single(await db.MediaLibraryScans.ToListAsync()); Assert.Single(await db.MediaLibraryScanIssues.ToListAsync());
        Assert.Single(await db.MediaMetadataFieldSources.ToListAsync()); Assert.Single(await db.MediaOrganizationOperations.ToListAsync());
        Assert.Equal(revision, (await db.MediaItems.SingleAsync()).Revision);
    }

    [Fact]
    public async Task Large_histories_are_drained_in_bounded_child_batches_before_parents()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("bounded.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var refresh = new MetadataRefreshJob { Status = MetadataRefreshJobStatus.Completed, CompletedAt = Now.AddDays(-31) };
        var suggestions = new MediaOrganizationSuggestionTask { Status = MediaOrganizationSuggestionTaskStatus.Completed, CompletedAt = Now.AddDays(-31) };
        var library = new MediaLibrary { Name = "Library" };
        var root = new MediaLibraryRoot { MediaLibrary = library, Path = temp.GetPath("media") };
        var run = Scan(library, root, MediaLibraryScanStatus.Completed);
        var scan = run.RootScans.Single(); scan.Issues.Clear();
        for (var index = 0; index <= DataRetentionService.BatchSize; index++)
        {
            var item = new Movie { Name = "Same name" };
            refresh.Items.Add(new() { Item = item, Status = MetadataRefreshItemStatus.Completed });
            suggestions.Items.Add(new() { Item = item, Status = MediaOrganizationSuggestionItemStatus.Completed });
            scan.Issues.Add(new() { Message = "Old issue" });
            db.Add(Cache(index.ToString(), Now.AddDays(-1)));
        }
        db.AddRange(refresh, suggestions, run); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var service = new DataRetentionService(db);
        var first = await service.CollectAsync(Now);
        Assert.Equal(new DataRetentionResult(256, 256, 0, 256, 0, 256, 0, 0), first);
        var second = await service.CollectAsync(Now);
        Assert.Equal(new DataRetentionResult(1, 1, 1, 1, 1, 1, 1, 1), second);
        Assert.Equal(257, await db.MediaItems.CountAsync());
        Assert.Equal(new DataRetentionResult(0, 0, 0, 0, 0, 0, 0, 0), await service.CollectAsync(Now));
    }

    [Fact]
    public async Task Cancellation_and_database_failure_do_not_partially_commit_cleanup()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("rollback.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        db.Add(Cache("old", Now.AddDays(-1)));
        db.Add(new MetadataRefreshJob { Status = MetadataRefreshJobStatus.Completed, CompletedAt = Now.AddDays(-31) });
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var service = new DataRetentionService(db);
        using var canceled = new CancellationTokenSource(); canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.CollectAsync(Now, canceled.Token));
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER retention_failure BEFORE DELETE ON MetadataRefreshJobs BEGIN SELECT RAISE(ABORT, 'injected'); END;");
        await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() => service.CollectAsync(Now));
        Assert.Single(await db.MetadataProviderCaches.ToListAsync()); Assert.Single(await db.MetadataRefreshJobs.ToListAsync());
    }

    private static MetadataProviderCache Cache(string key, DateTimeOffset expires) => new()
    { ProviderKey = "test", RequestKey = key, Culture = "en", PayloadJson = "{}", ExpiresAt = expires };

    private static MediaLibraryScanRun Scan(MediaLibrary library, MediaLibraryRoot root, MediaLibraryScanStatus childStatus)
    {
        var run = new MediaLibraryScanRun { MediaLibrary = library, Status = MediaLibraryScanStatus.Completed, CompletedAt = Now.AddDays(-31) };
        var scan = new MediaLibraryScan { LibraryRoot = root, Status = childStatus, CompletedAt = Now.AddDays(-31) };
        scan.Issues.Add(new() { Message = "Old issue" }); run.RootScans.Add(scan);
        return run;
    }
}
