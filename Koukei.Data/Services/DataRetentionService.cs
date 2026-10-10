using Koukei.Data.Enums;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Data.Services;

internal sealed record DataRetentionResult(int ProviderCaches, int RefreshItems, int RefreshJobs,
    int SuggestionItems, int SuggestionTasks, int ScanIssues, int Scans, int ScanRuns);

/// <summary>Bounded maintenance of disposable records; never removes provenance or undo history.</summary>
internal sealed class DataRetentionService(KoukeiDbContext context)
{
    internal const int BatchSize = 256;
    internal static readonly TimeSpan CompletedTaskRetention = TimeSpan.FromDays(30);

    public async Task<DataRetentionResult> CollectAsync(DateTimeOffset now, CancellationToken token = default)
    {
        if (context.Database.CurrentTransaction is not null || context.HasPendingChanges)
            throw new InvalidOperationException("Retention requires an independent unit of work.");
        now = now.ToUniversalTime();
        var cutoff = now - CompletedTaskRetention;
        // SQLite acquires its write reservation before eligibility is evaluated. A concurrent retry,
        // confirmation or cache refresh therefore cannot race the selection and deletion.
        await using var transaction = await context.Database.BeginTransactionAsync(token);
        var caches = await context.MetadataProviderCaches
            .Where(row => row.ExpiresAt <= now && (row.FailureUntil == null || row.FailureUntil <= now))
            .OrderBy(row => row.ExpiresAt).ThenBy(row => row.Id).Take(BatchSize).ExecuteDeleteAsync(token);

        var refresh = context.MetadataRefreshJobs.Where(job => job.CompletedAt <= cutoff &&
            (job.Status == MetadataRefreshJobStatus.Completed || job.Status == MetadataRefreshJobStatus.CompletedWithErrors ||
             job.Status == MetadataRefreshJobStatus.Failed || job.Status == MetadataRefreshJobStatus.Canceled ||
             job.Status == MetadataRefreshJobStatus.Interrupted) &&
            !job.Items.Any(item => item.Status == MetadataRefreshItemStatus.Pending ||
                item.Status == MetadataRefreshItemStatus.Searching || item.Status == MetadataRefreshItemStatus.Applying ||
                item.Status == MetadataRefreshItemStatus.AwaitingConfirmation));
        var refreshIds = refresh.OrderBy(job => job.CompletedAt).ThenBy(job => job.Id).Take(BatchSize).Select(job => job.Id);
        var refreshItems = await context.MetadataRefreshJobItems.Where(item => refreshIds.Contains(item.MetadataRefreshJobId))
            .OrderBy(item => item.Id).Take(BatchSize).ExecuteDeleteAsync(token);
        var refreshJobs = await refresh.Where(job => !job.Items.Any()).OrderBy(job => job.CompletedAt).ThenBy(job => job.Id)
            .Take(BatchSize).ExecuteDeleteAsync(token);

        var suggestions = context.MediaOrganizationSuggestionTasks.Where(task => task.CompletedAt <= cutoff &&
            (task.Status == MediaOrganizationSuggestionTaskStatus.Completed || task.Status == MediaOrganizationSuggestionTaskStatus.CompletedWithErrors ||
             task.Status == MediaOrganizationSuggestionTaskStatus.Failed || task.Status == MediaOrganizationSuggestionTaskStatus.Canceled ||
             task.Status == MediaOrganizationSuggestionTaskStatus.Interrupted) &&
            !task.Items.Any(item => item.Status == MediaOrganizationSuggestionItemStatus.Pending || item.Status == MediaOrganizationSuggestionItemStatus.Running));
        var suggestionIds = suggestions.OrderBy(task => task.CompletedAt).ThenBy(task => task.Id).Take(BatchSize).Select(task => task.Id);
        var suggestionItems = await context.MediaOrganizationSuggestionTaskItems.Where(item => suggestionIds.Contains(item.MediaOrganizationSuggestionTaskId))
            .OrderBy(item => item.MediaOrganizationSuggestionTaskId).ThenBy(item => item.ItemId).Take(BatchSize).ExecuteDeleteAsync(token);
        var suggestionTasks = await suggestions.Where(task => !task.Items.Any()).OrderBy(task => task.CompletedAt).ThenBy(task => task.Id)
            .Take(BatchSize).ExecuteDeleteAsync(token);

        var runs = context.MediaLibraryScanRuns.Where(run => run.CompletedAt <= cutoff &&
            (run.Status == MediaLibraryScanStatus.Completed || run.Status == MediaLibraryScanStatus.CompletedWithErrors ||
             run.Status == MediaLibraryScanStatus.Failed || run.Status == MediaLibraryScanStatus.Canceled || run.Status == MediaLibraryScanStatus.Interrupted) &&
            !run.RootScans.Any(scan => scan.CompletedAt == null || scan.CompletedAt > cutoff ||
                !(scan.Status == MediaLibraryScanStatus.Completed || scan.Status == MediaLibraryScanStatus.CompletedWithErrors ||
                  scan.Status == MediaLibraryScanStatus.Failed || scan.Status == MediaLibraryScanStatus.Canceled || scan.Status == MediaLibraryScanStatus.Interrupted)));
        var runIds = runs.OrderBy(run => run.CompletedAt).ThenBy(run => run.Id).Take(BatchSize).Select(run => run.Id);
        var scans = context.MediaLibraryScans.Where(scan => runIds.Contains(scan.ScanRunId));
        var scanIds = scans.Select(scan => scan.Id);
        var issues = await context.MediaLibraryScanIssues.Where(issue => scanIds.Contains(issue.MediaLibraryScanId))
            .OrderBy(issue => issue.Id).Take(BatchSize).ExecuteDeleteAsync(token);
        var scanCount = await scans.Where(scan => !scan.Issues.Any()).OrderBy(scan => scan.Id).Take(BatchSize).ExecuteDeleteAsync(token);
        var runCount = await runs.Where(run => !run.RootScans.Any()).OrderBy(run => run.CompletedAt).ThenBy(run => run.Id)
            .Take(BatchSize).ExecuteDeleteAsync(token);
        await transaction.CommitAsync(token);
        return new(caches, refreshItems, refreshJobs, suggestionItems, suggestionTasks, issues, scanCount, runCount);
    }
}
