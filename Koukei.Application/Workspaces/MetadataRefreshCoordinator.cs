using Koukei.Application.Models;
using Koukei.Application.Services;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using BusOrganizationSuggestionTrigger = Koukei.Application.Models.MediaOrganizationSuggestionTrigger;

namespace Koukei.Application.Workspaces;

/// <summary>
/// Runs metadata refreshes outside the UI thread while persisting every state
/// transition. A fresh service scope is used for every item, keeping EF contexts
/// short lived and preventing them from being shared by background operations.
/// </summary>
public sealed class MetadataRefreshCoordinator : IMetadataRefreshCoordinator, IDisposable
{
    public event EventHandler<Guid>? JobChanged;
    private void NotifyJob(Guid id)
    {
        if (JobChanged is not { } changed) return;
        foreach (EventHandler<Guid> handler in changed.GetInvocationList())
            try { handler(this, id); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
    }

    private const double DefaultHighConfidenceThreshold = 0.93;
    private const double DefaultMinimumScoreGap = 0.10;
    private const int MaximumPersistedErrorLength = 4096;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IMediaOrganizationSuggestionCoordinator? _organizationCoordinator;
    private readonly ConcurrentDictionary<Guid, ActiveRefreshJob> _activeJobs = [];
    private readonly CancellationTokenSource _shutdown = new();
    private readonly object _initializationSync = new();
    private Task? _initializationTask;
    private bool _disposed;

    public MetadataRefreshCoordinator(
        IServiceScopeFactory scopeFactory,
        IMediaOrganizationSuggestionCoordinator? organizationCoordinator = null)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _organizationCoordinator = organizationCoordinator;
    }

    public Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _shutdown.Token.ThrowIfCancellationRequested();

        Task initialization;
        lock (_initializationSync)
        {
            _initializationTask ??= InterruptJobsFromPreviousProcessAsync();
            initialization = _initializationTask;
        }

        return initialization.WaitAsync(cancellationToken);
    }

    public async Task<Guid> StartAsync(
        MetadataRefreshRequest request,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _shutdown.Token.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(request);
        await InitializeAsync(cancellationToken).ConfigureAwait(false);

        var itemIds = await ResolveItemIdsAsync(request, cancellationToken).ConfigureAwait(false);
        if (itemIds.Count == 0)
        {
            throw new InvalidOperationException("No media items were selected for metadata refresh.");
        }

        var effectiveLibraryId = await ResolveEffectiveLibraryIdAsync(
            request.LibraryId,
            itemIds,
            cancellationToken).ConfigureAwait(false);
        var (language, region) = await ResolveJobCultureAsync(
                request,
                effectiveLibraryId,
                cancellationToken)
            .ConfigureAwait(false);

        Guid jobId;
        using (var scope = _scopeFactory.CreateScope())
        {
            var workflow = scope.ServiceProvider.GetRequiredService<IMetadataRefreshWorkflowBus>();
            jobId = await workflow.CreateJobAsync(
                new MetadataRefreshExecutionCreate
                {
                    LibraryId = effectiveLibraryId,
                    Trigger = request.Trigger,
                    Mode = request.Mode,
                    ItemIds = itemIds,
                    Language = language,
                    Region = region
                },
                cancellationToken).ConfigureAwait(false);
        }

        var state = new ActiveRefreshJob(
            CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token));
        if (!_activeJobs.TryAdd(jobId, state))
        {
            state.Dispose();
            throw new InvalidOperationException($"Metadata refresh job '{jobId}' is already active.");
        }

        state.Completion = Task.Run(
            () => RunAndReleaseAsync(
                jobId,
                request,
                itemIds,
                effectiveLibraryId,
                language,
                region,
                state),
            CancellationToken.None);
        return jobId;
    }

    public async Task<bool> CancelAsync(Guid jobId, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _shutdown.Token.ThrowIfCancellationRequested();
        if (jobId == Guid.Empty)
        {
            return false;
        }

        if (_activeJobs.TryGetValue(jobId, out var state))
        {
            if (!state.TryCancel())
            {
                return false;
            }

            await state.Completion.WaitAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }

        // This covers a durable pending/running job that was created by this
        // process but whose in-memory owner is no longer available.
        using var scope = _scopeFactory.CreateScope();
        var workflow = scope.ServiceProvider.GetRequiredService<IMetadataRefreshWorkflowBus>();
        var job = await workflow.GetJobAsync(jobId, cancellationToken).ConfigureAwait(false);
        if (job is null || job.Status is not (MetadataJobStatus.Pending or MetadataJobStatus.Running))
        {
            return false;
        }

        await workflow.CancelJobAsync(jobId, cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// Test and diagnostics hook that waits for an in-process job. Persisted job
    /// state remains the source of truth for user-facing progress.
    /// </summary>
    public Task WaitForCompletionAsync(Guid jobId, CancellationToken cancellationToken = default)
    {
        if (!_activeJobs.TryGetValue(jobId, out var state))
        {
            return Task.CompletedTask;
        }

        return state.Completion.WaitAsync(cancellationToken);
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        _shutdown.Cancel();
        var active = _activeJobs.Values.ToArray();
        foreach (var state in active) state.TryCancel();
        await Task.WhenAll(active.Select(state => state.Completion)).WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _shutdown.Cancel();
        foreach (var state in _activeJobs.Values)
        {
            state.TryCancel();
        }

        _shutdown.Dispose();
    }

    private async Task InterruptJobsFromPreviousProcessAsync()
    {
        using var scope = _scopeFactory.CreateScope();
        var workflow = scope.ServiceProvider.GetRequiredService<IMetadataRefreshWorkflowBus>();
        await workflow.InterruptActiveJobsAsync(_shutdown.Token).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<Guid>> ResolveItemIdsAsync(
        MetadataRefreshRequest request,
        CancellationToken cancellationToken)
    {
        if (request.LibraryId is not null || request.CollectionId is not null)
        {
            using var scope = _scopeFactory.CreateScope();
            var workflow = scope.ServiceProvider.GetRequiredService<IMetadataRefreshWorkflowBus>();
            var resolved = await workflow.ResolveItemIdsAsync(
                request.LibraryId,
                request.CollectionId,
                request.IncludeChildren,
                cancellationToken).ConfigureAwait(false);

            if (request.ItemIds.Count == 0)
            {
                return resolved;
            }

            var requested = request.ItemIds.ToHashSet();
            return resolved.Where(requested.Contains).ToArray();
        }

        return request.ItemIds
            .Where(static id => id != Guid.Empty)
            .Distinct()
            .ToArray();
    }

    private async Task<Guid?> ResolveEffectiveLibraryIdAsync(
        Guid? requestedLibraryId,
        IReadOnlyList<Guid> itemIds,
        CancellationToken cancellationToken)
    {
        if (requestedLibraryId is not null)
        {
            return requestedLibraryId;
        }

        Guid? commonLibraryId = null;
        var foundManagedItem = false;
        using var scope = _scopeFactory.CreateScope();
        var workflow = scope.ServiceProvider.GetRequiredService<IMetadataRefreshWorkflowBus>();
        foreach (var batch in itemIds.Chunk(400))
        {
            var contexts = (await workflow.GetItemContextsAsync(batch, cancellationToken)
                .ConfigureAwait(false)).ToDictionary(item => item.ItemId);
            foreach (var itemId in batch)
            {
                contexts.TryGetValue(itemId, out var snapshot);
                // A shared work has no implicit settings owner, including structural collections.
                if (snapshot?.LibraryIds.Count > 1) return null;
                if (snapshot?.LibraryId is not { } libraryId)
                {
                    // Structural collections are not rooted files. They may still be
                    // part of the same logical library as their managed descendants.
                    if (snapshot is not null && IsStructuralKind(snapshot.Kind))
                    {
                        continue;
                    }

                    return null;
                }

                if (foundManagedItem && commonLibraryId != libraryId)
                {
                    return null;
                }

                commonLibraryId = libraryId;
                foundManagedItem = true;
            }
        }

        return commonLibraryId;
    }

    private async Task<(string? Language, string? Region)> ResolveJobCultureAsync(
        MetadataRefreshRequest request,
        Guid? effectiveLibraryId,
        CancellationToken cancellationToken)
    {
        await Task.CompletedTask;
        return (NormalizeOptional(request.Language), NormalizeOptional(request.Region));
    }

    private async Task RunAndReleaseAsync(
        Guid jobId,
        MetadataRefreshRequest request,
        IReadOnlyList<Guid> itemIds,
        Guid? jobLibraryId,
        string? jobLanguage,
        string? jobRegion,
        ActiveRefreshJob state)
    {
        try
        {
            await RunJobAsync(
                jobId,
                request,
                itemIds,
                jobLibraryId,
                jobLanguage,
                jobRegion,
                state.Cancellation.Token).ConfigureAwait(false);
        }
        finally
        {
            NotifyJob(jobId);
            _activeJobs.TryRemove(jobId, out _);
            state.Dispose();
        }
    }

    private async Task RunJobAsync(
        Guid jobId,
        MetadataRefreshRequest request,
        IReadOnlyList<Guid> itemIds,
        Guid? jobLibraryId,
        string? jobLanguage,
        string? jobRegion,
        CancellationToken cancellationToken)
    {
        try
        {
            using (var scope = _scopeFactory.CreateScope())
            {
                var workflow = scope.ServiceProvider.GetRequiredService<IMetadataRefreshWorkflowBus>();
                await workflow.StartJobAsync(jobId, cancellationToken).ConfigureAwait(false);
            }

            var failed = 0;
            var ambiguous = 0;
            foreach (var itemId in itemIds)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var outcome = await ProcessItemInNewScopeAsync(
                    jobId,
                    itemId,
                    request,
                    jobLibraryId,
                    jobLanguage,
                    jobRegion,
                    cancellationToken).ConfigureAwait(false);
                NotifyJob(jobId);
                switch (outcome)
                {
                    case RefreshItemOutcome.Completed:
                    case RefreshItemOutcome.Skipped:
                        break;
                    case RefreshItemOutcome.AwaitingConfirmation:
                        ambiguous++;
                        break;
                    case RefreshItemOutcome.Failed:
                        failed++;
                        break;
                }
            }

            var finalStatus = failed == itemIds.Count
                ? MetadataJobStatus.Failed
                : failed > 0 || ambiguous > 0
                    ? MetadataJobStatus.PartiallyCompleted
                    : MetadataJobStatus.Completed;
            var finalError = failed > 0 || ambiguous > 0
                ? $"{failed} item(s) failed and {ambiguous} item(s) require confirmation."
                : null;

            using var completionScope = _scopeFactory.CreateScope();
            var completionWorkflow = completionScope.ServiceProvider
                .GetRequiredService<IMetadataRefreshWorkflowBus>();
            await completionWorkflow.CompleteJobAsync(
                jobId,
                finalStatus,
                finalError,
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await PersistCancellationAsync(jobId).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await PersistFatalFailureAsync(jobId, ex).ConfigureAwait(false);
        }
    }

    private async Task<RefreshItemOutcome> ProcessItemInNewScopeAsync(
        Guid jobId,
        Guid itemId,
        MetadataRefreshRequest request,
        Guid? jobLibraryId,
        string? jobLanguage,
        string? jobRegion,
        CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();
        var workflow = scope.ServiceProvider.GetRequiredService<IMetadataRefreshWorkflowBus>();
        var scraper = scope.ServiceProvider.GetRequiredService<IMetadataScraperBus>();

        try
        {
            await workflow.UpdateJobItemAsync(
                jobId,
                new MetadataRefreshExecutionItemUpdate
                {
                    ItemId = itemId,
                    Status = MetadataJobItemStatus.Searching
                },
                cancellationToken).ConfigureAwait(false);

            var editor = await scraper.GetItemEditorAsync(itemId, cancellationToken)
                .ConfigureAwait(false)
                ?? throw new InvalidOperationException($"Media item '{itemId}' cannot be edited.");

            var language = NormalizeOptional(request.Language) ??
                           NormalizeOptional(jobLanguage);
            var region = NormalizeOptional(request.Region) ??
                         NormalizeOptional(jobRegion);

            var providers = await scraper.GetProvidersAsync(itemId, cancellationToken)
                .ConfigureAwait(false);
            if (request.Trigger == MetadataRefreshTrigger.Import && !providers.Any(provider => provider.IsConfigured && (provider.SupportsSearch ||
                provider.SupportsFetch && editor.ExternalIds.Any(id => id.ProviderKey.Equals(provider.Key, StringComparison.OrdinalIgnoreCase)))))
            {
                await workflow.UpdateJobItemAsync(jobId, new MetadataRefreshExecutionItemUpdate
                {
                    ItemId = itemId, Status = MetadataJobItemStatus.Skipped,
                    ChangeSummaryJson = JsonSerializer.Serialize(new { OutcomeCode = providers.Count == 0 ? "UnsupportedKind" : "ProviderUnavailable" })
                }, cancellationToken).ConfigureAwait(false);
                return RefreshItemOutcome.Skipped;
            }
            var configuredProviders = providers
                .Where(provider => provider.IsConfigured && provider.SupportsFetch)
                .Select(provider => provider.Key)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var identified = editor.ExternalIds
                .Where(externalId => configuredProviders.Contains(externalId.ProviderKey))
                .OrderByDescending(static externalId => externalId.IsPrimary)
                .FirstOrDefault();

            if (identified is not null)
            {
                if (request.Mode == MetadataApplyMode.ReplaceSelected)
                {
                    await MarkAwaitingConfirmationAsync(
                        workflow,
                        jobId,
                        itemId,
                        identified.ProviderKey,
                        identified.Value,
                        1,
                        cancellationToken).ConfigureAwait(false);
                    return RefreshItemOutcome.AwaitingConfirmation;
                }

                return await PreviewAndApplyAsync(
                    workflow,
                    scraper,
                    jobId,
                    itemId,
                    identified.ProviderKey,
                    identified.Value,
                    1,
                    request,
                    request.ImagePolicy,
                    language,
                    region,
                    cancellationToken).ConfigureAwait(false);
            }

            var candidates = await scraper.SearchAsync(
                new MetadataSearchRequest
                {
                    ItemId = itemId,
                    Language = language,
                    Region = region
                },
                cancellationToken).ConfigureAwait(false);
            var ordered = candidates
                .OrderByDescending(static candidate => candidate.MatchScore)
                .ThenBy(static candidate => candidate.ProviderKey, StringComparer.OrdinalIgnoreCase)
                .ThenBy(static candidate => candidate.ExternalId, StringComparer.Ordinal)
                .ToArray();

            if (ordered.Length == 0)
            {
                await workflow.UpdateJobItemAsync(
                    jobId,
                    new MetadataRefreshExecutionItemUpdate
                    {
                        ItemId = itemId,
                        Status = request.Trigger == MetadataRefreshTrigger.Import ? MetadataJobItemStatus.AwaitingConfirmation : MetadataJobItemStatus.Skipped,
                        ChangeSummaryJson = JsonSerializer.Serialize(new { OutcomeCode = "NoCandidates" }),
                        Error = "No metadata candidates were found."
                    },
                    cancellationToken).ConfigureAwait(false);
                return request.Trigger == MetadataRefreshTrigger.Import ? RefreshItemOutcome.AwaitingConfirmation : RefreshItemOutcome.Skipped;
            }

            var selected = SelectAutomaticCandidate(ordered, request);
            if (selected is null || request.Mode == MetadataApplyMode.ReplaceSelected)
            {
                var best = ordered[0];
                await MarkAwaitingConfirmationAsync(
                    workflow,
                    jobId,
                    itemId,
                    best.ProviderKey,
                    best.ExternalId,
                    best.MatchScore,
                    cancellationToken).ConfigureAwait(false);
                return RefreshItemOutcome.AwaitingConfirmation;
            }

            return await PreviewAndApplyAsync(
                workflow,
                scraper,
                jobId,
                itemId,
                selected.ProviderKey,
                selected.ExternalId,
                selected.MatchScore,
                request,
                request.ImagePolicy,
                language,
                region,
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            try
            {
                await workflow.UpdateJobItemAsync(
                    jobId,
                    new MetadataRefreshExecutionItemUpdate
                    {
                        ItemId = itemId,
                        Status = MetadataJobItemStatus.Failed,
                        Error = NormalizeError(ex.Message)
                    },
                    CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                // Preserve the original per-item failure. The outer job still
                // advances to the next item and records an aggregate error.
            }

            return RefreshItemOutcome.Failed;
        }
    }

    private static MetadataCandidate? SelectAutomaticCandidate(
        IReadOnlyList<MetadataCandidate> candidates,
        MetadataRefreshRequest request)
    {
        var exactMatches = candidates.Where(static candidate => candidate.IsExactIdMatch).ToArray();
        var exactAllowed = request.AutomaticallyApplyExactMatches;
        if (exactAllowed && exactMatches.Length == 1)
        {
            return exactMatches[0];
        }

        if (exactMatches.Length > 1)
        {
            return null;
        }

        var highConfidenceAllowed = request.AutomaticallyApplyHighConfidenceMatches;
        if (!highConfidenceAllowed)
        {
            return null;
        }

        var threshold = DefaultHighConfidenceThreshold;
        var requiredGap = DefaultMinimumScoreGap;
        var best = candidates[0];
        var gap = candidates.Count == 1
            ? 1
            : best.MatchScore - candidates[1].MatchScore;
        // Tolerate binary subtraction error at the documented 0.10 boundary.
        return best.MatchScore >= threshold && gap + 1e-12 >= requiredGap ? best : null;
    }

    private async Task<RefreshItemOutcome> PreviewAndApplyAsync(
        IMetadataRefreshWorkflowBus workflow,
        IMetadataScraperBus scraper,
        Guid jobId,
        Guid itemId,
        string providerKey,
        string externalId,
        double score,
        MetadataRefreshRequest request,
        MetadataImagePolicy imagePolicy,
        string? language,
        string? region,
        CancellationToken cancellationToken)
    {
        var preview = await scraper.PreviewAsync(
            new MetadataPreviewRequest
            {
                ItemId = itemId,
                ProviderKey = providerKey,
                ExternalId = externalId,
                Mode = request.Mode,
                ImagePolicy = imagePolicy,
                Language = language,
                Region = region
            },
            cancellationToken).ConfigureAwait(false);
        var selectedFields = preview.FieldChanges
            .Where(static change => change.WillApply)
            .Select(static change => change.Field)
            .ToHashSet();
        var selectedImages = preview.Images.Where(static image => image.IsSelected).ToArray();

        await workflow.UpdateJobItemAsync(
            jobId,
            new MetadataRefreshExecutionItemUpdate
            {
                ItemId = itemId,
                Status = MetadataJobItemStatus.Applying,
                ProviderKey = providerKey,
                ExternalId = externalId,
                MatchScore = score
            },
            cancellationToken).ConfigureAwait(false);

        MetadataApplyResult? result = null;
        if (selectedFields.Count > 0 || selectedImages.Length > 0)
        {
            result = await scraper.ApplyAsync(
                new MetadataApplyRequest
                {
                    Preview = preview,
                    SelectedFields = selectedFields,
                    SelectedImages = selectedImages,
                    OverwriteLockedFields = false
                },
                cancellationToken).ConfigureAwait(false);
        }

        if (result is not null &&
            (result.ChangedFieldCount > 0 || result.ChangedImageCount > 0))
        {
            try
            {
                if (_organizationCoordinator is not null)
                {
                    await _organizationCoordinator.EnqueueAsync(
                        BusOrganizationSuggestionTrigger.EvidenceChanged,
                        [itemId],
                        cancellationToken).ConfigureAwait(false);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // Metadata has already committed successfully. The organization
                // workbench exposes an explicit retry for advisory suggestions.
                System.Diagnostics.Debug.WriteLine(
                    $"Organization evidence refresh failed: {exception.Message}");
            }

        }

        var summary = JsonSerializer.Serialize(new
        {
            Provider = providerKey,
            ExternalId = externalId,
            ChangedFields = result?.ChangedFieldCount ?? 0,
            ChangedImages = result?.ChangedImageCount ?? 0
        });
        var peopleWarning = preview.Warnings.Concat(result?.Warnings ?? [])
            .FirstOrDefault(warning => warning.StartsWith("CreditAssociation_", StringComparison.Ordinal));
        if (preview.RequiresPersonSelection || peopleWarning is not null)
        {
            await workflow.UpdateJobItemAsync(jobId, new MetadataRefreshExecutionItemUpdate
            {
                ItemId = itemId, Status = MetadataJobItemStatus.AwaitingConfirmation,
                ProviderKey = providerKey, ExternalId = externalId, MatchScore = score,
                ChangeSummaryJson = summary, Error = peopleWarning ?? "CreditAssociation_IdentityRequired"
            }, cancellationToken).ConfigureAwait(false);
            return RefreshItemOutcome.AwaitingConfirmation;
        }
        await workflow.UpdateJobItemAsync(
            jobId,
            new MetadataRefreshExecutionItemUpdate
            {
                ItemId = itemId,
                Status = MetadataJobItemStatus.Completed,
                ProviderKey = providerKey,
                ExternalId = externalId,
                MatchScore = score,
                ChangeSummaryJson = summary
            },
            cancellationToken).ConfigureAwait(false);
        return RefreshItemOutcome.Completed;
    }

    private static async Task MarkAwaitingConfirmationAsync(
        IMetadataRefreshWorkflowBus workflow,
        Guid jobId,
        Guid itemId,
        string providerKey,
        string externalId,
        double score,
        CancellationToken cancellationToken)
    {
        await workflow.UpdateJobItemAsync(
            jobId,
            new MetadataRefreshExecutionItemUpdate
            {
                ItemId = itemId,
                Status = MetadataJobItemStatus.AwaitingConfirmation,
                ProviderKey = providerKey,
                ExternalId = externalId,
                MatchScore = score,
                Error = "The best metadata match requires confirmation."
            },
            cancellationToken).ConfigureAwait(false);
    }

    private async Task PersistCancellationAsync(Guid jobId)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var workflow = scope.ServiceProvider.GetRequiredService<IMetadataRefreshWorkflowBus>();
            var job = await workflow.GetJobAsync(jobId, CancellationToken.None).ConfigureAwait(false);
            if (job?.Status is MetadataJobStatus.Pending or MetadataJobStatus.Running)
            {
                await workflow.CancelJobAsync(jobId, CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch
        {
            // A later application start marks any still-active durable row as interrupted.
        }
    }

    private async Task PersistFatalFailureAsync(Guid jobId, Exception exception)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var workflow = scope.ServiceProvider.GetRequiredService<IMetadataRefreshWorkflowBus>();
            var job = await workflow.GetJobAsync(jobId, CancellationToken.None).ConfigureAwait(false);
            if (job?.Status is MetadataJobStatus.Pending or MetadataJobStatus.Running)
            {
                var error = NormalizeError(exception.Message);
                if (job.Status == MetadataJobStatus.Pending)
                {
                    try
                    {
                        await workflow.StartJobAsync(jobId, CancellationToken.None).ConfigureAwait(false);
                        job = job with { Status = MetadataJobStatus.Running };
                    }
                    catch
                    {
                        // CompleteRefreshJobAsync also accepts a pending job. If
                        // starting fails again, preserve the fatal job-level error.
                    }
                }

                if (job.Status == MetadataJobStatus.Running)
                {
                    foreach (var item in job.Items.Where(static item => item.Status is
                                 MetadataJobItemStatus.Pending or
                                 MetadataJobItemStatus.Searching or
                                 MetadataJobItemStatus.Applying))
                    {
                        try
                        {
                            await workflow.UpdateJobItemAsync(
                                jobId,
                                new MetadataRefreshExecutionItemUpdate
                                {
                                    ItemId = item.ItemId,
                                    Status = MetadataJobItemStatus.Failed,
                                    Error = error
                                },
                                CancellationToken.None).ConfigureAwait(false);
                        }
                        catch
                        {
                            // Continue reconciling the remaining durable rows.
                        }
                    }
                }

                await workflow.CompleteJobAsync(
                    jobId,
                    MetadataJobStatus.Failed,
                    error,
                    CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch
        {
            // Keep the original error isolated from the UI thread. Startup recovery
            // will reconcile an active durable job if this persistence attempt fails.
        }
    }

    private static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static bool IsStructuralKind(MetadataMediaKind kind) => kind is
        MetadataMediaKind.MusicAlbum or
        MetadataMediaKind.AudioBookSeries or
        MetadataMediaKind.Radio or
        MetadataMediaKind.MovieSeries or
        MetadataMediaKind.TvSeason or
        MetadataMediaKind.TvSeries;

    private static string NormalizeError(string? value)
    {
        var normalized = string.IsNullOrWhiteSpace(value)
            ? "Metadata refresh failed."
            : value.Trim();
        return normalized.Length <= MaximumPersistedErrorLength
            ? normalized
            : normalized[..MaximumPersistedErrorLength];
    }

    private enum RefreshItemOutcome
    {
        Completed,
        Skipped,
        AwaitingConfirmation,
        Failed
    }

    private sealed class ActiveRefreshJob(CancellationTokenSource cancellation) : IDisposable
    {
        private int _disposed;

        public CancellationTokenSource Cancellation { get; } = cancellation;

        public Task Completion { get; set; } = Task.CompletedTask;

        public bool TryCancel()
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return false;
            }

            try
            {
                Cancellation.Cancel();
                return true;
            }
            catch (ObjectDisposedException)
            {
                return false;
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                Cancellation.Dispose();
            }
        }
    }
}
