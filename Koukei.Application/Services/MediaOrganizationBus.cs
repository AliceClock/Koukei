using System.Security.Cryptography;
using System.Text;
using Koukei.Application.Models;
using Koukei.Data.Services;
using DataDtos = Koukei.Data.Dtos;
using DataEnums = Koukei.Data.Enums;

namespace Koukei.Application.Services;

internal sealed class MediaOrganizationBus(
    MediaOrganizationService organization,
    IMediaOrganizationSuggestionEngine suggestionEngine,
    IMetadataScraperBus metadata,
    IMediaOrganizationSuggestionQueueBus suggestionQueue,
    ProbeArtworkPreparation artwork,
    MediaContentChangeNotifier changes) : IMediaOrganizationBus
{
    private async Task<T> WithCommitNotificationAsync<T>(Func<Task<T>> action, Func<T, bool> changed)
    {
        var ownsCommit = !organization.HasTransaction;
        var result = await action().ConfigureAwait(false);
        if (ownsCommit && changed(result)) changes.Publish();
        return result;
    }

    private const int InternalPageSize = 500;

    public async Task<MediaOrganizationInboxItem?> GetItemAsync(
        Guid itemId,
        CancellationToken cancellationToken = default)
    {
        var value = await organization.GetItemAsync(itemId, cancellationToken).ConfigureAwait(false);
        return value is null ? null : ToBusInboxItem(value);
    }

    public async Task<MediaOrganizationInboxSummary> GetInboxSummaryAsync(
        MediaOrganizationQuery? query = null,
        CancellationToken cancellationToken = default)
    {
        var value = await organization.GetInboxSummaryAsync(
            query is null ? null : ToDataQuery(query), cancellationToken).ConfigureAwait(false);
        return new MediaOrganizationInboxSummary
        {
            TotalCount = value.TotalCount,
            FamilyCounts = value.FamilyCounts.ToDictionary(
                pair => ToBusFamily(pair.Key), pair => pair.Value),
            CategoryCounts = value.KindCounts
                .Select(pair => (Category: MediaBusMapper.ToCategory(pair.Key), pair.Value))
                .Where(pair => pair.Category != MediaLibraryCategory.Unknown)
                .ToDictionary(pair => pair.Category, pair => pair.Value),
            ConfidenceCounts = value.ConfidenceCounts.ToDictionary(
                pair => (MediaOrganizationConfidence)(int)pair.Key, pair => pair.Value),
            IssueCounts = value.IssueCounts.ToDictionary(
                pair => (MediaOrganizationIssueKind)(int)pair.Key, pair => pair.Value)
        };
    }

    public async Task<PagedResult<MediaOrganizationInboxItem>> SearchInboxAsync(
        MediaOrganizationQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ValidatePage(0, query.Take, 500);
        var page = await organization.SearchInboxAsync(ToDataQuery(query), cancellationToken).ConfigureAwait(false);
        return new PagedResult<MediaOrganizationInboxItem>
        {
            Items = page.Items.Select(ToBusInboxItem).ToArray(),
            TotalCount = page.TotalCount,
            Skip = page.Skip,
            Take = page.Take, NextCursor = page.NextCursor
        };
    }

    public async Task<PagedResult<MediaOrganizationTarget>> GetTargetsAsync(
        MediaOrganizationTargetQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ValidatePage(0, query.Take, 500);
        if (query.LibraryId is not null && query.OnlyUnmanaged)
        {
            throw new ArgumentException("A target query cannot combine a library with unmanaged-only scope.",
                nameof(query));
        }

        var page = await organization.GetTargetsAsync(ToDataTargetQuery(query), cancellationToken)
            .ConfigureAwait(false);
        return new PagedResult<MediaOrganizationTarget>
        {
            Items = page.Items.Select(ToBusTarget).ToArray(),
            TotalCount = page.TotalCount,
            Skip = page.Skip,
            Take = page.Take, NextCursor = page.NextCursor
        };
    }

    public async Task<MediaOrganizationSuggestionTaskResult> RefreshSuggestionsAsync(
        MediaOrganizationRefreshRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var claimedTaskId = request.TaskId;
        try
        {
            return await RefreshSuggestionsCoreAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await TryCompleteClaimedTaskAsync(
                claimedTaskId,
                MediaOrganizationSuggestionTaskStatus.Canceled,
                "Organization suggestion analysis was canceled.").ConfigureAwait(false);
            throw;
        }
        catch (Exception exception)
        {
            await TryCompleteClaimedTaskAsync(
                claimedTaskId,
                MediaOrganizationSuggestionTaskStatus.Failed,
                exception.Message).ConfigureAwait(false);
            throw;
        }
    }

    private async Task<MediaOrganizationSuggestionTaskResult> RefreshSuggestionsCoreAsync(
        MediaOrganizationRefreshRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.TaskId == Guid.Empty)
        {
            throw new ArgumentException("A claimed suggestion task ID cannot be empty.", nameof(request));
        }
        if (request.ItemIds is { Count: 0 })
        {
            throw new ArgumentException("An explicit item list cannot be empty.", nameof(request));
        }

        cancellationToken.ThrowIfCancellationRequested();

        var inputs = await LoadSuggestionInputsAsync(request, cancellationToken).ConfigureAwait(false);
        var targets = await LoadTargetsAsync(cancellationToken).ConfigureAwait(false);
        var local = suggestionEngine.Compute(inputs, targets).ToDictionary(value => value.ItemId);
        Guid? taskId = request.TaskId;
        var hasRemoteWork = request.IncludeOnlineCandidates && inputs.Any(input =>
            local.TryGetValue(input.ItemId, out var computation) && NeedsOnlineLookup(computation.Suggestions));
        if (hasRemoteWork)
        {
            // Persist deterministic local evidence before the first network
            // request. If the process exits during remote discovery, startup
            // recovery can mark this durable running task as interrupted while
            // the local suggestions remain available to the user.
            var started = await WithCommitNotificationAsync(() => organization.RefreshSuggestionsAsync(
                new DataDtos.MediaOrganizationSuggestionRefreshRequest
                {
                    TaskId = taskId,
                    Trigger = (DataEnums.MediaOrganizationSuggestionTrigger)(int)request.Trigger,
                    Items = inputs.Where(input => local.ContainsKey(input.ItemId)).Select(input =>
                    {
                        var computation = local[input.ItemId];
                        return new DataDtos.MediaOrganizationSuggestionRefreshItem
                        {
                            ItemId = input.ItemId,
                            EvidenceFingerprint = computation.EvidenceFingerprint,
                            EvidencePayloadJson = computation.EvidencePayloadJson,
                            Suggestions = computation.Suggestions.Select(ToDataSuggestion).ToArray()
                        };
                    }).ToArray(),
                    CompleteTask = false
                },
                cancellationToken), _ => true).ConfigureAwait(false);
            taskId = started.TaskId;
        }

        var refreshItems = new List<DataDtos.MediaOrganizationSuggestionRefreshItem>(inputs.Count);
        foreach (var input in inputs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!local.TryGetValue(input.ItemId, out var computation))
            {
                throw new InvalidOperationException(
                    $"Local suggestion computation did not return media item '{input.ItemId}'.");
            }

            var suggestions = computation.Suggestions.ToList();
            if (request.IncludeOnlineCandidates && NeedsOnlineLookup(suggestions))
            {
                try
                {
                    var online = await metadata.GetStructureCandidatesAsync(
                        new MetadataStructureLookupRequest
                        {
                            ItemId = input.ItemId,
                            ProposedCategory = suggestions.FirstOrDefault(value =>
                                value.TargetCategory != input.Category)?.TargetCategory,
                            StructureName = input.Album ?? FirstTaggedStructureName(input.Tags) ??
                                suggestions.FirstOrDefault(value =>
                                    !string.IsNullOrWhiteSpace(value.CollectionName))?.CollectionName,
                            Year = input.ProductionYear,
                            Limit = 10
                        },
                        cancellationToken).ConfigureAwait(false);
                    MergeOnlineSuggestions(input, suggestions, online, targets);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    // Remote discovery is supplemental. Keeping the local
                    // result makes provider outages visible without turning a
                    // deterministic local refresh into a failed task.
                    suggestions.Add(new MediaOrganizationSuggestion
                    {
                        TargetCategory = input.Category,
                        Confidence = MediaOrganizationConfidence.None,
                        Reason = $"Online structure lookup was unavailable: {exception.Message}",
                        SortOrder = suggestions.Count
                    });
                }
            }

            ReevaluateSuggestionConflicts(suggestions);
            var ordered = suggestions
                .OrderByDescending(value => ConfidenceRank(value.Confidence))
                .ThenBy(value => value.SortOrder)
                .Select((value, index) => value with { SortOrder = index })
                .ToArray();
            refreshItems.Add(new DataDtos.MediaOrganizationSuggestionRefreshItem
            {
                ItemId = input.ItemId,
                EvidenceFingerprint = computation.EvidenceFingerprint,
                EvidencePayloadJson = computation.EvidencePayloadJson,
                Suggestions = ordered.Select(ToDataSuggestion).ToArray()
            });
        }

        var result = await WithCommitNotificationAsync(() => organization.RefreshSuggestionsAsync(
            new DataDtos.MediaOrganizationSuggestionRefreshRequest
            {
                TaskId = taskId,
                Trigger = (DataEnums.MediaOrganizationSuggestionTrigger)(int)request.Trigger,
                Items = refreshItems,
                CompleteTask = true
            },
            cancellationToken), _ => true).ConfigureAwait(false);
        return ToBusTaskResult(result);
    }

    public async Task<MediaOrganizationPreviewResult> PreviewAsync(
        MediaOrganizationPreviewRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidatePreviewRequest(request);
        var value = await organization.PreviewAsync(ToDataPreviewRequest(request), cancellationToken)
            .ConfigureAwait(false);
        return ToBusPreview(value);
    }

    public async Task<MediaOrganizationCommitResult> CommitAsync(
        MediaOrganizationCommitRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.PreviewToken);
        ArgumentNullException.ThrowIfNull(request.PreviewRequest);
        ValidatePreviewRequest(request.PreviewRequest);
        var value = await WithCommitNotificationAsync(() => organization.CommitAsync(new DataDtos.MediaOrganizationCommitRequest
        {
            PreviewToken = request.PreviewToken,
            PreviewRequest = ToDataPreviewRequest(request.PreviewRequest)
        }, cancellationToken), value => value.OperationId is not null).ConfigureAwait(false);
        return ToBusCommit(value);
    }

    public async Task<MediaOrganizationAutoResolveResult> AutoResolveAsync(
        MediaOrganizationAutoResolveRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var value = await WithCommitNotificationAsync(() => organization.AutoResolveAsync(
            new DataDtos.MediaOrganizationAutoResolveRequest
            {
                ItemIds = request.ItemIds
            },
            cancellationToken), value => value.OperationId is not null).ConfigureAwait(false);
        return new MediaOrganizationAutoResolveResult
        {
            OperationId = value.OperationId,
            AppliedCount = value.AppliedCount,
            KeptIndependentCount = value.KeptIndependentCount,
            NeedsAttentionCount = value.NeedsAttentionCount,
            ConflictCount = value.ConflictCount
        };
    }

    public async Task<MediaOrganizationPreviewResult> PreviewImportAsync(
        MediaOrganizationImportPreviewRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var dataRequest = ToDataImportPreview(request);
        using var preparedArtwork = await artwork.PrepareAsync(dataRequest.Items, cancellationToken);
        var value = await organization.PreviewImportAsync(dataRequest, cancellationToken).ConfigureAwait(false);
        return ToBusPreview(value);
    }

    public async Task<MediaOrganizationCommitResult> CommitImportAsync(
        MediaOrganizationImportCommitRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.PreviewToken);
        ArgumentNullException.ThrowIfNull(request.PreviewRequest);
        var dataRequest = ToDataImportPreview(request.PreviewRequest);
        using var preparedArtwork = await artwork.PrepareAsync(dataRequest.Items, cancellationToken);
        var value = await WithCommitNotificationAsync(() => organization.CommitImportAsync(new DataDtos.MediaOrganizationImportCommitRequest
        {
            PreviewToken = request.PreviewToken,
            PreviewRequest = dataRequest
        }, cancellationToken), value => value.OperationId is not null).ConfigureAwait(false);
        return ToBusCommit(value);
    }

    public async Task<PagedResult<MediaOrganizationOperationSummary>> GetHistoryAsync(
        MediaOrganizationHistoryQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ValidatePage(0, query.Take, 200);
        var page = await organization.GetHistoryAsync(new DataDtos.MediaOrganizationHistoryQuery
        {
            Kind = query.Kind is null
                ? null
                : (DataEnums.MediaOrganizationOperationKind)(int)query.Kind.Value,
            Cursor = query.Cursor,
            Take = query.Take
        }, cancellationToken).ConfigureAwait(false);
        return new PagedResult<MediaOrganizationOperationSummary>
        {
            Items = page.Items.Select(ToBusOperationSummary).ToArray(),
            TotalCount = page.TotalCount,
            Skip = page.Skip,
            Take = page.Take, NextCursor = page.NextCursor
        };
    }

    public async Task<MediaOrganizationUndoPreview> PreviewUndoAsync(
        Guid operationId,
        IReadOnlyCollection<Guid>? itemIds = null,
        CancellationToken cancellationToken = default)
    {
        if (operationId == Guid.Empty)
        {
            throw new ArgumentException("An operation ID is required.", nameof(operationId));
        }

        var value = await organization.PreviewUndoAsync(operationId, itemIds, cancellationToken)
            .ConfigureAwait(false);
        return new MediaOrganizationUndoPreview
        {
            PreviewToken = value.PreviewToken,
            SelectedItemIds = value.SelectedItemIds,
            OperationId = value.OperationId,
            RevertibleItemIds = value.RevertibleItemIds,
            Conflicts = value.Conflicts.Select(ToBusPreviewItem).ToArray(),
            DeletableStructureIds = value.DeletableStructureIds,
            RetainedStructureIds = value.RetainedStructureIds
        };
    }

    public async Task<MediaOrganizationCommitResult> UndoAsync(
        MediaOrganizationUndoRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.PreviewToken);
        if (request.OperationId == Guid.Empty)
        {
            throw new ArgumentException("An operation ID is required.", nameof(request));
        }

        var value = await WithCommitNotificationAsync(() => organization.UndoAsync(new DataDtos.MediaOrganizationUndoRequest
        {
            PreviewToken = request.PreviewToken,
            OperationId = request.OperationId,
            ItemIds = request.ItemIds,
            Description = request.Description
        }, cancellationToken), value => value.OperationId is not null).ConfigureAwait(false);
        return ToBusCommit(value);
    }

    private async Task<List<MediaOrganizationSuggestionInput>> LoadSuggestionInputsAsync(
        MediaOrganizationRefreshRequest request,
        CancellationToken cancellationToken)
    {
        var result = new List<MediaOrganizationSuggestionInput>();
        string? cursor = null;
        do
        {
            var page = await organization.GetSuggestionInputsAsync(
                new DataDtos.MediaOrganizationSuggestionInputQuery
                {
                    ItemIds = request.ItemIds,
                    InboxQuery = request.Query is null ? null : ToDataQuery(request.Query),
                    Cursor = cursor,
                    Take = InternalPageSize
                },
                cancellationToken).ConfigureAwait(false);
            result.AddRange(page.Items.Select(ToBusSuggestionInput));
            cursor = page.NextCursor;
            if (cursor is null)
            {
                break;
            }
        } while (true);

        return result;
    }

    private async Task TryCompleteClaimedTaskAsync(
        Guid? taskId,
        MediaOrganizationSuggestionTaskStatus status,
        string? errorMessage)
    {
        if (taskId is not { } id || id == Guid.Empty)
        {
            return;
        }

        try
        {
            var normalizedError = string.IsNullOrWhiteSpace(errorMessage)
                ? null
                : errorMessage.Trim()[..Math.Min(errorMessage.Trim().Length, 4000)];
            await suggestionQueue.CompleteAsync(
                id,
                status,
                normalizedError,
                CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            // Preserve the original analysis failure. Startup recovery can
            // still interrupt/requeue a task if terminal persistence fails.
        }
    }

    private async Task<List<MediaOrganizationTarget>> LoadTargetsAsync(CancellationToken cancellationToken)
    {
        var result = new List<MediaOrganizationTarget>();
        string? cursor = null;
        do
        {
            var page = await organization.GetTargetsAsync(new DataDtos.MediaOrganizationTargetQuery
            {
                Cursor = cursor,
                Take = InternalPageSize
            }, cancellationToken).ConfigureAwait(false);
            result.AddRange(page.Items.Select(ToBusTarget));
            cursor = page.NextCursor;
            if (cursor is null)
            {
                break;
            }
        } while (true);

        return result;
    }

    private static void MergeOnlineSuggestions(
        MediaOrganizationSuggestionInput input,
        ICollection<MediaOrganizationSuggestion> suggestions,
        IReadOnlyList<MetadataStructureCandidate> online,
        IReadOnlyList<MediaOrganizationTarget> targets)
    {
        var seriesCandidates = online.Where(value => value.Kind == MediaCollectionKind.TvSeries).ToArray();
        foreach (var candidate in online.Where(value => value.Kind != MediaCollectionKind.TvSeason))
        {
            AddOrMergeOnline(input, suggestions, candidate, targets);
        }

        foreach (var season in online.Where(value => value.Kind == MediaCollectionKind.TvSeason))
        {
            var series = seriesCandidates.FirstOrDefault(value =>
                value.ProviderKey.Equals(season.ProviderKey, StringComparison.OrdinalIgnoreCase) &&
                value.ExternalId.Equals(season.ParentExternalId, StringComparison.OrdinalIgnoreCase));
            if (series is null)
            {
                continue;
            }

            var seriesSuggestion = BuildOnlineSuggestion(input, series, targets);
            var seasonTarget = FindTargetByExternalId(input.LibraryIds, season, targets);
            seriesSuggestion = seriesSuggestion with
            {
                ExistingSeasonId = seasonTarget?.Id,
                SeasonDraftKey = seasonTarget is null
                    ? CreateProviderDraftKey(MediaCollectionKind.TvSeason, input.LibraryIds,
                        season.ProviderKey, season.ExternalId)
                    : null,
                SeasonName = seasonTarget?.Name ?? season.Name,
                SeasonProviderKey = seasonTarget is null ? season.ProviderKey : null,
                SeasonProviderExternalId = seasonTarget is null ? season.ExternalId : null,
                ParentIndexNumber = season.IndexNumber,
                Reason = seriesSuggestion.Reason + " " + EvidenceReason(season)
            };
            MergeSuggestion(suggestions, seriesSuggestion);
        }
    }

    private static void AddOrMergeOnline(
        MediaOrganizationSuggestionInput input,
        ICollection<MediaOrganizationSuggestion> suggestions,
        MetadataStructureCandidate candidate,
        IReadOnlyList<MediaOrganizationTarget> targets) =>
        MergeSuggestion(suggestions, BuildOnlineSuggestion(input, candidate, targets));

    private static MediaOrganizationSuggestion BuildOnlineSuggestion(
        MediaOrganizationSuggestionInput input,
        MetadataStructureCandidate candidate,
        IReadOnlyList<MediaOrganizationTarget> targets)
    {
        var target = FindTargetByExternalId(input.LibraryIds, candidate, targets);
        return new MediaOrganizationSuggestion
        {
            TargetCategory = CategoryForCollection(candidate.Kind),
            ExistingCollectionId = target?.Id,
            CollectionDraftKey = target is null
                ? CreateProviderDraftKey(candidate.Kind, input.LibraryIds, candidate.ProviderKey, candidate.ExternalId)
                : null,
            CollectionName = target?.Name ?? candidate.Name,
            IndexNumber = candidate.Kind == MediaCollectionKind.AudioBookSeries ? candidate.IndexNumber : null,
            Confidence = candidate.IsExactIdentifierMatch
                ? MediaOrganizationConfidence.Exact
                : candidate.Confidence >= 0.8
                    ? MediaOrganizationConfidence.High
                    : MediaOrganizationConfidence.Low,
            Reason = EvidenceReason(candidate),
            ProviderKey = candidate.ProviderKey,
            ProviderExternalId = candidate.ExternalId
        };
    }

    private static MediaOrganizationTarget? FindTargetByExternalId(
        IReadOnlyList<Guid> libraryIds,
        MetadataStructureCandidate candidate,
        IEnumerable<MediaOrganizationTarget> targets) => targets.FirstOrDefault(target =>
            target.Kind == candidate.Kind && IsScopeCompatible(libraryIds, target) &&
            target.ExternalIds.Any(id =>
                id.ProviderKey.Equals(candidate.ProviderKey, StringComparison.OrdinalIgnoreCase) &&
                id.Value.Equals(candidate.ExternalId, StringComparison.OrdinalIgnoreCase)));

    private static void MergeSuggestion(
        ICollection<MediaOrganizationSuggestion> suggestions,
        MediaOrganizationSuggestion incoming)
    {
        var existing = suggestions.FirstOrDefault(value =>
            value.TargetCategory == incoming.TargetCategory &&
            (value.ExistingCollectionId is not null && value.ExistingCollectionId == incoming.ExistingCollectionId ||
             value.CollectionName is not null && incoming.CollectionName is not null &&
             NormalizeName(value.CollectionName) == NormalizeName(incoming.CollectionName)));
        if (existing is null)
        {
            suggestions.Add(incoming);
            return;
        }

        suggestions.Remove(existing);
        suggestions.Add(existing with
        {
            ExistingCollectionId = existing.ExistingCollectionId ?? incoming.ExistingCollectionId,
            CollectionDraftKey = existing.ExistingCollectionId is not null || incoming.ExistingCollectionId is not null
                ? null
                : existing.CollectionDraftKey ?? incoming.CollectionDraftKey,
            ExistingSeasonId = existing.ExistingSeasonId ?? incoming.ExistingSeasonId,
            SeasonDraftKey = existing.ExistingSeasonId is not null || incoming.ExistingSeasonId is not null
                ? null
                : existing.SeasonDraftKey ?? incoming.SeasonDraftKey,
            SeasonName = existing.SeasonName ?? incoming.SeasonName,
            Confidence = existing.Confidence == MediaOrganizationConfidence.Conflict ||
                         incoming.Confidence == MediaOrganizationConfidence.Conflict
                ? MediaOrganizationConfidence.Conflict
                : existing.Confidence == MediaOrganizationConfidence.Exact ||
                  incoming.Confidence == MediaOrganizationConfidence.Exact
                    ? MediaOrganizationConfidence.Exact
                    : MediaOrganizationConfidence.High,
            Reason = existing.Reason + " " + incoming.Reason,
            ProviderKey = incoming.ProviderKey ?? existing.ProviderKey,
            ProviderExternalId = incoming.ProviderExternalId ?? existing.ProviderExternalId,
            SeasonProviderKey = incoming.SeasonProviderKey ?? existing.SeasonProviderKey,
            SeasonProviderExternalId = incoming.SeasonProviderExternalId ??
                existing.SeasonProviderExternalId
        });
    }

    private static void ReevaluateSuggestionConflicts(IList<MediaOrganizationSuggestion> suggestions)
    {
        var reviewable = suggestions.Where(value => value.Confidence is
            MediaOrganizationConfidence.Exact or MediaOrganizationConfidence.High or
            MediaOrganizationConfidence.Conflict).ToArray();
        var identities = reviewable
            .Select(SuggestionIdentity)
            .Where(value => value.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (identities.Length < 2)
        {
            return;
        }

        for (var index = 0; index < suggestions.Count; index++)
        {
            if (suggestions[index].Confidence is not (MediaOrganizationConfidence.Exact or
                MediaOrganizationConfidence.High or MediaOrganizationConfidence.Conflict))
            {
                continue;
            }

            var reason = suggestions[index].Reason.Contains(
                "Conflicting strong evidence requires review.",
                StringComparison.Ordinal)
                ? suggestions[index].Reason
                : suggestions[index].Reason + " Conflicting strong evidence requires review.";
            suggestions[index] = suggestions[index] with
            {
                Confidence = MediaOrganizationConfidence.Conflict,
                Reason = reason
            };
        }
    }

    private static string SuggestionIdentity(MediaOrganizationSuggestion suggestion)
    {
        var collection = suggestion.ExistingCollectionId is { } existingCollectionId
            ? $"existing:{existingCollectionId:N}"
            : !string.IsNullOrWhiteSpace(suggestion.ProviderKey) &&
              !string.IsNullOrWhiteSpace(suggestion.ProviderExternalId)
                ? $"provider:{suggestion.ProviderKey.Trim().ToLowerInvariant()}:" +
                  suggestion.ProviderExternalId.Trim()
                : suggestion.CollectionDraftKey ?? string.Empty;
        var season = suggestion.ExistingSeasonId is { } existingSeasonId
            ? $":season-existing:{existingSeasonId:N}"
            : !string.IsNullOrWhiteSpace(suggestion.SeasonProviderKey) &&
              !string.IsNullOrWhiteSpace(suggestion.SeasonProviderExternalId)
                ? $":season-provider:{suggestion.SeasonProviderKey.Trim().ToLowerInvariant()}:" +
                  suggestion.SeasonProviderExternalId.Trim()
                : string.IsNullOrWhiteSpace(suggestion.SeasonDraftKey)
                    ? string.Empty
                    : $":season-draft:{suggestion.SeasonDraftKey}";
        return collection + season;
    }

    private static string EvidenceReason(MetadataStructureCandidate candidate)
    {
        var explanation = candidate.Evidence.Count == 0
            ? $"{candidate.ProviderKey} proposed this parent structure."
            : string.Join(' ', candidate.Evidence.Select(value => value.Description));
        return candidate.Warnings.Count == 0
            ? explanation
            : explanation + " " + string.Join(' ', candidate.Warnings);
    }

    private static bool NeedsOnlineLookup(IReadOnlyCollection<MediaOrganizationSuggestion> suggestions) =>
        suggestions.Count == 0 || suggestions.All(value => value.Confidence is
            MediaOrganizationConfidence.None or MediaOrganizationConfidence.Low or
            MediaOrganizationConfidence.Conflict);

    private static DataDtos.MediaOrganizationQuery ToDataQuery(MediaOrganizationQuery query)
    {
        if (query.LibraryId is not null && query.OnlyUnmanaged)
        {
            throw new ArgumentException("An inbox query cannot combine a library with unmanaged-only scope.",
                nameof(query));
        }

        return new DataDtos.MediaOrganizationQuery
        {
            ItemIds = query.ItemIds?.Distinct().ToArray(),
            PrimaryCategory = query.PrimaryCategory, ContentForm = query.ContentForm,
            OnlyUnclassified = query.OnlyUnclassified, SearchText = query.SearchText,
            LibraryId = query.LibraryId,
            RootId = query.RootId,
            OnlyUnmanaged = query.OnlyUnmanaged,
            Family = query.Family switch
            {
                MediaLibraryItemKind.Audio => DataDtos.MediaOrganizationFamily.Audio,
                MediaLibraryItemKind.Video => DataDtos.MediaOrganizationFamily.Video,
                null => null,
                _ => throw new ArgumentOutOfRangeException(nameof(query), "Only audio and video families can be organized.")
            },
            Kinds = query.Categories?.Select(MediaBusMapper.ToDataKind).ToArray(),
            Confidences = query.Confidences?.Select(value =>
                (DataEnums.MediaOrganizationConfidence)(int)value).ToArray(),
            IssueKinds = query.IssueKinds?.Select(value =>
                (DataEnums.MediaOrganizationIssueKind)(int)value).ToArray(),
            IncludeResolved = query.IncludeResolved,
            IncludeAllPlayable = query.IncludeAllPlayable,
            Cursor = query.Cursor,
            Take = query.Take
        };
    }

    private static DataDtos.MediaOrganizationTargetQuery ToDataTargetQuery(MediaOrganizationTargetQuery query) => new()
    {
        Kind = query.Kind is null ? null : ToDataCollectionKind(query.Kind.Value),
        LibraryId = query.LibraryId,
        OnlyUnmanaged = query.OnlyUnmanaged,
        ParentCollectionId = query.ParentCollectionId,
        SearchText = query.SearchText,
        Cursor = query.Cursor,
        Take = query.Take
    };

    private static MediaOrganizationInboxItem ToBusInboxItem(DataDtos.MediaOrganizationInboxItem value) => new()
    {
        ItemId = value.ItemId,
        Name = value.Name,
        Path = value.Path,
        ThumbnailPath = value.ThumbnailPath,
        PrimaryCategory = value.PrimaryCategory, ContentForm = value.ContentForm,
        Category = value.ItemKind == DataEnums.MediaItemKind.Generic ? (value.Family == DataDtos.MediaOrganizationFamily.Video ? MediaLibraryCategory.OtherVideo : MediaLibraryCategory.OtherAudio) : MediaBusMapper.ToCategory(value.ItemKind),
        Family = ToBusFamily(value.Family),
        LibraryIds = value.LibraryIds,
        RootId = value.RootId,
        CollectionId = value.CollectionId,
        CollectionName = value.CollectionName,
        SeasonId = value.SeasonId,
        SeasonName = value.SeasonName,
        Artist = value.Artist,
        Album = value.Album,
        IndexNumber = value.IndexNumber,
        ParentIndexNumber = value.ParentIndexNumber,
        DateLastSaved = value.DateLastSaved,
        Revision = value.Revision,
        EvidenceFingerprint = value.EvidenceFingerprint,
        Resolution = (MediaOrganizationResolutionKind)(int)value.Resolution,
        ResolutionOrigin = (MediaOrganizationResolutionOrigin)(int)value.ResolutionOrigin,
        Issues = value.Issues.Select(issue => (MediaOrganizationIssueKind)(int)issue).ToArray(),
        Suggestions = value.Suggestions.Select(ToBusSuggestion).ToArray()
    };

    private static MediaOrganizationSuggestionInput ToBusSuggestionInput(
        DataDtos.MediaOrganizationSuggestionInput value) => new()
    {
        ItemId = value.ItemId,
        Name = value.Name,
        Path = value.Path,
        Category = MediaBusMapper.ToCategory(value.ItemKind),
        LibraryIds = value.LibraryIds,
        RootId = value.RootId,
        CollectionId = value.CollectionId,
        CollectionName = value.CollectionName,
        SeasonId = value.SeasonId,
        SeasonName = value.SeasonName,
        Artist = value.Artist,
        Album = value.Album,
        ProductionYear = value.ProductionYear,
        IndexNumber = value.IndexNumber,
        ParentIndexNumber = value.ParentIndexNumber,
        DateLastSaved = value.DateLastSaved,
        Tags = value.Tags,
        ExternalIds = value.ExternalIds.Select(ToBusExternalId).ToArray(),
        GroupedNeighbors = value.GroupedNeighbors.Select(neighbor =>
            new MediaOrganizationGroupedNeighborEvidence
            {
                CollectionId = neighbor.CollectionId,
                SameDirectory = neighbor.SameDirectory,
                SharedTags = neighbor.SharedTags
            }).ToArray(),
        Revision = value.Revision,
        StoredEvidenceFingerprint = value.StoredEvidenceFingerprint
    };

    private static MediaOrganizationTarget ToBusTarget(DataDtos.MediaOrganizationTarget value) => new()
    {
        Id = value.Id,
        Kind = ToBusCollectionKind(value.Kind),
        Name = value.Name,
        ScopeKind = (MediaCollectionScopeKind)(int)value.ScopeKind,
        LibraryId = value.LibraryId,
        LibraryIds = value.LibraryIds,
        ParentCollectionId = value.ParentCollectionId,
        IndexNumber = value.IndexNumber,
        ExternalIds = value.ExternalIds.Select(ToBusExternalId).ToArray()
    };

    private static MetadataExternalId ToBusExternalId(DataDtos.MetadataExternalIdValue value) =>
        new(value.ProviderKey, value.ExternalId, value.IsPrimary, value.ResourceType);

    private static MediaOrganizationSuggestion ToBusSuggestion(
        DataDtos.MediaOrganizationSuggestionValue value) => new()
    {
        Id = value.Id,
        TargetCategory = MediaBusMapper.ToCategory(value.TargetKind),
        ExistingCollectionId = value.ExistingCollectionId,
        CollectionDraftKey = value.CollectionDraftKey,
        CollectionName = value.CollectionName,
        ExistingSeasonId = value.ExistingSeasonId,
        SeasonDraftKey = value.SeasonDraftKey,
        SeasonName = value.SeasonName,
        IndexNumber = value.IndexNumber,
        ParentIndexNumber = value.ParentIndexNumber,
        Confidence = (MediaOrganizationConfidence)(int)value.Confidence,
        Reason = value.Reason,
        ReasonCode = value.ReasonCode,
        EvidenceJson = value.EvidenceJson,
        ProviderKey = value.ProviderKey,
        ProviderExternalId = value.ProviderExternalId,
        SeasonProviderKey = value.SeasonProviderKey,
        SeasonProviderExternalId = value.SeasonProviderExternalId,
        SortOrder = value.SortOrder
    };

    private static DataDtos.MediaOrganizationSuggestionValue ToDataSuggestion(
        MediaOrganizationSuggestion value) => new()
    {
        Id = value.Id,
        TargetKind = MediaBusMapper.ToDataKind(value.TargetCategory),
        ExistingCollectionId = value.ExistingCollectionId,
        CollectionDraftKey = value.CollectionDraftKey,
        CollectionName = value.CollectionName,
        ExistingSeasonId = value.ExistingSeasonId,
        SeasonDraftKey = value.SeasonDraftKey,
        SeasonName = value.SeasonName,
        IndexNumber = value.IndexNumber,
        ParentIndexNumber = value.ParentIndexNumber,
        Confidence = (DataEnums.MediaOrganizationConfidence)(int)value.Confidence,
        Reason = value.Reason,
        ReasonCode = value.ReasonCode,
        EvidenceJson = value.EvidenceJson,
        ProviderKey = value.ProviderKey,
        ProviderExternalId = value.ProviderExternalId,
        SeasonProviderKey = value.SeasonProviderKey,
        SeasonProviderExternalId = value.SeasonProviderExternalId,
        SortOrder = value.SortOrder
    };

    private static DataDtos.MediaOrganizationPreviewRequest ToDataPreviewRequest(
        MediaOrganizationPreviewRequest request) => new()
    {
        Assignments = request.Assignments.Select(value => new DataDtos.MediaOrganizationAssignment
        {
            ItemId = value.ItemId,
            ExpectedRevision = value.ExpectedRevision,
            ExpectedEvidenceFingerprint = value.ExpectedEvidenceFingerprint,
            TargetKind = MediaBusMapper.ToDataKind(value.TargetCategory),
            CollectionTarget = ToDataTargetRef(value.CollectionTarget),
            SeasonTarget = ToDataTargetRef(value.SeasonTarget),
            IndexNumber = value.IndexNumber,
            ParentIndexNumber = value.ParentIndexNumber,
            Resolution = (DataEnums.MediaOrganizationResolutionKind)(int)value.Resolution,
            ResolutionOrigin = (DataEnums.MediaOrganizationResolutionOrigin)(int)value.ResolutionOrigin
        }).ToArray(),
        DraftTargets = request.DraftTargets.Select(value => new DataDtos.MediaOrganizationDraftTarget
        {
            DraftKey = value.DraftKey,
            Kind = ToDataCollectionKind(value.Kind),
            Name = value.Name,
            Parent = ToDataTargetRef(value.Parent),
            IndexNumber = value.IndexNumber,
            ExternalIds = value.ExternalIds.Select(externalId => new DataDtos.MetadataExternalIdValue(
                externalId.ProviderKey,
                externalId.Value,
                IsPrimary: externalId.IsPrimary, ResourceType: externalId.ResourceType)).ToArray()
        }).ToArray(),
        Description = request.Description
    };

    private static DataDtos.MediaOrganizationTargetRef? ToDataTargetRef(MediaOrganizationTargetRef? value) =>
        value is null ? null : new DataDtos.MediaOrganizationTargetRef
        {
            ExistingId = value.ExistingId,
            DraftKey = value.DraftKey
        };

    private static MediaOrganizationDraftTarget ToBusDraftTarget(
        DataDtos.MediaOrganizationDraftTarget value) => new()
    {
        DraftKey = value.DraftKey,
        Kind = ToBusCollectionKind(value.Kind),
        Name = value.Name,
        Parent = value.Parent is null ? null : new MediaOrganizationTargetRef
        {
            ExistingId = value.Parent.ExistingId,
            DraftKey = value.Parent.DraftKey
        },
        IndexNumber = value.IndexNumber,
        ExternalIds = value.ExternalIds.Select(ToBusExternalId).ToArray()
    };

    private static MediaOrganizationPreviewResult ToBusPreview(DataDtos.MediaOrganizationPreviewResult value) => new()
    {
        PreviewToken = value.PreviewToken,
        Items = value.Items.Select(ToBusPreviewItem).ToArray(),
        DraftTargets = value.DraftTargets.Select(ToBusDraftTarget).ToArray()
    };

    private static MediaOrganizationPreviewItem ToBusPreviewItem(DataDtos.MediaOrganizationPreviewItem value) => new()
    {
        ItemId = value.ItemId,
        IsValid = value.IsValid,
        ConflictKind = (MediaOrganizationConflictKind)(int)value.ConflictKind,
        ConflictMessage = value.ConflictMessage,
        CurrentCategory = MediaBusMapper.ToCategory(value.CurrentKind),
        TargetCategory = MediaBusMapper.ToCategory(value.TargetKind),
        CurrentCollectionId = value.CurrentCollectionId,
        CurrentCollectionName = value.CurrentCollectionName,
        TargetCollectionId = value.TargetCollectionId,
        TargetCollectionName = value.TargetCollectionName,
        TargetCollectionDraftKey = value.TargetCollectionDraftKey,
        CurrentSeasonId = value.CurrentSeasonId,
        CurrentSeasonName = value.CurrentSeasonName,
        TargetSeasonId = value.TargetSeasonId,
        TargetSeasonName = value.TargetSeasonName,
        TargetSeasonDraftKey = value.TargetSeasonDraftKey,
        CurrentIndexNumber = value.CurrentIndexNumber,
        TargetIndexNumber = value.TargetIndexNumber,
        CurrentParentIndexNumber = value.CurrentParentIndexNumber,
        TargetParentIndexNumber = value.TargetParentIndexNumber,
        Changes = value.Changes
    };

    private static MediaOrganizationCommitResult ToBusCommit(DataDtos.MediaOrganizationCommitResult value) => new()
    {
        OperationId = value.OperationId,
        CommittedCount = value.CommittedCount,
        ExcludedCount = value.ExcludedCount,
        Conflicts = value.Conflicts.Select(ToBusPreviewItem).ToArray(),
        CreatedTargets = value.CreatedTargets
    };

    private static DataDtos.MediaOrganizationImportPreviewRequest ToDataImportPreview(
        MediaOrganizationImportPreviewRequest request)
    {
        ArgumentNullException.ThrowIfNull(request.Items);
        ValidatePreviewRequest(request.Organization, requireRevision: false);
        var ids = new HashSet<Guid>();
        var items = request.Items.Select(value =>
        {
            ArgumentNullException.ThrowIfNull(value);
            ArgumentNullException.ThrowIfNull(value.Item);
            if (value.ItemId == Guid.Empty || !ids.Add(value.ItemId))
            {
                throw new ArgumentException("Import item IDs must be non-empty and unique.", nameof(request));
            }

            return MediaBusMapper.ToDataProbe(value.Item, value.ItemId);
        }).ToArray();
        return new DataDtos.MediaOrganizationImportPreviewRequest
        {
            Items = items,
            Organization = ToDataPreviewRequest(request.Organization)
        };
    }

    private static MediaOrganizationOperationSummary ToBusOperationSummary(
        DataDtos.MediaOrganizationOperationSummary value) => new()
    {
        Id = value.Id,
        Kind = (MediaOrganizationOperationKind)(int)value.Kind,
        Status = (MediaOrganizationOperationStatus)(int)value.Status,
        RelatedOperationId = value.RelatedOperationId,
        Description = value.Description,
        AppliedCount = value.AppliedCount,
        ExcludedCount = value.ExcludedCount,
        DateCreated = value.DateCreated
    };

    private static MediaOrganizationSuggestionTaskResult ToBusTaskResult(
        DataDtos.MediaOrganizationSuggestionTaskResult value) => new()
    {
        TaskId = value.TaskId,
        Status = (MediaOrganizationSuggestionTaskStatus)(int)value.Status,
        ProcessedCount = value.ProcessedCount,
        FailedCount = value.FailedCount
    };

    private static DataEnums.MediaItemKind ToDataCollectionKind(MediaCollectionKind kind) => kind switch
    {
        MediaCollectionKind.MusicAlbum => DataEnums.MediaItemKind.MusicAlbum,
        MediaCollectionKind.AudioBookSeries => DataEnums.MediaItemKind.AudioBookSeries,
        MediaCollectionKind.Radio => DataEnums.MediaItemKind.Radio,
        MediaCollectionKind.MovieSeries => DataEnums.MediaItemKind.MovieSeries,
        MediaCollectionKind.TvSeason => DataEnums.MediaItemKind.TvSeason,
        MediaCollectionKind.TvSeries => DataEnums.MediaItemKind.TvSeries,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown collection kind.")
    };

    private static MediaCollectionKind ToBusCollectionKind(DataEnums.MediaItemKind kind) => kind switch
    {
        DataEnums.MediaItemKind.MusicAlbum => MediaCollectionKind.MusicAlbum,
        DataEnums.MediaItemKind.AudioBookSeries => MediaCollectionKind.AudioBookSeries,
        DataEnums.MediaItemKind.Radio => MediaCollectionKind.Radio,
        DataEnums.MediaItemKind.MovieSeries => MediaCollectionKind.MovieSeries,
        DataEnums.MediaItemKind.TvSeason => MediaCollectionKind.TvSeason,
        DataEnums.MediaItemKind.TvSeries => MediaCollectionKind.TvSeries,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown collection kind.")
    };

    private static MediaLibraryItemKind ToBusFamily(DataDtos.MediaOrganizationFamily family) => family switch
    {
        DataDtos.MediaOrganizationFamily.Audio => MediaLibraryItemKind.Audio,
        DataDtos.MediaOrganizationFamily.Video => MediaLibraryItemKind.Video,
        _ => MediaLibraryItemKind.Unknown
    };

    private static MediaLibraryCategory CategoryForCollection(MediaCollectionKind kind) => kind switch
    {
        MediaCollectionKind.MusicAlbum => MediaLibraryCategory.Music,
        MediaCollectionKind.AudioBookSeries => MediaLibraryCategory.AudioBook,
        MediaCollectionKind.Radio => MediaLibraryCategory.RadioEpisode,
        MediaCollectionKind.MovieSeries => MediaLibraryCategory.Movie,
        MediaCollectionKind.TvSeries or MediaCollectionKind.TvSeason => MediaLibraryCategory.TvEpisode,
        _ => MediaLibraryCategory.Unknown
    };

    private static bool IsScopeCompatible(IReadOnlyList<Guid> libraryIds, MediaOrganizationTarget target) => target.ScopeKind switch
    {
        MediaCollectionScopeKind.Unspecified => true,
        MediaCollectionScopeKind.Unmanaged => libraryIds.Count == 0,
        MediaCollectionScopeKind.Library => libraryIds.Any(target.LibraryIds.Contains),
        _ => false
    };

    private static string CreateProviderDraftKey(
        MediaCollectionKind kind,
        IReadOnlyList<Guid> libraryIds,
        string provider,
        string externalId)
    {
        var canonical = $"{(int)kind}:{string.Join(",", libraryIds.Order())}:{provider.ToLowerInvariant()}:{externalId}";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
        return $"{kind.ToString().ToLowerInvariant()}-{hash[..16]}";
    }

    private static string NormalizeName(string value) => string.Join(' ', value.Trim()
        .Split([' ', '\t', '.', '_', '-'], StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();

    private static string? FirstTaggedStructureName(IEnumerable<string> tags)
    {
        foreach (var tag in tags)
        {
            var index = tag.IndexOfAny([':', '=']);
            if (index > 0 && index < tag.Length - 1)
            {
                return tag[(index + 1)..].Trim();
            }
        }

        return null;
    }

    private static int ConfidenceRank(MediaOrganizationConfidence confidence) => confidence switch
    {
        MediaOrganizationConfidence.Exact => 5,
        MediaOrganizationConfidence.Conflict => 4,
        MediaOrganizationConfidence.High => 3,
        MediaOrganizationConfidence.Low => 2,
        _ => 1
    };

    private static void ValidatePreviewRequest(
        MediaOrganizationPreviewRequest request,
        bool requireRevision = true)
    {
        ArgumentNullException.ThrowIfNull(request.Assignments);
        ArgumentNullException.ThrowIfNull(request.DraftTargets);
        if (request.Assignments.Count == 0)
        {
            throw new ArgumentException("At least one organization assignment is required.", nameof(request));
        }

        foreach (var target in request.DraftTargets)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(target.DraftKey);
            ArgumentException.ThrowIfNullOrWhiteSpace(target.Name);
            _ = ToDataCollectionKind(target.Kind);
            ValidateTargetRef(target.Parent);
            ArgumentNullException.ThrowIfNull(target.ExternalIds);
            foreach (var externalId in target.ExternalIds)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(externalId.ProviderKey);
                ArgumentException.ThrowIfNullOrWhiteSpace(externalId.Value);
            }
        }

        foreach (var assignment in request.Assignments)
        {
            if (assignment.ItemId == Guid.Empty)
            {
                throw new ArgumentException("Organization assignments require an item ID.", nameof(request));
            }

            if (requireRevision)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(assignment.ExpectedRevision);
            }
            _ = MediaBusMapper.ToDataKind(assignment.TargetCategory);
            ValidateTargetRef(assignment.CollectionTarget);
            ValidateTargetRef(assignment.SeasonTarget);
        }
    }

    private static void ValidateTargetRef(MediaOrganizationTargetRef? target)
    {
        if (target is null)
        {
            return;
        }

        var hasExisting = target.ExistingId is not null && target.ExistingId != Guid.Empty;
        var hasDraft = !string.IsNullOrWhiteSpace(target.DraftKey);
        if (hasExisting == hasDraft)
        {
            throw new ArgumentException("A target reference must specify exactly one existing ID or draft key.");
        }
    }

    private static void ValidatePage(int skip, int take, int maximum)
    {
        if (skip < 0 || take is < 1 || take > maximum)
        {
            throw new ArgumentOutOfRangeException(nameof(take),
                $"Pagination requires a non-negative skip and a take between 1 and {maximum}.");
        }
    }
}
