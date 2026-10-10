using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.Application.Workspaces;
using Koukei.Application.Playback;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.Application.Tests;

public sealed class MetadataRefreshCoordinatorTests
{
    [Fact]
    public async Task Large_job_resolves_settings_context_in_bounded_batches()
    {
        var token = TestContext.Current.CancellationToken;
        var ids = Enumerable.Range(0, 401).Select(_ => Guid.NewGuid()).ToArray();
        var libraryId = Guid.NewGuid();
        var store = new FakeMetadataStore(ids, libraryId);
        using var services = CreateServices(store, new FakeMetadataScraper());
        using var coordinator = CreateCoordinator(services);
        var jobId = await coordinator.StartAsync(new MetadataRefreshRequest { ItemIds = ids }, token);
        await coordinator.WaitForCompletionAsync(jobId, token).WaitAsync(TimeSpan.FromSeconds(20), token);
        Assert.Equal(libraryId, store.LastCreateRequest!.LibraryId);
        Assert.Equal(2, store.ContextBatchCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Shared_collection_never_infers_settings_owner_but_explicit_library_is_honored(bool explicitLibrary)
    {
        var token = TestContext.Current.CancellationToken;
        var libraryId = Guid.NewGuid(); var itemId = Guid.NewGuid(); var collectionId = Guid.NewGuid();
        var store = new FakeMetadataStore([itemId, collectionId], libraryId);
        store.ContextOverrides[collectionId] = new MetadataRefreshItemContext
        {
            ItemId = collectionId, Kind = MetadataMediaKind.MusicAlbum,
            LibraryIds = [libraryId, Guid.NewGuid()]
        };
        using var services = CreateServices(store, new FakeMetadataScraper());
        using var coordinator = CreateCoordinator(services);
        var jobId = await coordinator.StartAsync(new MetadataRefreshRequest
        {
            ItemIds = [itemId, collectionId], LibraryId = explicitLibrary ? libraryId : null
        }, token);
        await coordinator.WaitForCompletionAsync(jobId, token).WaitAsync(TimeSpan.FromSeconds(5), token);
        Assert.Equal(explicitLibrary ? libraryId : (Guid?)null, store.LastCreateRequest!.LibraryId);
        Assert.Equal(explicitLibrary ? 0 : 1, store.ContextBatchCalls);
    }

    [Theory]
    [InlineData(0.93, 0.83, true)]
    [InlineData(0.94, 0.84, true)]
    [InlineData(0.94, 0.840001, false)]
    [InlineData(0.92, 0.70, false)]
    public async Task Import_only_applies_unambiguous_high_confidence_matches(double best, double second, bool applied)
    {
        var token = TestContext.Current.CancellationToken;
        var id = Guid.NewGuid();
        var store = new FakeMetadataStore(id);
        var scraper = new FakeMetadataScraper { SearchResults = [Candidate("tmdb", "one", best, false), Candidate("tmdb", "two", second, false)] };
        using var services = CreateServices(store, scraper);
        using var coordinator = CreateCoordinator(services);
        var notifications = 0;
        coordinator.JobChanged += (_, _) => Interlocked.Increment(ref notifications);
        var jobId = await coordinator.StartAsync(new MetadataRefreshRequest { ItemIds = [id], Trigger = MetadataRefreshTrigger.Import, AutomaticallyApplyHighConfidenceMatches = true }, token);
        await coordinator.WaitForCompletionAsync(jobId, token).WaitAsync(TimeSpan.FromSeconds(5), token);
        Assert.Equal(applied ? 1 : 0, scraper.ApplyCount);
        Assert.True(notifications > 0);
        if (applied)
        {
            Assert.Equal(MetadataApplyMode.FillMissing, scraper.LastPreviewRequest!.Mode);
            Assert.False(scraper.LastApplyRequest!.OverwriteLockedFields);
        }
    }

    [Fact]
    public async Task Person_identity_warning_keeps_existing_job_reviewable_after_other_fields_apply()
    {
        var token = TestContext.Current.CancellationToken; var id = Guid.NewGuid();
        var store = new FakeMetadataStore(id);
        var scraper = new FakeMetadataScraper { RequiresPersonSelection = true, SearchResults = [Candidate("tmdb", "42", 1, true)] };
        using var services = CreateServices(store, scraper); using var coordinator = CreateCoordinator(services);
        var jobId = await coordinator.StartAsync(new MetadataRefreshRequest { ItemIds = [id], Trigger = MetadataRefreshTrigger.Manual }, token);
        await coordinator.WaitForCompletionAsync(jobId, token).WaitAsync(TimeSpan.FromSeconds(5), token);
        var item = Assert.Single((await store.GetJobAsync(jobId, token))!.Items);
        Assert.Equal(MetadataJobItemStatus.AwaitingConfirmation, item.Status);
        Assert.Equal("CreditAssociation_IdentityRequired", item.Error);
        Assert.Equal(1, scraper.ApplyCount);
    }

    [Fact]
    public async Task Import_without_matches_stays_reviewable_instead_of_silently_completing()
    {
        var token = TestContext.Current.CancellationToken;
        var id = Guid.NewGuid();
        var store = new FakeMetadataStore(id);
        var scraper = new FakeMetadataScraper();
        using var services = CreateServices(store, scraper);
        using var coordinator = CreateCoordinator(services);
        var jobId = await coordinator.StartAsync(new MetadataRefreshRequest { ItemIds = [id], Trigger = MetadataRefreshTrigger.Import }, token);
        await coordinator.WaitForCompletionAsync(jobId, token).WaitAsync(TimeSpan.FromSeconds(5), token);
        var job = await store.GetJobAsync(jobId, token);
        Assert.Equal(MetadataJobItemStatus.AwaitingConfirmation, Assert.Single(job!.Items).Status);
        Assert.Equal(0, scraper.ApplyCount);
    }
    [Fact]
    public async Task Exact_match_is_previewed_applied_and_persisted()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var itemId = Guid.NewGuid();
        var store = new FakeMetadataStore(itemId);
        var scraper = new FakeMetadataScraper
        {
            SearchResults =
            [
                Candidate("tmdb", "42", 1, exact: true)
            ]
        };
        var contentChangeNotifier = new MediaContentChangeNotifier();
        using var services = CreateServices(store, scraper);
        scraper.Committed = () => contentChangeNotifier.Publish();
        using var coordinator = CreateCoordinator(services);

        var jobId = await coordinator.StartAsync(new MetadataRefreshRequest
        {
            ItemIds = [itemId],
            Mode = MetadataApplyMode.UpdateIdentified
        }, cancellationToken);
        await coordinator.WaitForCompletionAsync(jobId, cancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);

        var job = Assert.IsType<MetadataRefreshExecutionJob>(
            await store.GetJobAsync(jobId, cancellationToken));
        Assert.Equal(MetadataJobStatus.Completed, job.Status);
        Assert.Equal(MetadataJobItemStatus.Completed, Assert.Single(job.Items).Status);
        Assert.Equal(1, scraper.ApplyCount);
        var appliedFields = Assert.IsType<HashSet<Koukei.Application.Models.MetadataField>>(
            scraper.LastApplyRequest?.SelectedFields);
        Assert.Equal(
            [Koukei.Application.Models.MetadataField.Overview],
            appliedFields.Order().ToArray());
        Assert.Equal(
            [MetadataJobItemStatus.Searching, MetadataJobItemStatus.Applying, MetadataJobItemStatus.Completed],
            store.ItemTransitions);
        Assert.Equal(1, contentChangeNotifier.Revision);
    }

    [Fact]
    public async Task Ambiguous_match_waits_for_confirmation_without_writing()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var itemId = Guid.NewGuid();
        var store = new FakeMetadataStore(itemId);
        var scraper = new FakeMetadataScraper
        {
            SearchResults =
            [
                Candidate("tmdb", "first", 0.91),
                Candidate("tmdb", "second", 0.90)
            ]
        };
        using var services = CreateServices(store, scraper);
        using var coordinator = CreateCoordinator(services);

        var jobId = await coordinator.StartAsync(new MetadataRefreshRequest
        {
            ItemIds = [itemId],
            AutomaticallyApplyHighConfidenceMatches = true
        }, cancellationToken);
        await coordinator.WaitForCompletionAsync(jobId, cancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);

        var job = Assert.IsType<MetadataRefreshExecutionJob>(
            await store.GetJobAsync(jobId, cancellationToken));
        Assert.Equal(MetadataJobStatus.PartiallyCompleted, job.Status);
        var jobItem = Assert.Single(job.Items);
        Assert.Equal(MetadataJobItemStatus.AwaitingConfirmation, jobItem.Status);
        Assert.Equal("first", jobItem.ExternalId);
        Assert.Equal(0, scraper.ApplyCount);
    }

    [Fact]
    public async Task Cancellation_keeps_finished_state_and_cancels_remaining_work()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var itemId = Guid.NewGuid();
        var store = new FakeMetadataStore(itemId);
        var scraper = new FakeMetadataScraper { BlockSearch = true };
        using var services = CreateServices(store, scraper);
        using var coordinator = CreateCoordinator(services);

        var jobId = await coordinator.StartAsync(
            new MetadataRefreshRequest { ItemIds = [itemId] },
            cancellationToken);
        await scraper.SearchStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);

        Assert.True(await coordinator.CancelAsync(jobId, cancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(5), cancellationToken));

        var job = Assert.IsType<MetadataRefreshExecutionJob>(
            await store.GetJobAsync(jobId, cancellationToken));
        Assert.Equal(MetadataJobStatus.Canceled, job.Status);
        Assert.Equal(MetadataJobItemStatus.Canceled, Assert.Single(job.Items).Status);
        Assert.Equal(0, scraper.ApplyCount);
    }

    [Fact]
    public async Task Initialization_interrupts_previous_process_jobs_once()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var itemId = Guid.NewGuid();
        var store = new FakeMetadataStore(itemId);
        var scraper = new FakeMetadataScraper();
        using var services = CreateServices(store, scraper);
        using var coordinator = CreateCoordinator(services);

        await coordinator.InitializeAsync(cancellationToken);
        await coordinator.InitializeAsync(cancellationToken);

        Assert.Equal(1, store.InterruptCalls);
    }

    [Fact]
    public async Task Refresh_uses_requested_culture_and_image_policy()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var itemId = Guid.NewGuid();
        var store = new FakeMetadataStore(itemId);
        var scraper = new FakeMetadataScraper
        {
            SearchResults = [Candidate("tmdb", "42", 1, exact: true)]
        };
        using var services = CreateServices(store, scraper);
        using var coordinator = CreateCoordinator(services);

        var jobId = await coordinator.StartAsync(
            new MetadataRefreshRequest
            {
                ItemIds = [itemId],
                Language = "ja-JP",
                Region = "JP",
                ImagePolicy = MetadataImagePolicy.KeepExisting
            },
            cancellationToken);
        await coordinator.WaitForCompletionAsync(jobId, cancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);

        var job = Assert.IsType<MetadataRefreshExecutionJob>(
            await store.GetJobAsync(jobId, cancellationToken));
        Assert.Null(job.MediaLibraryId);
        Assert.Equal("ja-JP", scraper.LastPreviewRequest?.Language);
        Assert.Equal("JP", scraper.LastPreviewRequest?.Region);
        Assert.Equal(MetadataImagePolicy.KeepExisting, scraper.LastPreviewRequest?.ImagePolicy);
    }

    [Fact]
    public async Task One_item_failure_does_not_stop_later_items()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var failedItemId = Guid.NewGuid();
        var successfulItemId = Guid.NewGuid();
        var store = new FakeMetadataStore([failedItemId, successfulItemId]);
        var scraper = new FakeMetadataScraper
        {
            FailingSearchItemId = failedItemId,
            SearchResults = [Candidate("tmdb", "42", 1, exact: true)]
        };
        using var services = CreateServices(store, scraper);
        using var coordinator = CreateCoordinator(services);

        var jobId = await coordinator.StartAsync(
            new MetadataRefreshRequest { ItemIds = [failedItemId, successfulItemId] },
            cancellationToken);
        await coordinator.WaitForCompletionAsync(jobId, cancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);

        var job = Assert.IsType<MetadataRefreshExecutionJob>(
            await store.GetJobAsync(jobId, cancellationToken));
        Assert.Equal(MetadataJobStatus.PartiallyCompleted, job.Status);
        Assert.Equal(
            MetadataJobItemStatus.Failed,
            job.Items.Single(item => item.ItemId == failedItemId).Status);
        Assert.Equal(
            MetadataJobItemStatus.Completed,
            job.Items.Single(item => item.ItemId == successfulItemId).Status);
        Assert.Equal(1, scraper.ApplyCount);
    }

    [Fact]
    public async Task Existing_external_id_fetches_directly_without_search()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var itemId = Guid.NewGuid();
        var store = new FakeMetadataStore(itemId);
        var scraper = new FakeMetadataScraper
        {
            EditorExternalIds = [new MetadataExternalId("tmdb", "known-id", true)]
        };
        using var services = CreateServices(store, scraper);
        using var coordinator = CreateCoordinator(services);

        var jobId = await coordinator.StartAsync(
            new MetadataRefreshRequest
            {
                ItemIds = [itemId],
                Mode = MetadataApplyMode.UpdateIdentified
            },
            cancellationToken);
        await coordinator.WaitForCompletionAsync(jobId, cancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);

        Assert.Equal(0, scraper.SearchCalls);
        Assert.Equal("known-id", scraper.LastPreviewRequest?.ExternalId);
        Assert.Equal(1, scraper.ApplyCount);
    }

    private static ServiceProvider CreateServices(
        FakeMetadataStore store,
        FakeMetadataScraper scraper)
    {
        return new ServiceCollection()
            .AddScoped<IMetadataRefreshWorkflowBus>(_ => store)
            .AddScoped<IMetadataScraperBus>(_ => scraper)
            .BuildServiceProvider();
    }

    private static MetadataRefreshCoordinator CreateCoordinator(
        ServiceProvider services) => new(services.GetRequiredService<IServiceScopeFactory>());

    private static MetadataCandidate Candidate(
        string provider,
        string externalId,
        double score,
        bool exact = false) =>
        new()
        {
            ProviderKey = provider,
            ExternalId = externalId,
            Name = $"Candidate {externalId}",
            Kind = MetadataMediaKind.Movie,
            MatchScore = score,
            IsExactIdMatch = exact
        };

    private sealed class FakeMetadataScraper : IMetadataScraperBus
    {
        public Task<MetadataPreparedApply> PrepareApplyAsync(MetadataApplyRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<MetadataApplyResult> ApplyPreparedAsync(MetadataPreparedApply prepared, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public IReadOnlyList<MetadataCandidate> SearchResults { get; init; } = [];

        public bool BlockSearch { get; init; }
        public bool RequiresPersonSelection { get; init; }

        public Guid? FailingSearchItemId { get; init; }

        public TaskCompletionSource SearchStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Action? Committed { get; set; }
        public int ApplyCount { get; private set; }

        public int SearchCalls { get; private set; }

        public IReadOnlyList<MetadataExternalId> EditorExternalIds { get; init; } = [];

        public MetadataPreviewRequest? LastPreviewRequest { get; private set; }

        public MetadataApplyRequest? LastApplyRequest { get; private set; }

        public Task<IReadOnlyList<MetadataProviderInfo>> GetProvidersAsync(
            Guid? requestedItemId = null,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<MetadataProviderInfo>>(
            [
                new MetadataProviderInfo
                {
                    Key = "tmdb",
                    DisplayName = "TMDb",
                    IsConfigured = true,
                    SupportsSearch = true,
                    SupportsFetch = true,
                    SupportedKinds = [MetadataMediaKind.Movie]
                }
            ]);
        }

        public async Task<IReadOnlyList<MetadataCandidate>> SearchAsync(
            MetadataSearchRequest request,
            CancellationToken cancellationToken = default)
        {
            SearchCalls++;
            SearchStarted.TrySetResult();
            if (request.ItemId == FailingSearchItemId)
            {
                throw new InvalidOperationException("Provider failed for this item.");
            }

            if (BlockSearch)
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }

            return SearchResults;
        }

        public Task<MetadataApplyPreview> PreviewAsync(
            MetadataPreviewRequest request,
            CancellationToken cancellationToken = default)
        {
            LastPreviewRequest = request;
            var candidate = SearchResults.FirstOrDefault(result =>
                    result.ProviderKey == request.ProviderKey && result.ExternalId == request.ExternalId)
                ?? Candidate(request.ProviderKey, request.ExternalId, 1, exact: true);
            return Task.FromResult(new MetadataApplyPreview
            {
                ItemId = request.ItemId,
                Kind = MetadataMediaKind.Movie,
                Candidate = candidate,
                DocumentFingerprint = "fingerprint",
                Mode = request.Mode,
                ImagePolicy = request.ImagePolicy,
                RequiresPersonSelection = RequiresPersonSelection,
                FieldChanges =
                [
                    new MetadataFieldChange
                    {
                        Field = Koukei.Application.Models.MetadataField.Overview,
                        ProposedValue = "Overview",
                        WillApply = true
                    }
                ]
            });
        }

        public Task<MetadataApplyResult> ApplyAsync(
            MetadataApplyRequest request,
            CancellationToken cancellationToken = default)
        {
            ApplyCount++;
            Committed?.Invoke();
            LastApplyRequest = request;
            return Task.FromResult(new MetadataApplyResult
            {
                ItemId = request.Preview.ItemId,
                ChangedFieldCount = request.SelectedFields.Count,
                AppliedAt = DateTimeOffset.UtcNow
            });
        }

        public Task<MetadataItemEditor?> GetItemEditorAsync(
            Guid requestedItemId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<MetadataItemEditor?>(new MetadataItemEditor
            {
                ItemId = requestedItemId,
                Name = "Movie",
                Kind = MetadataMediaKind.Movie,
                ExternalIds = EditorExternalIds
            });

        public Task<MetadataItemEditor> SaveItemEditorAsync(
            MetadataEditRequest request,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(request.Item);

        public Task<PagedResult<MetadataRefreshJobSummary>> GetJobsAsync(
            Guid? libraryId = null,
            string? cursor = null,
            int take = 50,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new PagedResult<MetadataRefreshJobSummary> { Items = [], TotalCount = 0, Take = take });

        public Task<MetadataRefreshJobDetail?> GetJobAsync(
            Guid jobId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<MetadataRefreshJobDetail?>(null);

        public Task<bool> CompleteJobItemReviewAsync(
            Guid jobId,
            Guid itemId,
            MetadataApplyResult result,
            CancellationToken cancellationToken = default) => Task.FromResult(true);
    }

    private sealed class FakeMetadataStore : IMetadataRefreshWorkflowBus
    {
        private readonly object _sync = new();
        private readonly Dictionary<Guid, MutableJob> _jobs = [];
        private readonly IReadOnlyList<Guid> _itemIds;
        private readonly Guid? _libraryId;
        private readonly MetadataMediaKind _itemKind;

        public FakeMetadataStore(
            Guid itemId,
            Guid? libraryId = null,
            MetadataMediaKind itemKind = MetadataMediaKind.Movie)
            : this([itemId], libraryId, itemKind)
        {
        }

        public FakeMetadataStore(
            IReadOnlyList<Guid> itemIds,
            Guid? libraryId = null,
            MetadataMediaKind itemKind = MetadataMediaKind.Movie)
        {
            _itemIds = itemIds;
            _libraryId = libraryId;
            _itemKind = itemKind;
        }

        public List<MetadataJobItemStatus> ItemTransitions { get; } = [];
        public Dictionary<Guid, MetadataRefreshItemContext> ContextOverrides { get; } = [];
        public int ContextBatchCalls { get; private set; }

        public async Task<IReadOnlyList<MetadataRefreshItemContext>> GetItemContextsAsync(
            IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken = default)
        {
            ContextBatchCalls++;
            var result = new List<MetadataRefreshItemContext>();
            foreach (var id in itemIds)
                if (await GetItemContextAsync(id, cancellationToken) is { } context) result.Add(context);
            return result;
        }

        public int InterruptCalls { get; private set; }

        public MetadataRefreshExecutionCreate? LastCreateRequest { get; private set; }

        public Task<IReadOnlyList<Guid>> ResolveItemIdsAsync(
            Guid? libraryId,
            Guid? collectionId,
            bool includeChildren,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(_itemIds);

        public Task<MetadataRefreshItemContext?> GetItemContextAsync(
            Guid requestedItemId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<MetadataRefreshItemContext?>(ContextOverrides.TryGetValue(requestedItemId, out var overridden)
                ? overridden : _itemIds.Contains(requestedItemId)
                ? new MetadataRefreshItemContext
                {
                    ItemId = requestedItemId,
                    LibraryId = _libraryId,
                    Kind = _itemKind
                }
                : null);

        public Task<Guid> CreateJobAsync(
            MetadataRefreshExecutionCreate request,
            CancellationToken cancellationToken = default)
        {
            LastCreateRequest = request;
            var job = new MutableJob
            {
                Id = Guid.NewGuid(),
                MediaLibraryId = request.LibraryId,
                Trigger = request.Trigger,
                Status = MetadataJobStatus.Pending,
                Items = request.ItemIds.Select(id => new MutableJobItem
                {
                    ItemId = id,
                    Status = MetadataJobItemStatus.Pending
                }).ToList()
            };
            lock (_sync)
            {
                _jobs.Add(job.Id, job);
            }

            return Task.FromResult(job.Id);
        }

        public Task<MetadataRefreshExecutionJob?> GetJobAsync(
            Guid jobId,
            CancellationToken cancellationToken = default)
        {
            lock (_sync)
            {
                return Task.FromResult(_jobs.TryGetValue(jobId, out var job)
                    ? new MetadataRefreshExecutionJob
                    {
                        Id = job.Id,
                        MediaLibraryId = job.MediaLibraryId,
                        Trigger = job.Trigger,
                        Status = job.Status,
                        Items = job.Items.Select(item => new MetadataRefreshExecutionJobItem
                        {
                            ItemId = item.ItemId,
                            Status = item.Status,
                            ProviderKey = item.ProviderKey,
                            ExternalId = item.ExternalId,
                            MatchScore = item.MatchScore,
                            Error = item.Error
                        }).ToArray()
                    }
                    : null);
            }
        }

        public Task StartJobAsync(
            Guid jobId,
            CancellationToken cancellationToken = default)
        {
            lock (_sync)
            {
                _jobs[jobId].Status = MetadataJobStatus.Running;
                return Task.CompletedTask;
            }
        }

        public Task UpdateJobItemAsync(
            Guid jobId,
            MetadataRefreshExecutionItemUpdate update,
            CancellationToken cancellationToken = default)
        {
            lock (_sync)
            {
                var item = _jobs[jobId].Items.Single(candidate => candidate.ItemId == update.ItemId);
                item.Status = update.Status;
                item.ProviderKey = update.ProviderKey;
                item.ExternalId = update.ExternalId;
                item.MatchScore = update.MatchScore;
                item.Error = update.Error;
                ItemTransitions.Add(update.Status);
                return Task.CompletedTask;
            }
        }

        public Task CompleteJobAsync(
            Guid jobId,
            MetadataJobStatus status,
            string? error = null,
            CancellationToken cancellationToken = default)
        {
            lock (_sync)
            {
                _jobs[jobId].Status = status;
                return Task.CompletedTask;
            }
        }

        public Task CancelJobAsync(
            Guid jobId,
            CancellationToken cancellationToken = default)
        {
            lock (_sync)
            {
                var job = _jobs[jobId];
                job.Status = MetadataJobStatus.Canceled;
                foreach (var item in job.Items.Where(candidate => candidate.Status is not
                             (MetadataJobItemStatus.Completed or MetadataJobItemStatus.Skipped or
                              MetadataJobItemStatus.Failed or MetadataJobItemStatus.Canceled)))
                {
                    item.Status = MetadataJobItemStatus.Canceled;
                }

                return Task.CompletedTask;
            }
        }

        public Task<int> InterruptActiveJobsAsync(CancellationToken cancellationToken = default)
        {
            InterruptCalls++;
            return Task.FromResult(0);
        }

        private sealed class MutableJob
        {
            public Guid Id { get; init; }

            public Guid? MediaLibraryId { get; init; }

            public MetadataRefreshTrigger Trigger { get; init; }

            public MetadataJobStatus Status { get; set; }

            public List<MutableJobItem> Items { get; init; } = [];
        }

        private sealed class MutableJobItem
        {
            public Guid ItemId { get; init; }

            public MetadataJobItemStatus Status { get; set; }

            public string? ProviderKey { get; set; }

            public string? ExternalId { get; set; }

            public double? MatchScore { get; set; }

            public string? Error { get; set; }
        }
    }
}
